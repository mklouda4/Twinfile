using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.Tests;

public sealed class FolderSizeTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	private readonly AppState _state;

	private readonly TabVm _tab;

	public FolderSizeTests()
	{
		foreach ((string name, int size) in new[] { ("mala", 10), ("velka", 5000) })
		{
			Directory.CreateDirectory(Path.Combine(_folder, "x", name));
			File.WriteAllBytes(Path.Combine(_folder, "x", name, "f.bin"), new byte[size]);
		}
		_state = new AppState(Path.Combine(_folder, "data"));
		_state.Settings.FolderSizes = false;
		_tab = new TabVm(_state, new Place(new Location(LocalFileSystem.Instance, Path.Combine(_folder, "x"))));
	}

	public void Dispose()
	{
		_tab.Dispose();
		TestCleanup.Delete(_folder);
	}

	private string Size(string name) => _tab.FolderSizeText(_tab.Rows.Single(r => r.Name == name));

	private async Task Mark(params string[] names)
	{
		_tab.Selected.Clear();
		_tab.Selected.UnionWith(names);
		_tab.SelectionChanged();
		for (int i = 0; i < 200 && (names.Any(n => Size(n) is "" or "…") || _tab.Status.EndsWith('…')); i++)
		{
			await Task.Delay(50);
		}
	}

	[Fact]
	public async Task Marked_folder_shows_its_size()
	{
		await _tab.ReloadAsync();
		Assert.Equal("", Size("mala"));

		await Mark("velka");
		Assert.Equal(Format.Size(5000), Size("velka"));
		Assert.Equal("", Size("mala"));
		Assert.EndsWith(Format.Size(5000), _tab.Status);

		await Mark("mala", "velka");
		Assert.EndsWith(Format.Size(5010), _tab.Status);

		await _tab.SortByAsync(SortColumn.Size);
		await _tab.SortByAsync(SortColumn.Size);
		Assert.Equal(["velka", "mala"], _tab.Rows.Select(r => r.Name));
	}

	private async Task Until(Func<bool> done)
	{
		for (int i = 0; i < 200 && !done(); i++)
		{
			await Task.Delay(50);
		}
		Assert.True(done());
	}

	[Fact]
	public async Task Shown_tab_measures_on_its_own_and_can_be_turned_off()
	{
		_state.Settings.FolderSizes = true;
		await _tab.SortByAsync(SortColumn.Size);
		await _tab.SortByAsync(SortColumn.Size);
		await _tab.ReloadAsync();
		await Task.Delay(500);
		Assert.Equal("", Size("velka"));

		_tab.IsShown = true;
		await Until(() => Size("mala") == Format.Size(10) && Size("velka") == Format.Size(5000));
		// Pořadí se srovná samo, až je spočítáno všechno.
		await Until(() => _tab.Rows[0].Name == "velka");
		Assert.Contains(Format.Size(5010) + " ·", _tab.Status);

		File.WriteAllBytes(Path.Combine(_folder, "x", "mala", "nový.bin"), new byte[90]);
		await _tab.RefreshAsync();
		await Until(() => Size("mala") == Format.Size(100));

		_state.Settings.FolderSizes = false;
		await _tab.ReloadAsync();
		Assert.Equal("", Size("mala"));
	}

	[Fact]
	public async Task Marking_again_measures_again()
	{
		await _tab.ReloadAsync();
		await Mark("mala");
		File.WriteAllBytes(Path.Combine(_folder, "x", "mala", "f.bin"), new byte[300]);
		await Mark();
		await Mark("mala");
		Assert.Equal(Format.Size(300), Size("mala"));
	}
}
