using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;

namespace Twinfile.App.Tests;

public sealed class FolderSizeTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	private readonly TabVm _tab;

	public FolderSizeTests()
	{
		foreach ((string name, int size) in new[] { ("mala", 10), ("velka", 5000) })
		{
			Directory.CreateDirectory(Path.Combine(_folder, "x", name));
			File.WriteAllBytes(Path.Combine(_folder, "x", name, "f.bin"), new byte[size]);
		}
		_tab = new TabVm(new AppState(Path.Combine(_folder, "data")), new Place(new Location(LocalFileSystem.Instance, Path.Combine(_folder, "x"))));
	}

	public void Dispose()
	{
		_tab.Dispose();
		Directory.Delete(_folder, recursive: true);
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
