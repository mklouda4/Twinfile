using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using Twinfile.Core.Localization;

namespace Twinfile.Core.FileSystems;

public sealed class SftpFileSystem : IFileSystem, IAsyncDisposable
{
	private readonly ISftpClient _client;

	private readonly SftpOptions _options;

	public string Id => $"sftp:{_options.User}@{_options.Host}:{_options.Port}";

	public string StorageId => $"sftp:{_options.User}@{_options.Host.ToLowerInvariant()}:{_options.Port}";

	public string DisplayName { get; }

	public bool CanWrite => true;

	public bool PreservesTimestamps => true;

	public StringComparer NameComparer => StringComparer.Ordinal;

	public string Root => "/";

	public string Home { get; }

	private readonly SemaphoreSlim _resolveGate = new SemaphoreSlim(1, 1);

	internal SftpFileSystem(ISftpClient client, SftpOptions options, string displayName)
	{
		_client = client;
		_options = options;
		DisplayName = displayName;
		Home = client.WorkingDirectory;
	}

	public static async Task<SftpFileSystem> ConnectAsync(SftpOptions options, string displayName, CancellationToken ct = default(CancellationToken))
	{
		return new SftpFileSystem(await SshConnection.ConnectAsync(options, (ConnectionInfo info) => new SftpClient(info), ct), options, displayName);
	}

	/// <summary>Otevře na stejném serveru shell se stejným přihlášením.</summary>
	public Task<SshShell> OpenShellAsync(string directory, CancellationToken ct = default(CancellationToken))
	{
		return SshShell.OpenAsync(_options, (directory == Home) ? null : directory, ct);
	}

	public string Combine(string directory, string name)
	{
		return UnixPath.Combine(directory, name);
	}

	public string? GetParent(string path)
	{
		return UnixPath.GetParent(path);
	}

	private async Task EnsureConnectedAsync(CancellationToken ct)
	{
		if (!_client.IsConnected)
		{
			await _client.ConnectAsync(ct);
		}
	}

	public async Task<IReadOnlyList<FileEntry>> ListAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		List<FileEntry> result = new List<FileEntry>();
		await foreach (ISftpFile item in _client.ListDirectoryAsync(path, ct))
		{
			string name = item.Name;
			if ((!(name == ".") && !(name == "..")) || 1 == 0)
			{
				List<FileEntry> list = result;
				list.Add(await ToEntryAsync(item, UnixPath.Combine(path, item.Name), ct));
			}
		}
		return result;
	}

	private async Task<FileEntry> ToEntryAsync(ISftpFile f, string path, CancellationToken ct)
	{
		bool isDirectory = f.IsDirectory;
		long size = f.Length;
		if (f.IsSymbolicLink)
		{
			try
			{
				ISftpFile target = await _client.GetAsync(path, ct);
				isDirectory = target.IsDirectory;
				size = target.Length;
			}
			catch (SshException)
			{
			}
		}
		string name = UnixPath.GetName(path);
		return new FileEntry(name, path, isDirectory, isDirectory ? 0 : size, f.LastWriteTimeUtc, name.StartsWith('.'), f.IsSymbolicLink);
	}

	/// <summary>
	/// Položka z výpisu nadřazené složky. SSH.NET v zadané cestě rozbalí odkazy, takže by smazal nebo přejmenoval cíl
	/// odkazu; jen položka z výpisu pracuje s odkazem samotným.
	/// </summary>
	private async Task<ISftpFile?> FindListedAsync(string path, CancellationToken ct)
	{
		if (UnixPath.GetParent(path) is not { Length: > 0 } parent)
		{
			return null;
		}
		string name = UnixPath.GetName(path);
		await foreach (ISftpFile item in _client.ListDirectoryAsync(parent, ct))
		{
			if (item.Name == name)
			{
				return item;
			}
		}
		return null;
	}

	public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		try
		{
			ISftpFile file = await _client.GetAsync(path, ct);
			if (file.FullName == path)
			{
				return await ToEntryAsync(file, path, ct);
			}
			// Odkazem je některá nadřazená složka, nebo položka sama. To pozná jen výpis složky.
			try
			{
				return await ToEntryAsync(await FindListedAsync(path, ct) ?? file, path, ct);
			}
			catch (SftpPermissionDeniedException)
			{
				// Bez výpisu to nejde zjistit; jako odkaz se aspoň nikdy nesmaže obsah cíle.
				return await ToEntryAsync(file, path, ct) with { IsLink = true };
			}
		}
		catch (SftpPathNotFoundException)
		{
			return null;
		}
	}

	public async Task<Stream> OpenReadAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		return await _client.OpenAsync(path, FileMode.Open, FileAccess.Read, ct);
	}

	public async Task WriteAsync(string path, Stream content, DateTime? modifiedUtc, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		string temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".twtmp";
		try
		{
			await using (SftpFileStream target = await _client.OpenAsync(temp, FileMode.CreateNew, FileAccess.Write, ct))
			{
				await content.CopyToAsync(target, 262144, ct);
			}
			await Task.Run(() =>
			{
				if (modifiedUtc is { } modified)
				{
					_client.SetLastWriteTimeUtc(temp, modified);
				}
				try
				{
					_client.RenameFile(temp, path, isPosix: true);
				}
				catch (NotSupportedException)
				{
					if (_client.Exists(path))
					{
						_client.DeleteFile(path);
					}
					_client.RenameFile(temp, path);
				}
			}, ct);
		}
		catch
		{
			try
			{
				if (_client.IsConnected)
				{
					await _client.DeleteFileAsync(temp, CancellationToken.None);
				}
			}
			catch (SshException)
			{
			}
			throw;
		}
	}

	/// <summary>
	/// Zapisuje přímo do souboru. Výměna přes dočasný soubor by změnila práva i vlastníka a z odkazu udělala běžný soubor.
	/// </summary>
	public async Task OverwriteAsync(string path, Stream content, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		await using SftpFileStream target = await _client.OpenAsync(path, FileMode.Create, FileAccess.Write, ct);
		await content.CopyToAsync(target, 262144, ct);
	}

	public async Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		await _client.CreateDirectoryAsync(path, ct);
	}

	public async Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		if (entry.IsLink)
		{
			ISftpFile link = await FindListedAsync(entry.Path, ct) ?? throw new FileNotFoundException(L.F($"{entry.Path} už neexistuje."));
			await link.DeleteAsync(ct);
			return;
		}
		if (!entry.IsDirectory)
		{
			await _client.DeleteFileAsync(entry.Path, ct);
			return;
		}
		foreach (FileEntry item in await ListAsync(entry.Path, ct))
		{
			await DeleteAsync(item, ct);
		}
		await _client.DeleteDirectoryAsync(entry.Path, ct);
	}

	public async Task RenameAsync(FileEntry entry, string newPath, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		if ((await FindAsync(newPath, ct)) is not null)
		{
			throw new IOException(L.F($"{newPath} už existuje."));
		}
		if (entry.IsLink)
		{
			ISftpFile link = await FindListedAsync(entry.Path, ct) ?? throw new FileNotFoundException(L.F($"{entry.Path} už neexistuje."));
			await Task.Run(() => link.MoveTo(newPath), ct);
			return;
		}
		await _client.RenameFileAsync(entry.Path, newPath, ct);
	}

	/// <summary>
	/// SSH.NET neumí cestu přeložit přímo, ale po změně pracovní složky vrací její skutečnou cestu.
	/// Ostatní operace používají jen absolutní cesty, takže jim změna nevadí.
	/// </summary>
	public async Task<string> ResolveDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await _resolveGate.WaitAsync(ct);
		try
		{
			await EnsureConnectedAsync(ct);
			await _client.ChangeDirectoryAsync(path, ct);
			return _client.WorkingDirectory;
		}
		finally
		{
			_resolveGate.Release();
		}
	}

	public ValueTask DisposeAsync()
	{
		_client.Dispose();
		return ValueTask.CompletedTask;
	}
}
