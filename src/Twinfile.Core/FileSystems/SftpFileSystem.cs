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
	private readonly SftpClient _client;

	private readonly SftpOptions _options;

	public string Id => $"sftp:{_options.User}@{_options.Host}:{_options.Port}";

	public string DisplayName { get; }

	public bool CanWrite => true;

	public bool PreservesTimestamps => true;

	public StringComparer NameComparer => StringComparer.Ordinal;

	public string Root => "/";

	public string Home { get; }

	private readonly SemaphoreSlim _resolveGate = new SemaphoreSlim(1, 1);

	private SftpFileSystem(SftpClient client, SftpOptions options, string displayName)
	{
		_client = client;
		_options = options;
		DisplayName = displayName;
		Home = client.WorkingDirectory;
	}

	public static async Task<SftpFileSystem> ConnectAsync(SftpOptions options, string displayName, CancellationToken ct = default(CancellationToken))
	{
		List<AuthenticationMethod> list = new List<AuthenticationMethod>();
		if (!string.IsNullOrEmpty(options.PrivateKeyPath))
		{
			PrivateKeyFile privateKeyFile = (string.IsNullOrEmpty(options.Password) ? new PrivateKeyFile(options.PrivateKeyPath) : new PrivateKeyFile(options.PrivateKeyPath, options.Password));
			list.Add(new PrivateKeyAuthenticationMethod(options.User, privateKeyFile));
		}
		else
		{
			list.Add(new PasswordAuthenticationMethod(options.User, options.Password ?? ""));
		}
		SftpClient client = new SftpClient(new ConnectionInfo(options.Host, options.Port, options.User, list.ToArray())
		{
			Timeout = TimeSpan.FromSeconds(15L)
		})
		{
			KeepAliveInterval = TimeSpan.FromSeconds(30L)
		};
		string seen = null;
		client.HostKeyReceived += (object? _, HostKeyEventArgs e) =>
		{
			seen = e.FingerPrintSHA256;
			e.CanTrust = seen == options.KnownFingerprint;
		};
		try
		{
			await client.ConnectAsync(ct);
			return new SftpFileSystem(client, options, displayName);
		}
		catch (Exception) when (seen != null && seen != options.KnownFingerprint)
		{
			client.Dispose();
			throw new UnknownHostKeyException(options.Host, seen, options.KnownFingerprint != null);
		}
		catch
		{
			client.Dispose();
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
				SftpFileAttributes sftpFileAttributes = await _client.GetAttributesAsync(path, ct);
				isDirectory = sftpFileAttributes.IsDirectory;
				size = sftpFileAttributes.Size;
			}
			catch (SshException)
			{
			}
		}
		return new FileEntry(f.Name, path, isDirectory, isDirectory ? 0 : size, f.LastWriteTimeUtc, f.Name.StartsWith('.'), f.IsSymbolicLink);
	}

	public async Task<FileEntry?> FindAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		try
		{
			SftpFileAttributes sftpFileAttributes = await _client.GetAttributesAsync(path, ct);
			string name = UnixPath.GetName(path);
			return new FileEntry(name, path, sftpFileAttributes.IsDirectory, sftpFileAttributes.IsDirectory ? 0 : sftpFileAttributes.Size, sftpFileAttributes.LastWriteTimeUtc, name.StartsWith('.'));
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
				if (modifiedUtc.HasValue)
				{
					DateTime valueOrDefault = modifiedUtc.GetValueOrDefault();
					_client.SetLastWriteTimeUtc(temp, valueOrDefault);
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

	public async Task CreateDirectoryAsync(string path, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		await _client.CreateDirectoryAsync(path, ct);
	}

	public async Task DeleteAsync(FileEntry entry, CancellationToken ct = default(CancellationToken))
	{
		await EnsureConnectedAsync(ct);
		if (!entry.IsDirectory || entry.IsLink)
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
		if ((object)(await FindAsync(newPath, ct)) != null)
		{
			throw new IOException(L.F($"{newPath} už existuje."));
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
