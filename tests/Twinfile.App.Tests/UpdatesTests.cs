using System.Net;
using System.Security.Cryptography;
using System.Text;
using Twinfile.App.Services;

namespace Twinfile.App.Tests;

public sealed class UpdatesTests : IDisposable
{
	private const string Base = "https://github.com/mklouda4/Twinfile/releases/";

	private static readonly byte[] Setup = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("instalátor ", 40000)));

	private readonly string _folder = Directory.CreateTempSubdirectory("twinfile-updates-").FullName;

	private readonly List<string> _downloaded = [];

	private sealed class FakeGitHub(string json, byte[] setup) : HttpMessageHandler
	{
		public HttpStatusCode Status = HttpStatusCode.OK;

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
		{
			Assert.NotEmpty(request.Headers.UserAgent);
			HttpContent content = request.RequestUri!.Host == "api.github.com" ? new StringContent(json) : new ByteArrayContent(setup);
			return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
		}
	}

	private sealed class Installed(string? folder) : IRegistryValues
	{
		public string? Read(string key, string name) => name == "InstallLocation" ? folder : null;

		public void Write(string key, string name, string value) => throw new NotSupportedException();

		public void Remove(string key, string name) => throw new NotSupportedException();

		public void RemoveKey(string key) => throw new NotSupportedException();
	}

	private static string Json(string version = "1.0.7", string? setup = null, string? hash = null, int? size = null)
	{
		hash ??= Convert.ToHexStringLower(SHA256.HashData(Setup));
		return $$"""
			{"tag_name":"v{{version}}","html_url":"{{Base}}tag/v{{version}}","body":"- **Novinka**\n  - popis",
			"assets":[{"name":"Twinfile.exe","size":1,"digest":null,"browser_download_url":"{{Base}}download/x/Twinfile.exe"},
			{"name":"Twinfile-setup.exe","size":{{size ?? Setup.Length}},"digest":"sha256:{{hash}}","browser_download_url":"{{setup ?? Base + "download/x/Twinfile-setup.exe"}}"}]}
			""";
	}

	private Updates Create(string json, string current = "1.0.6", byte[]? setup = null) => new(_folder, current, new FakeGitHub(json, setup ?? Setup));

	[Theory]
	[InlineData("1.0.7", "1.0.6", true)]
	[InlineData("1.0.10", "1.0.9", true)]
	[InlineData("1.0.6", "1.0.6", false)]
	[InlineData("1.0.5", "1.0.6", false)]
	[InlineData("nesmysl", "1.0.6", false)]
	public void Compares_versions_as_numbers(string version, string current, bool newer)
	{
		Assert.Equal(newer, Updates.IsNewer(version, current));
	}

	[Fact]
	public async Task Finds_a_new_version_and_remembers_it()
	{
		Updates updates = Create(Json());
		Assert.Null(updates.Available);
		Assert.True(updates.IsDue(DateTime.UtcNow));
		await updates.CheckAsync();
		Assert.Equal("1.0.7", updates.Available!.Version);

		Updates restarted = Create("");
		Assert.Equal("1.0.7", restarted.Available!.Version);
		Assert.False(restarted.IsDue(DateTime.UtcNow));
		Assert.True(restarted.IsDue(DateTime.UtcNow.AddDays(1.1)));
		Assert.Null(Create("", current: "1.0.7").Available);
	}

	[Fact]
	public void Development_build_does_not_ask()
	{
		Assert.False(Create("", current: "0.0.0-dev").IsDue(DateTime.UtcNow));
	}

	[Fact]
	public void Automatic_update_runs_once_after_the_chosen_time()
	{
		TimeOnly time = new(15, 0);
		DateTime day = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Local);
		Updates updates = Create("");
		updates.SkipAutomatic(day.AddHours(14));
		Assert.False(updates.IsAutomaticDue(day.AddHours(14.9), time));
		Assert.True(updates.IsAutomaticDue(day.AddHours(15), time));

		updates.SkipAutomatic(day.AddHours(15.1));
		Updates restarted = Create("");
		Assert.False(restarted.IsAutomaticDue(day.AddHours(23), time));
		Assert.False(restarted.IsAutomaticDue(day.AddHours(38.9), time));
		Assert.True(restarted.IsAutomaticDue(day.AddHours(39), time));
		// Zmeškaný čas se dožene i další den dopoledne.
		Assert.True(restarted.IsAutomaticDue(day.AddHours(57), time));
		Assert.False(Create("", current: "0.0.0-dev").IsAutomaticDue(day.AddHours(57), time));
	}

	[Theory]
	[InlineData("https://example.com/Twinfile-setup.exe")]
	[InlineData("https://github.com/nekdo/Twinfile/releases/download/x/Twinfile-setup.exe")]
	[InlineData("http://github.com/mklouda4/Twinfile/releases/download/x/Twinfile-setup.exe")]
	public async Task Ignores_an_installer_from_elsewhere(string address)
	{
		Updates updates = Create(Json(setup: address));
		await updates.CheckAsync();
		Assert.Null(updates.Available);
	}

	[Theory]
	[InlineData("není json")]
	[InlineData("{}")]
	[InlineData("[]")]
	public async Task Unexpected_answer_is_a_readable_error(string json)
	{
		await Assert.ThrowsAsync<IOException>(() => Create(json).CheckAsync());
	}

	[Fact]
	public async Task Failed_check_is_tried_again()
	{
		Updates updates = new(_folder, "1.0.6", new FakeGitHub(Json(), Setup) { Status = HttpStatusCode.Forbidden });
		await Assert.ThrowsAsync<HttpRequestException>(() => updates.CheckAsync());
		Assert.True(updates.IsDue(DateTime.UtcNow));
	}

	[Fact]
	public async Task Downloads_the_installer()
	{
		Updates updates = Create(Json());
		await updates.CheckAsync();
		string path = await updates.DownloadAsync(updates.Available!, null, default);
		_downloaded.Add(path);
		Assert.Equal(Setup, await File.ReadAllBytesAsync(path));
	}

	[Fact]
	public async Task Refuses_a_different_installer()
	{
		byte[] changed = [.. Setup];
		changed[1000] ^= 1;
		foreach (byte[] wrong in new[] { changed, Setup[..^1], [.. Setup, 0] })
		{
			Updates updates = Create(Json(), setup: wrong);
			await updates.CheckAsync();
			await Assert.ThrowsAsync<IOException>(() => updates.DownloadAsync(updates.Available!, null, default));
		}
	}

	[Fact]
	public async Task Does_not_start_an_installer_changed_after_download()
	{
		Updates updates = Create(Json());
		await updates.CheckAsync();
		string path = await updates.DownloadAsync(updates.Available!, null, default);
		_downloaded.Add(path);
		await File.AppendAllTextAsync(path, "navíc");
		await Assert.ThrowsAsync<IOException>(() => Updates.InstallAsync(updates.Available!, path));
	}

	[Fact]
	public void Knows_the_installed_copy_from_the_portable_one()
	{
		string folder = Path.Combine(_folder, "Twinfile");
		string program = Path.Combine(folder, "Twinfile.exe");
		Assert.True(Updates.IsInstalled(new Installed(folder + Path.DirectorySeparatorChar), program));
		Assert.False(Updates.IsInstalled(new Installed(folder + " - Copy"), program));
		Assert.False(Updates.IsInstalled(new Installed(null), program));
	}

	public void Dispose()
	{
		TestCleanup.Delete(_folder);
		foreach (string path in _downloaded)
		{
			TestCleanup.Delete(Path.GetDirectoryName(path)!);
		}
	}
}
