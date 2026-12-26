using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;

namespace Twinfile.App.Services;

public sealed class AppState
{
	private readonly string _settingsPath;

	private readonly Dictionary<string, IFileSystem> _archives = new Dictionary<string, IFileSystem>();

	private readonly Dictionary<ConnectionProfile, IFileSystem> _connected = new Dictionary<ConnectionProfile, IFileSystem>();

	/// <summary>Náhodné jméno a přístup jen pro vlastníka, aby soubory ze serveru nemohl podvrhnout jiný uživatel.</summary>
	private readonly Lazy<string> _temp = new Lazy<string>(() => Directory.CreateTempSubdirectory("Twinfile-").FullName);

	public Settings Settings { get; }

	public TagStore Tags { get; }

	public Shortcuts Shortcuts { get; }

	public AppState(string directory)
	{
		_settingsPath = Path.Combine(directory, "settings.json");
		Settings = JsonStore.Load<Settings>(_settingsPath);
		Settings.FontSize = Math.Clamp(Settings.FontSize, 10.0, 22.0);
		Shortcuts = new Shortcuts(Settings);
		L.Use(Settings.Language);
		Tags = new TagStore(Path.Combine(directory, "tags.json"));
	}

	public void Save()
	{
		JsonStore.Save(_settingsPath, Settings);
	}

	public IFileSystem? OpenArchive(string path)
	{
		if (_archives.TryGetValue(path, out IFileSystem value))
		{
			return value;
		}
		IFileSystem fileSystem = Archives.TryOpen(path);
		if (fileSystem == null)
		{
			return null;
		}
		return _archives[path] = fileSystem;
	}

	public void Forget(ConnectionProfile profile)
	{
		_connected.Remove(profile);
	}

	public bool IsConnected(ConnectionProfile profile)
	{
		return _connected.ContainsKey(profile);
	}

	public async Task<Location> ConnectAsync(ConnectionProfile profile, string? secret, CancellationToken ct)
	{
		if (_connected.TryGetValue(profile, out IFileSystem value))
		{
			return new Location(value, (value is SftpFileSystem sftpFileSystem) ? sftpFileSystem.Home : value.Root);
		}
		if (secret == null)
		{
			string protectedSecret = profile.ProtectedSecret;
			if (protectedSecret != null)
			{
				secret = Secrets.Unprotect(protectedSecret);
			}
		}
		switch (profile.Kind)
		{
		case ConnectionKind.Smb:
			if (OperatingSystem.IsWindows() && profile.User != "")
			{
				await SmbConnection.ConnectAsync(profile.Address, profile.User, secret);
			}
			return new Location(LocalFileSystem.Instance, profile.Address);
		case ConnectionKind.S3:
		{
			S3FileSystem s3 = new S3FileSystem(new S3Options(profile.Address, profile.User, secret ?? "", profile.Region), profile.Name);
			await s3.ListAsync("/", ct);
			_connected[profile] = s3;
			return new Location(s3, "/");
		}
		default:
		{
			SftpFileSystem sftpFileSystem2 = await SftpFileSystem.ConnectAsync(new SftpOptions(profile.Address, profile.Port, profile.User, secret, profile.PrivateKeyPath, profile.HostFingerprint), profile.Name, ct);
			_connected[profile] = sftpFileSystem2;
			return new Location(sftpFileSystem2, sftpFileSystem2.Home);
		}
		}
	}

	public async Task<string> MaterializeAsync(IFileSystem fs, FileEntry entry, CancellationToken ct)
	{
		if (fs is LocalFileSystem)
		{
			return entry.Path;
		}
		string text = NewTempFolder();
		CopyEngine.CheckName(LocalFileSystem.Instance, entry.Name);
		string path = Path.Combine(text, entry.Name);
		string result;
		await using (Stream source = await fs.OpenReadAsync(entry.Path, ct))
		{
			await LocalFileSystem.Instance.WriteAsync(path, source, entry.ModifiedUtc, ct);
			LocalFileSystem.CopyDownloadMark(fs, path, entry.ModifiedUtc);
			result = path;
		}
		return result;
	}

	/// <summary>Prázdná složka, která se i s obsahem smaže při ukončení.</summary>
	public string NewTempFolder()
	{
		return Directory.CreateDirectory(Path.Combine(_temp.Value, Guid.NewGuid().ToString("N").Substring(0, 8))).FullName;
	}

	/// <summary>Dočasný soubor se zadaným jménem; smaže se při ukončení.</summary>
	public async Task<string> WriteTempAsync(string name, byte[] content)
	{
		CopyEngine.CheckName(LocalFileSystem.Instance, name);
		string folder = NewTempFolder();
		string path = Path.Combine(folder, name);
		await File.WriteAllBytesAsync(path, content);
		return path;
	}

	public void CleanTemp()
	{
		try
		{
			if (_temp.IsValueCreated && Directory.Exists(_temp.Value))
			{
				Directory.Delete(_temp.Value, recursive: true);
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
		}
	}
}
