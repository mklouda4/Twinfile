using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;
using Twinfile.Web.Tests;

namespace Twinfile.App.Tests;

public sealed class DisconnectTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	private readonly FakeS3 _s3 = new();

	private readonly AppState _state;

	private readonly PanelVm _panel;

	private readonly ConnectionProfile _profile;

	public DisconnectTests()
	{
		_s3.Files["dokumenty/a.txt"] = "ahoj"u8.ToArray();
		_state = new AppState(_folder);
		_panel = new PanelVm(_state);
		_profile = new ConnectionProfile { Name = "Sklad", Kind = ConnectionKind.S3, Address = _s3.Address, User = "test" };
	}

	public void Dispose()
	{
		_s3.Dispose();
		foreach (TabVm tab in _panel.Tabs)
		{
			tab.Dispose();
		}
		// Načítání spuštěné přepnutím záložky může složku ještě chvilku držet.
		for (int i = 0; ; i++)
		{
			try
			{
				Directory.Delete(_folder, recursive: true);
				return;
			}
			catch (IOException) when (i < 40)
			{
				Thread.Sleep(50);
			}
		}
	}

	private async Task<Location> ConnectAsync() => await _state.ConnectAsync(_profile, "test", CancellationToken.None);

	private Location Local => new(LocalFileSystem.Instance, _folder);

	[Fact]
	public async Task Disconnecting_ends_the_connection()
	{
		Location server = await ConnectAsync();
		Assert.Same(server.FileSystem, (await ConnectAsync()).FileSystem);
		Assert.Same(server.FileSystem, Assert.Single(_state.Servers));

		await _state.DisconnectAsync(server.FileSystem);

		Assert.False(_state.IsConnected(_profile));
		Assert.Empty(_state.Servers);
		await Assert.ThrowsAsync<ObjectDisposedException>(() => server.FileSystem.ListAsync("/"));
		Assert.NotSame(server.FileSystem, (await ConnectAsync()).FileSystem);
	}

	[Fact]
	public async Task Changed_connection_stays_open_for_its_tabs()
	{
		Location server = await ConnectAsync();
		_state.Forget(_profile);

		Assert.False(_state.IsConnected(_profile));
		Assert.Same(server.FileSystem, Assert.Single(_state.Servers));
	}

	[Fact]
	public async Task Closing_a_server_closes_only_its_tabs()
	{
		Location server = await ConnectAsync();
		await _panel.AddTabAsync(new Place(Local));
		await _panel.AddTabAsync(new Place(server));
		await _panel.AddTabAsync(new Place(server with { Path = "/dokumenty" }));
		Assert.True(_panel.Tab!.IsOnServer);

		_panel.CloseServer(server.FileSystem);

		Assert.Equal(_folder, Assert.Single(_panel.Tabs).Location.Path);
		Assert.False(_panel.Tab!.IsOnServer);
	}

	[Fact]
	public async Task Last_tab_on_a_server_is_replaced_by_the_home_folder()
	{
		await _panel.AddTabAsync(new Place(await ConnectAsync()));
		TabVm tab = _panel.Tab!;
		List<TabVm> closed = [];
		_panel.TabClosed += closed.Add;

		_panel.CloseTab(tab);

		Assert.Same(tab, Assert.Single(closed));
		Assert.IsType<LocalFileSystem>(Assert.Single(_panel.Tabs).FileSystem);
		_panel.CloseTab(_panel.Tab!);
		Assert.Single(_panel.Tabs);
	}

	[Fact]
	public async Task Back_no_longer_offers_a_disconnected_server()
	{
		Location server = await ConnectAsync();
		await _panel.AddTabAsync(new Place(Local));
		TabVm tab = _panel.Tab!;
		await tab.GoAsync(new Place(server));
		await tab.GoAsync(new Place(Local));
		Assert.True(tab.Uses(server.FileSystem));

		tab.Forget(server.FileSystem);

		Assert.False(tab.Uses(server.FileSystem));
		await tab.BackAsync();
		Assert.Equal(_folder, tab.Location.Path);
		Assert.False(tab.CanBack);
	}

	[Fact]
	public async Task Archive_opened_from_a_server_belongs_to_it()
	{
		Place server = new(await ConnectAsync());
		string path = Path.Combine(_folder, "a.zip");
		ZipFileSystem.CreateEmpty(path);
		Location archive = new(_state.OpenArchive(path)!, "/");

		Assert.Same(server.Location.FileSystem, new Place(archive, server, "a.zip").Server);
		Assert.Null(new Place(archive, new Place(Local), "a.zip").Server);
		Assert.Null(new Place(archive).Server);
	}

	[Fact]
	public async Task Path_is_split_into_folders()
	{
		Place local = new(new Location(LocalFileSystem.Instance, @"D:\Projekty\Twinfile"));
		Assert.Equal([@"D:\", "Projekty", "Twinfile"], local.Parts.Select(p => p.Text));
		Assert.Equal([@"D:\", @"D:\Projekty", @"D:\Projekty\Twinfile"], local.Parts.Select(p => p.Place.Location.Path));
		Place share = new(new Location(LocalFileSystem.Instance, @"\\server\data\a"));
		Assert.Equal([@"\\server\data", "a"], share.Parts.Select(p => p.Text));

		Place server = new((await ConnectAsync()) with { Path = "/dokumenty/a" });
		Assert.Equal(["Sklad:/", "dokumenty", "a"], server.Parts.Select(p => p.Text));

		string path = Path.Combine(_folder, "a.zip");
		ZipFileSystem.CreateEmpty(path);
		Place archive = new(new Location(_state.OpenArchive(path)!, "/uvnitr"), local, "a.zip");
		Assert.Equal([@"D:\", "Projekty", "Twinfile", "a.zip", "uvnitr"], archive.Parts.Select(p => p.Text));
		Assert.Same(archive.Owner, archive.Parts[3].Place.Owner);
	}

	[Fact]
	public async Task Running_task_knows_what_it_uses()
	{
		IFileSystem server = (await ConnectAsync()).FileSystem;
		JobList jobs = new();
		TaskCompletionSource<OperationResult> work = new();
		Task running = jobs.RunAsync("Kopíruji", _ => work.Task, LocalFileSystem.Instance, server);

		Assert.Contains(server, Assert.Single(jobs.Running).Uses);
		work.SetResult(new OperationResult(1, 0, []));
		await running;
		Assert.Empty(jobs.Running);
	}
}
