using Twinfile.App.Services;
using Twinfile.App.ViewModels;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Localization;

namespace Twinfile.App.Tests;

public sealed class ListAndShortcutTests : IDisposable
{
	private readonly string _folder = Directory.CreateTempSubdirectory("Twinfile-").FullName;

	public ListAndShortcutTests() => L.Use("cs");

	public void Dispose() => TestCleanup.Delete(_folder);

	[Theory]
	[InlineData("Ctrl+D1", "Ctrl+1")]
	[InlineData("D", "D")]
	[InlineData("Delete", "Delete")]
	[InlineData("Alt+NumPad5", "Alt+Num 5")]
	[InlineData("NumLock", "NumLock")]
	[InlineData("Ctrl+Shift+OemComma", "Ctrl+Shift+,")]
	[InlineData("Ctrl+OemPlus", "Ctrl++")]
	[InlineData("Right", "→")]
	[InlineData("Space", "Mezerník")]
	[InlineData("F12", "F12")]
	[InlineData("", "")]
	public void Shortcut_is_shown_readably(string keys, string expected) => Assert.Equal(expected, Shortcuts.Display(keys));

	[Theory]
	[InlineData("K", false)]
	[InlineData("Shift+K", false)]
	[InlineData("Ctrl+K", true)]
	[InlineData("F1", true)]
	[InlineData("Shift+F12", true)]
	[InlineData("F", false)]
	[InlineData("Ctrl+A", false)]
	public void Main_window_accepts_only_usable_shortcuts(string keys, bool allowed)
	{
		Assert.Equal(allowed, Shortcuts.Problem(ShortcutScope.Main, keys) == null);
	}

	[Fact]
	public void Compare_window_accepts_plain_keys()
	{
		Assert.Null(Shortcuts.Problem(ShortcutScope.Compare, "K"));
		Assert.NotNull(Shortcuts.Problem(ShortcutScope.Compare, "Escape"));
	}

	[Theory]
	[InlineData(0, "0 B")]
	[InlineData(1023, "1023 B")]
	[InlineData(1024, "1,0 kB")]
	[InlineData(10 * 1024 * 1024, "10 MB")]
	[InlineData(5L << 50, "5,0 PB")]
	public void Size_has_suitable_unit(long bytes, string expected) => Assert.Equal(expected, Format.Size(bytes));

	[Theory]
	[InlineData(0, "0 souborů")]
	[InlineData(1, "1 soubor")]
	[InlineData(4, "4 soubory")]
	[InlineData(5, "5 souborů")]
	public void Count_is_declined(int count, string expected) => Assert.Equal(expected, Format.Files(count));

	[Fact]
	public async Task Folders_stay_on_top_in_every_order()
	{
		Directory.CreateDirectory(Path.Combine(_folder, "zeta"));
		Directory.CreateDirectory(Path.Combine(_folder, "Alfa.x"));
		Add("a10.txt", 3, 1);
		Add("a2.txt", 1, 3);
		Add("č.bin", 2, 2);
		Add("d.BIN", 2, 4);
		using TabVm tab = new(new AppState(Path.Combine(_folder, "zeta")), new Place(new Location(LocalFileSystem.Instance, _folder)));
		await tab.ReloadAsync();
		Assert.Equal("Alfa.x zeta a2.txt a10.txt č.bin d.BIN", Names());
		await tab.SortByAsync(SortColumn.Name);
		Assert.Equal("zeta Alfa.x d.BIN č.bin a10.txt a2.txt", Names());
		await tab.SortByAsync(SortColumn.Size);
		Assert.Equal("Alfa.x zeta a2.txt č.bin d.BIN a10.txt", Names());
		await tab.SortByAsync(SortColumn.Extension);
		Assert.Equal("Alfa.x zeta č.bin d.BIN a2.txt a10.txt", Names());

		Assert.Equal("Alfa.x", Assert.Single(tab.Targets).Name);
		tab.Selected.UnionWith(["a2.txt", "č.bin"]);
		Assert.Equal(["č.bin", "a2.txt"], tab.Targets.Select(e => e.Name));

		string Names() => string.Join(' ', tab.Rows.Select(r => r.Name));
	}

	private void Add(string name, int size, int hour)
	{
		string path = Path.Combine(_folder, name);
		File.WriteAllBytes(path, new byte[size]);
		File.SetLastWriteTimeUtc(path, new DateTime(2024, 5, 17, hour, 0, 0, DateTimeKind.Utc));
	}

	[Fact]
	public void Cursor_moves_to_the_nearest_remaining_item()
	{
		FileEntry[] rows = [.. Enumerable.Range(0, 200_000).Select(i => new FileEntry($"{i}", $"/{i}", false, 0, default))];

		Assert.Equal("5", TabVm.NextAfter(rows, 3, rows[3..5])?.Name);
		Assert.Equal("2", TabVm.NextAfter(rows, 3, rows[3..])?.Name);
		// Kdyby čas rostl s druhou mocninou počtu, trvalo by to minuty.
		Assert.Null(TabVm.NextAfter(rows, 3, rows));
	}
}
