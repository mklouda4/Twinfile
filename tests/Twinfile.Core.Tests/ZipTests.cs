using System.IO.Compression;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

/// <summary>Zápis do ZIPu jde přes dočasnou kopii archivu, která se vymění až na konci.</summary>
public sealed class ZipTests : IDisposable
{
	private readonly TestFolder _t = new();

	private readonly ZipFileSystem _zip;

	public ZipTests()
	{
		_t.MakeDirectory("a");
		_t.MakeDirectory("b");
		_t.MakeDirectory("z");
		using (ZipArchive archive = ZipFile.Open(_t["z/test.zip"], ZipArchiveMode.Create))
		{
			foreach ((string name, string text) in new[] { ("d/x.txt", "x"), ("d/sub/y.txt", "yy"), ("dx.txt", "sousedni") })
			{
				using StreamWriter writer = new(archive.CreateEntry(name).Open());
				writer.Write(text);
			}
		}
		_zip = new ZipFileSystem(_t["z/test.zip"]);
	}

	public void Dispose() => _t.Dispose();

	private Location Root => new(_zip, "/");

	/// <summary>Obsah archivu přečtený přímo z disku, ne přes testovaný kód.</summary>
	private Dictionary<string, string> Content()
	{
		using ZipArchive archive = ZipFile.OpenRead(_t["z/test.zip"]);
		return archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToDictionary(e => e.FullName, e =>
		{
			using StreamReader reader = new(e.Open());
			return reader.ReadToEnd();
		});
	}

	private void AssertNoTemporaryFile() => Assert.Equal(["test.zip"], _t.Tree("z"));

	[Fact]
	public async Task Move_into_zip_and_back()
	{
		_t.Write("a/n/f.txt", "source");

		OperationResult there = await Copying.Run(await Copying.Items(_t.At("a"), Root, "n"), move: true);
		Assert.Empty(there.Errors);
		Assert.Empty(_t.Tree("a"));
		Assert.Equal("source", Content()["n/f.txt"]);
		Assert.Equal("x", Content()["d/x.txt"]);

		OperationResult back = await Copying.Run(await Copying.Items(Root, _t.At("b"), "n"), move: true);
		Assert.Empty(back.Errors);
		Assert.Equal("source", _t.Read("b/n/f.txt"));
		Assert.DoesNotContain("n/f.txt", Content().Keys);
		AssertNoTemporaryFile();
	}

	[Fact]
	public async Task Cancelled_move_into_zip_changes_nothing()
	{
		using CancellationTokenSource stop = new();
		RemoteFileSystem remote = new()
		{
			OnRead = (path, s) => path.EndsWith("2.txt") ? new InterruptedStream(s, stop.Cancel) : s
		};
		_t.Write("a/1.txt", "source");
		_t.Write("a/2.txt", "source");
		IReadOnlyList<CopyItem> items = await Copying.Items(_t.At("a", remote), Root, "1.txt", "2.txt");

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Copying.Run(items, move: true, ct: stop.Token));

		Assert.Equal(["1.txt", "2.txt"], _t.Tree("a"));
		Assert.Equal(3, Content().Count);
		AssertNoTemporaryFile();
	}

	[Fact]
	public async Task Overwrite_in_zip_leaves_single_entry()
	{
		_t.Write("a/dx.txt", "source");

		await Copying.Run(await Copying.Items(_t.At("a"), Root, "dx.txt"), move: false, ConflictChoice.Overwrite);

		Assert.Equal("source", Content()["dx.txt"]);
		Assert.Equal(3, Content().Count);
	}

	[Fact]
	public async Task Delete_folder_keeps_similarly_named_file()
	{
		await _zip.DeleteAsync((await _zip.FindAsync("/d"))!);

		Assert.Equal(["dx.txt"], Content().Keys);
		Assert.Null(await _zip.FindAsync("/d"));
		AssertNoTemporaryFile();
	}

	[Fact]
	public async Task Rename_folder_keeps_content_and_refuses_existing_name()
	{
		FileEntry folder = (await _zip.FindAsync("/d"))!;
		await Assert.ThrowsAsync<IOException>(() => _zip.RenameAsync(folder, "/dx.txt"));
		Assert.Equal(3, Content().Count);

		await _zip.RenameAsync(folder, "/e");

		Assert.Equal(["dx.txt", "e/sub/y.txt", "e/x.txt"], Content().Keys.Order(StringComparer.Ordinal));
		Assert.Equal("yy", Content()["e/sub/y.txt"]);
		AssertNoTemporaryFile();
	}
}
