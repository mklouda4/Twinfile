using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using FluentFTP;
using FluentFTP.Exceptions;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

/// <summary>FTP a FTPS. Kde to server umí, používá strojový výpis (MLSD), jinak se čte výpis pro lidi (LIST).</summary>
public sealed class FtpFileSystem : IFileSystem, IAsyncDisposable
{
	private readonly FtpPool _pool;

	private readonly FtpOptions _options;

	private readonly bool _hasMachineListing;

	public string Id => $"{(_options.Encrypted ? "ftps" : "ftp")}:{_options.User}@{_options.Host}:{_options.Port}";

	public string StorageId => $"ftp:{_options.User}@{_options.Host.ToLowerInvariant()}:{_options.Port}";

	public string DisplayName { get; }

	public bool CanWrite => true;

	/// <summary>LIST má čas jen na minuty a v pásmu serveru, bez MFMT zase nejde nastavit.</summary>
	public bool PreservesTimestamps { get; }

	public StringComparer NameComparer => StringComparer.Ordinal;

	public string Root => "/";

	public string Home { get; }

	private FtpFileSystem(FtpPool pool, FtpOptions options, string displayName, AsyncFtpClient client, string home)
	{
		(_pool, _options, DisplayName, Home) = (pool, options, displayName, home);
		_hasMachineListing = client.HasFeature(FtpCapability.MLST);
		PreservesTimestamps = _hasMachineListing && client.HasFeature(FtpCapability.MFMT);
	}

	public static async Task<FtpFileSystem> ConnectAsync(FtpOptions options, string displayName, CancellationToken ct = default)
	{
		FtpPool pool = new(options);
		try
		{
			AsyncFtpClient client = await pool.RentAsync(ct);
			string home = await client.GetWorkingDirectory(ct);
			FtpFileSystem fs = new(pool, options, displayName, client, home.StartsWith('/') ? home : "/");
			pool.Return(client);
			return fs;
		}
		catch
		{
			await pool.DisposeAsync();
			throw;
		}
	}

	public string Combine(string directory, string name)
	{
		return UnixPath.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return UnixPath.GetParent(path);
	}

	/// <summary>
	/// Knihovna bere zpětné lomítko jako oddělovač složek, takže by zasáhla jiný soubor. Konec řádku by serveru podstrčil další příkaz.
	/// </summary>
	private static string Check(string path)
	{
		return path.AsSpan().IndexOfAny("\\\r\n\0") < 0 ? path : throw new IOException(L.F($"Název „{UnixPath.GetName(path)}“ se přes FTP použít nedá."));
	}

	private async Task<T> UseAsync<T>(Func<AsyncFtpClient, Task<T>> action, CancellationToken ct)
	{
		AsyncFtpClient client = await RentAsync(ct);
		try
		{
			T result = await action(client);
			_pool.Return(client);
			return result;
		}
		catch (Exception ex)
		{
			bool untrusted = _pool.IsUntrusted(client);
			await GiveBackAsync(client, ex);
			if (untrusted)
			{
				throw new IOException(L.T("Server u přenosu dat předložil jiný certifikát než při přihlášení. Nic se nepřeneslo."), ex);
			}
			if (ex is FtpException or AuthenticationException)
			{
				throw Readable(ex);
			}
			throw;
		}
	}

	private Task UseAsync(Func<AsyncFtpClient, Task> action, CancellationToken ct)
	{
		return UseAsync(async client =>
		{
			await action(client);
			return true;
		}, ct);
	}

	private async Task<AsyncFtpClient> RentAsync(CancellationToken ct)
	{
		try
		{
			return await _pool.RentAsync(ct);
		}
		catch (Exception ex) when (ex is FtpException or UnknownHostKeyException)
		{
			throw Readable(ex);
		}
	}

	/// <summary>Po odmítnutém příkazu je spojení v pořádku, po čemkoli jiném nejde poznat, co server ještě pošle.</summary>
	private async ValueTask GiveBackAsync(AsyncFtpClient client, Exception error)
	{
		if (error is FtpCommandException { CompletionCode: { } code } && code != "421")
		{
			_pool.Return(client);
		}
		else
		{
			await _pool.DiscardAsync(client);
		}
	}

	internal static IOException Readable(Exception ex)
	{
		// Knihovna píše „Code: 550 Message: No such file“.
		string message = ex is FtpCommandException || ex.InnerException == null ? ex.Message : ex.InnerException.Message;
		int text = message.IndexOf("Message: ", StringComparison.Ordinal);
		return new IOException(text < 0 ? message : message[(text + 9)..], ex);
	}

	private static async Task ExecuteAsync(AsyncFtpClient client, string command, string path, CancellationToken ct)
	{
		FtpReply reply = await client.Execute(command + " " + path, ct);
		if (!reply.Success)
		{
			throw new FtpCommandException(reply);
		}
	}

	public Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default)
	{
		Check(path);
		return UseAsync(client => ListAsync(client, path, ct), ct);
	}

	private static async Task<IReadOnlyList<FileEntry>> ListAsync(AsyncFtpClient client, string path, CancellationToken ct)
	{
		// Vstup do složky pozná, že neexistuje; LIST by na některých serverech vrátil prázdno. A hvězdička v cestě by se brala jako maska.
		await client.SetWorkingDirectory(path, ct);
		List<FileEntry> result = [];
		foreach (FtpListItem item in await client.GetListing("", FtpListOption.AllFiles | FtpListOption.NoPath, ct))
		{
			// Lomítko v názvu nemá co dělat; při stažení by soubor skončil mimo zvolenou složku.
			if (item.Name is not (null or "" or "." or "..") && !item.Name.Contains('/'))
			{
				result.Add(await ToEntryAsync(client, item, UnixPath.Combine(path, item.Name), ct));
			}
		}
		return result;
	}

	private static async Task<FileEntry> ToEntryAsync(AsyncFtpClient client, FtpListItem item, string path, CancellationToken ct)
	{
		bool isLink = item.Type == FtpObjectType.Link;
		bool isDirectory = item.Type == FtpObjectType.Directory;
		long size = item.Size;
		if (isLink && !path.Contains('\\'))
		{
			isDirectory = await client.DirectoryExists(path, ct);
			size = isDirectory ? 0 : await client.GetFileSize(path, 0, ct);
		}
		string name = UnixPath.GetName(path);
		DateTime modified = item.Modified.Year < 1980 ? DateTime.UnixEpoch : DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc);
		return new FileEntry(name, path, isDirectory, isDirectory ? 0 : Math.Max(0, size), modified, name.StartsWith('.'), isLink);
	}

	public Task<FileEntry?> FindAsync(string path, CancellationToken ct = default)
	{
		Check(path);
		return UseAsync(client => FindAsync(client, path, ct), ct);
	}

	private async Task<FileEntry?> FindAsync(AsyncFtpClient client, string path, CancellationToken ct)
	{
		if (UnixPath.GetParent(path) is not { } parent)
		{
			return new FileEntry("/", "/", true, 0, DateTime.UnixEpoch, false);
		}
		if (_hasMachineListing)
		{
			FtpListItem? item = await client.GetObjectInfo(path, false, ct);
			if (item != null)
			{
				return await ToEntryAsync(client, item, path, ct);
			}
			// Nic jiného než „neexistuje“ se za chybějící soubor brát nesmí, přepsal by se bez zeptání.
			if (client.LastReply is { Code: "550" })
			{
				return null;
			}
		}
		else if (!await client.DirectoryExists(parent, ct))
		{
			return null;
		}
		string name = UnixPath.GetName(path);
		return (await ListAsync(client, parent, ct)).FirstOrDefault(e => e.Name == name);
	}

	public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default)
	{
		Check(path);
		AsyncFtpClient client = await RentAsync(ct);
		try
		{
			return new Download(this, client, (FtpDataStream)await client.OpenRead(path, FtpDataType.Binary, 0, -1L, ct));
		}
		catch (Exception ex)
		{
			bool untrusted = _pool.IsUntrusted(client);
			await GiveBackAsync(client, ex);
			if (untrusted)
			{
				throw new IOException(L.T("Server u přenosu dat předložil jiný certifikát než při přihlášení. Nic se nepřeneslo."), ex);
			}
			if (ex is FtpException or AuthenticationException)
			{
				throw Readable(ex);
			}
			throw;
		}
	}

	/// <summary>Obsah souboru. Spojení drží do zavření; přerušený přenos ohlásí jako chybu, i když data prostě skončila.</summary>
	private sealed class Download(FtpFileSystem owner, AsyncFtpClient client, FtpDataStream data) : Stream
	{
		private bool _finished;

		private bool _returned;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
		{
			if (_finished || buffer.Length == 0)
			{
				return 0;
			}
			int read = await data.ReadAsync(buffer, ct);
			if (read == 0)
			{
				await FinishAsync(client, data, ct);
				_finished = true;
			}
			return read;
		}

		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
		{
			return ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
		}

		public override int Read(byte[] buffer, int offset, int count)
		{
			return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
		}

		public override async ValueTask DisposeAsync()
		{
			if (_returned)
			{
				return;
			}
			_returned = true;
			if (_finished)
			{
				owner._pool.Return(client);
			}
			else
			{
				await owner._pool.DiscardAsync(client);
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				DisposeAsync().AsTask().GetAwaiter().GetResult();
			}
		}

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>Zavře datové spojení a ověří, že server přenos opravdu potvrdil.</summary>
	private static async Task FinishAsync(AsyncFtpClient client, FtpDataStream data, CancellationToken ct)
	{
		try
		{
			await data.CloseAsync(ct);
		}
		catch (FtpException ex)
		{
			throw new IOException(L.F($"Server přenos nedokončil: {Readable(ex).Message}"), ex);
		}
		if (client.LastReply.Code is not ['2', ..])
		{
			throw new IOException(L.F($"Server přenos nedokončil: {client.LastReply.Message}"));
		}
	}

	private static async Task StoreAsync(AsyncFtpClient client, string path, Stream content, CancellationToken ct)
	{
		FtpDataStream target = (FtpDataStream)await client.OpenWrite(path, FtpDataType.Binary, -1L, ct);
		await content.CopyToAsync(target, 262144, ct);
		await FinishAsync(client, target, ct);
	}

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default)
	{
		string temp = Check(path) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp";
		try
		{
			await UseAsync(async client =>
			{
				await StoreAsync(client, temp, content, ct);
				if (modifiedUtc is { } time && PreservesTimestamps)
				{
					await client.SetModifiedTime(temp, time, ct);
				}
				await ReplaceAsync(client, temp, path, ct);
			}, ct);
		}
		catch
		{
			await TryDeleteAsync(temp);
			throw;
		}
	}

	private async Task ReplaceAsync(AsyncFtpClient client, string temp, string path, CancellationToken ct)
	{
		try
		{
			await client.Rename(temp, path, ct);
		}
		catch (FtpCommandException)
		{
			// Servery na Windows přes existující soubor přejmenovat neumí. Starý se smaže, až je nový na místě.
			if (await FindAsync(client, path, ct) is not { IsDirectory: false })
			{
				throw;
			}
			string old = temp + ".old";
			await client.Rename(path, old, ct);
			try
			{
				await client.Rename(temp, path, ct);
			}
			catch
			{
				await client.Rename(old, path, CancellationToken.None);
				throw;
			}
			await client.DeleteFile(old, ct);
		}
	}

	private async Task TryDeleteAsync(string path)
	{
		try
		{
			using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
			await UseAsync(client => ExecuteAsync(client, "DELE", path, timeout.Token), timeout.Token);
		}
		catch (Exception)
		{
			// Nedokončený soubor se uklidit nepodařilo; důležitější je původní chyba.
		}
	}

	/// <summary>Zapisuje přímo do souboru, aby zůstala práva, vlastník i odkaz.</summary>
	public Task OverwriteAsync(string path, Stream content, CancellationToken ct = default)
	{
		Check(path);
		return UseAsync(client => StoreAsync(client, path, content, ct), ct);
	}

	public Task CreateDirectoryAsync(string path, CancellationToken ct = default)
	{
		Check(path);
		return UseAsync(client => ExecuteAsync(client, "MKD", path, ct), ct);
	}

	public Task DeleteAsync(FileEntry entry, CancellationToken ct = default)
	{
		Check(entry.Path);
		return UseAsync(client => DeleteAsync(client, entry, ct), ct);
	}

	private static async Task DeleteAsync(AsyncFtpClient client, FileEntry entry, CancellationToken ct)
	{
		Check(entry.Path);
		try
		{
			// I u složky: MLSD často neřekne, že jde o odkaz, a procházením by se smazal obsah jeho cíle.
			// Skutečnou složku takhle server smazat odmítne, odkaz zmizí sám.
			await ExecuteAsync(client, "DELE", entry.Path, ct);
			return;
		}
		catch (FtpCommandException ex) when (entry.IsDirectory && !entry.IsLink && ex.CompletionCode != "421")
		{
		}
		foreach (FileEntry item in await ListAsync(client, entry.Path, ct))
		{
			await DeleteAsync(client, item, ct);
		}
		await ExecuteAsync(client, "RMD", entry.Path, ct);
	}

	public async Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default)
	{
		Check(entry.Path);
		Check(newPath);
		bool renamed = await UseAsync(async client =>
		{
			if (await FindAsync(client, newPath, ct) != null)
			{
				return false;
			}
			await client.Rename(entry.Path, newPath, ct);
			return true;
		}, ct);
		if (!renamed)
		{
			throw new IOException(L.F($"{newPath} už existuje."));
		}
	}

	/// <summary>Po vstupu do složky server vrátí její cestu; většina tím rozbalí i odkazy.</summary>
	public Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default)
	{
		Check(path);
		return UseAsync(async client =>
		{
			await client.SetWorkingDirectory(path, ct);
			return await client.GetWorkingDirectory(ct);
		}, ct);
	}

	public ValueTask DisposeAsync()
	{
		return _pool.DisposeAsync();
	}
}
