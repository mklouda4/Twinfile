using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Twinfile.Core.Localization;
using Twinfile.Core.Storage;

namespace Twinfile.App.Services;

/// <param name="Notes">Text vydání tak, jak ho sestavil version.ps1.</param>
/// <param name="Setup">Adresa instalátoru.</param>
/// <param name="Hash">SHA-256 instalátoru podle GitHubu.</param>
public sealed record Update(string Version, string Notes, string Page, string Setup, string Hash, long Size);

/// <summary>
/// Nové verze na GitHubu. Ptá se jednou denně a nic nestahuje ani neinstaluje, dokud o to uživatel neřekne nebo si nezapne automatickou aktualizaci.
/// Stahuje se jen z vydání tohohle projektu a spustí se jen soubor, který odpovídá otisku z GitHubu.
/// </summary>
public sealed class Updates
{
	private sealed class Saved
	{
		public DateTime Checked { get; set; }

		public Update? Found { get; set; }

		/// <summary>Poslední automatická aktualizace, i když žádná nová verze nebyla.</summary>
		public DateTime Automatic { get; set; }
	}

	private const string Project = "https://github.com/mklouda4/Twinfile/";

	private const string Latest = "https://api.github.com/repos/mklouda4/Twinfile/releases/latest";

	private const string TempPrefix = "Twinfile-update-";

	private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B0B7C0E-3C39-4E0B-9C55-6E2F1B7D52A4}_is1";

	private readonly string _path;

	private readonly string _current;

	private readonly HttpClient _http;

	private readonly Saved _saved;

	public Updates(string directory, string current, HttpMessageHandler? handler = null)
	{
		_path = Path.Combine(directory, "updates.json");
		_current = current;
		_http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15.0) }) { Timeout = Timeout.InfiniteTimeSpan };
		// Bez jména programu GitHub odpověď odmítne.
		_http.DefaultRequestHeaders.UserAgent.ParseAdd("Twinfile");
		_saved = JsonStore.Load<Saved>(_path);
	}

	/// <summary>Novější verze, než která běží, nebo null.</summary>
	public Update? Available => _saved.Found is { } found && IsNewer(found.Version, _current) && IsTrusted(found) ? found : null;

	/// <summary>Vývojová verze má číslo 0.0.0, ta by nabízela aktualizaci pořád.</summary>
	public bool IsDue(DateTime now) => !_current.StartsWith("0.0.0", StringComparison.Ordinal) && (now - _saved.Checked).Duration() >= TimeSpan.FromDays(1.0);

	/// <summary>Nastavený čas už nastal a od té doby se automatická aktualizace nezkoušela. Zmeškaný čas se tak dožene.</summary>
	/// <param name="now">Místní čas.</param>
	public bool IsAutomaticDue(DateTime now, TimeOnly time)
	{
		DateTime planned = now.Date + time.ToTimeSpan();
		if (planned > now)
		{
			planned = planned.AddDays(-1.0);
		}
		DateTime last = _saved.Automatic.ToLocalTime();
		return !_current.StartsWith("0.0.0", StringComparison.Ordinal) && (last < planned || last > now);
	}

	/// <summary>Další automatická aktualizace bude až v příští nastavený čas.</summary>
	public void SkipAutomatic(DateTime now)
	{
		_saved.Automatic = now.ToUniversalTime();
		JsonStore.Save(_path, _saved);
	}

	/// <summary>Přenosná verze a Linux instalátor nemají.</summary>
	public static bool CanInstall => OperatingSystem.IsWindows() && IsInstalled(new CurrentUserRegistry(), Environment.ProcessPath);

	/// <summary>Instalaci zná jen Windows; přenosnou verzi si uživatel vymění sám.</summary>
	public static bool IsInstalled(IRegistryValues registry, string? program)
	{
		return registry.Read(Uninstall, "InstallLocation") is { Length: > 0 } folder && Path.GetDirectoryName(program) is { } own
			&& Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(own), StringComparison.OrdinalIgnoreCase);
	}

	public static bool IsNewer(string version, string current)
	{
		return Version.TryParse(version, out Version? a) && Version.TryParse(current.Split('-')[0], out Version? b) && a > b;
	}

	public async Task CheckAsync(CancellationToken ct = default)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
		limit.CancelAfter(TimeSpan.FromSeconds(30.0));
		try
		{
			using HttpResponseMessage response = await _http.GetAsync(Latest, limit.Token);
			response.EnsureSuccessStatusCode();
			_saved.Found = Read(await response.Content.ReadAsStringAsync(limit.Token));
		}
		catch (OperationCanceledException) when (!ct.IsCancellationRequested)
		{
			throw new IOException(L.T("GitHub neodpovídá."));
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException or FormatException)
		{
			throw new IOException(L.T("GitHub poslal nečekanou odpověď."));
		}
		_saved.Checked = DateTime.UtcNow;
		JsonStore.Save(_path, _saved);
	}

	private static Update? Read(string json)
	{
		using JsonDocument document = JsonDocument.Parse(json);
		JsonElement release = document.RootElement;
		JsonElement setup = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == "Twinfile-setup.exe");
		if (setup.ValueKind == JsonValueKind.Undefined || !setup.TryGetProperty("digest", out JsonElement digest) || digest.GetString() is not { } hash || !hash.StartsWith("sha256:", StringComparison.Ordinal))
		{
			return null;
		}
		Update update = new Update(release.GetProperty("tag_name").GetString()!.TrimStart('v'), release.GetProperty("body").GetString() ?? "", release.GetProperty("html_url").GetString()!,
			setup.GetProperty("browser_download_url").GetString()!, hash["sha256:".Length..], setup.GetProperty("size").GetInt64());
		return IsTrusted(update) ? update : null;
	}

	private static bool IsTrusted(Update update)
	{
		return update.Page.StartsWith(Project + "releases/", StringComparison.Ordinal) && update.Setup.StartsWith(Project + "releases/download/", StringComparison.Ordinal);
	}

	/// <summary>Stáhne instalátor do nové složky a vrátí cestu k němu.</summary>
	/// <param name="progress">Hotová část od 0 do 1.</param>
	public async Task<string> DownloadAsync(Update update, IProgress<double>? progress, CancellationToken ct)
	{
		CleanTemp();
		string path = Path.Combine(Directory.CreateTempSubdirectory(TempPrefix).FullName, "Twinfile-setup.exe");
		using HttpResponseMessage response = await _http.GetAsync(update.Setup, HttpCompletionOption.ResponseHeadersRead, ct);
		response.EnsureSuccessStatusCode();
		await using (Stream source = await response.Content.ReadAsStreamAsync(ct))
		await using (FileStream target = File.Create(path))
		{
			byte[] buffer = new byte[131072];
			long done = 0L;
			int percent = -1;
			while (true)
			{
				using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
				limit.CancelAfter(TimeSpan.FromSeconds(60.0));
				int read;
				try
				{
					read = await source.ReadAsync(buffer, limit.Token);
				}
				catch (OperationCanceledException) when (!ct.IsCancellationRequested)
				{
					throw new IOException(L.T("GitHub neodpovídá."));
				}
				if (read == 0)
				{
					break;
				}
				done += read;
				if (done > update.Size)
				{
					throw Damaged();
				}
				await target.WriteAsync(buffer.AsMemory(0, read), ct);
				if (percent != (percent = (int)(done * 100L / update.Size)))
				{
					progress?.Report(percent / 100.0);
				}
			}
		}
		await using FileStream check = File.OpenRead(path);
		await VerifyAsync(check, update, ct);
		return path;
	}

	/// <summary>Spustí instalátor. Ten počká, až se Twinfile zavře, a po instalaci ho zase otevře.</summary>
	public static async Task InstallAsync(Update update, string setup)
	{
		// Otevřený soubor do spuštění nikdo nevymění.
		await using FileStream locked = new FileStream(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
		await VerifyAsync(locked, update, CancellationToken.None);
		ProcessStartInfo start = new ProcessStartInfo(setup) { UseShellExecute = false };
		foreach (string option in new[] { "/SILENT", "/NORESTART", "/UPDATE=1" })
		{
			start.ArgumentList.Add(option);
		}
		Process.Start(start)?.Dispose();
	}

	private static async Task VerifyAsync(FileStream file, Update update, CancellationToken ct)
	{
		if (!Convert.ToHexString(await SHA256.HashDataAsync(file, ct)).Equals(update.Hash, StringComparison.OrdinalIgnoreCase))
		{
			throw Damaged();
		}
	}

	private static IOException Damaged()
	{
		return new IOException(L.T("Stažený instalátor neodpovídá tomu na GitHubu, proto se nespustí. Zkus to znovu."));
	}

	/// <summary>Instalátory z minulých aktualizací.</summary>
	private static void CleanTemp()
	{
		foreach (string folder in Directory.GetDirectories(Path.GetTempPath(), TempPrefix + "*"))
		{
			try
			{
				Directory.Delete(folder, recursive: true);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
			}
		}
	}
}
