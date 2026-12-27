using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

	/// <summary>Všechna otevřená spojení, i ta, jejichž uložené připojení se mezitím změnilo.</summary>
	private readonly List<IFileSystem> _servers = new List<IFileSystem>();

	// Připojuje se mimo hlavní vlákno.
	private readonly Lock _connections = new Lock();

	/// <summary>Náhodné jméno a přístup jen pro vlastníka, aby soubory ze serveru nemohl podvrhnout jiný uživatel.</summary>
	private readonly Lazy<string> _temp = new Lazy<string>(() => Directory.CreateTempSubdirectory("Twinfile-").FullName);

	public Settings Settings { get; }

	public TagStore Tags { get; }

	public Shortcuts Shortcuts { get; }

	public Updates Updates { get; }

	public ScriptLibrary Scripts { get; }

	public AppState(string directory)
	{
		_settingsPath = Path.Combine(directory, "settings.json");
		Settings = JsonStore.Load<Settings>(_settingsPath);
		Settings.FontSize = Math.Clamp(Settings.FontSize, 10.0, 22.0);
		Shortcuts = new Shortcuts(Settings);
		L.Use(Settings.Language);
		Updates = new Updates(directory, AppInfo.Version);
		Scripts = new ScriptLibrary(Path.Combine(directory, "scripts"));
		Tags = new TagStore(Path.Combine(directory, "tags.json"));
	}

	public void Save()
	{
		JsonStore.Save(_settingsPath, Settings);
	}

	public IFileSystem? OpenArchive(string path)
	{
		if (_archives.TryGetValue(path, out IFileSystem? value))
		{
			return value;
		}
		IFileSystem? fileSystem = Archives.TryOpen(path);
		if (fileSystem == null)
		{
			return null;
		}
		return _archives[path] = fileSystem;
	}

	public IReadOnlyList<IFileSystem> Servers
	{
		get
		{
			lock (_connections)
			{
				return _servers.ToArray();
			}
		}
	}

	/// <summary>Příště se připojí znovu. Otevřené záložky zůstanou na starém spojení.</summary>
	public void Forget(ConnectionProfile profile)
	{
		lock (_connections)
		{
			_connected.Remove(profile);
		}
	}

	/// <summary>Otevřené spojení, nebo null.</summary>
	public IFileSystem? ServerOf(ConnectionProfile profile)
	{
		lock (_connections)
		{
			return _connected.GetValueOrDefault(profile);
		}
	}

	public async Task DisconnectAsync(IFileSystem server)
	{
		lock (_connections)
		{
			if (!_servers.Remove(server))
			{
				return;
			}
			foreach (ConnectionProfile profile in _connected.Where(c => c.Value == server).Select(c => c.Key).ToList())
			{
				_connected.Remove(profile);
			}
		}
		// Rozloučení se serverem může chvíli trvat.
		await Task.Run(async () => await server.DisposeAsync());
	}

	public bool IsConnected(ConnectionProfile profile)
	{
		return ServerOf(profile) != null;
	}

	public async Task<Location> ConnectAsync(ConnectionProfile profile, string? secret, CancellationToken ct)
	{
		if (ServerOf(profile) is { } value)
		{
			return new Location(value, value switch
			{
				SftpFileSystem sftp => sftp.Home,
				FtpFileSystem ftp => ftp.Home,
				_ => value.Root
			});
		}
		Location home = await Connections.OpenAsync(profile, secret, ct);
		// Sdílená složka se otevírá jako místní, nic se kvůli ní nedrží.
		if (profile.Kind != ConnectionKind.Smb)
		{
			lock (_connections)
			{
				_connected[profile] = home.FileSystem;
				_servers.Add(home.FileSystem);
			}
		}
		return home;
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
