using System.IO.Compression;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

/// <summary>Malé soubory se kopírují souběžně, výsledek má být stejný jako po jednom.</summary>
public sealed class ManyFilesTests : IDisposable
{
	private const int Count = 300;

	private readonly TestFolder _t = new();

	public void Dispose() => _t.Dispose();

	private void WriteMany(string folder)
	{
		_t.MakeDirectory("b");
		for (int i = 0; i < Count; i++)
		{
			_t.Write($"{folder}/d{i % 7}/{i}.txt", "obsah " + i);
		}
	}

	private void AssertMany(string folder)
	{
		Assert.Equal(Count, Directory.GetFiles(_t[folder], "*", SearchOption.AllDirectories).Length);
		for (int i = 0; i < Count; i++)
		{
			string path = $"{folder}/d{i % 7}/{i}.txt";
			Assert.Equal("obsah " + i, _t.Read(path));
			Assert.Equal(TestFolder.Time, File.GetLastWriteTimeUtc(_t[path]));
		}
	}

	private sealed class Last : IProgress<CopyProgress>
	{
		public CopyProgress? Value { get; private set; }

		public void Report(CopyProgress value) => Value = value;
	}

	[Fact]
	public async Task Everything_is_copied_and_counted()
	{
		WriteMany("a/d");
		_t.Write("a/d/velký.bin", new string('x', 3_000_000));
		Last progress = new();
		OperationResult result = await new CopyEngine((_, _, _) => throw new InvalidOperationException())
			.RunAsync(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false, progress);
		Assert.Empty(result.Errors);
		Assert.Equal(Count + 1, result.FilesDone);
		Assert.Equal((progress.Value!.BytesTotal, Count + 1), (progress.Value.BytesDone, progress.Value.FilesDone));
		File.Delete(_t["b/d/velký.bin"]);
		AssertMany("b/d");
	}

	[Fact]
	public async Task Conflicts_are_asked_one_at_a_time_and_apply_to_all()
	{
		WriteMany("a/d");
		WriteMany("b/d");
		_t.Write("b/d/d0/0.txt", "jiný");
		int asked = 0;
		int open = 0;
		OperationResult result = await new CopyEngine(async (_, _, _) =>
		{
			Assert.Equal(1, Interlocked.Increment(ref open));
			await Task.Delay(20);
			Interlocked.Decrement(ref open);
			return new ConflictDecision(ConflictChoice.Overwrite, Interlocked.Increment(ref asked) == 3);
		}).RunAsync(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false);
		Assert.Empty(result.Errors);
		Assert.Equal(3, asked);
		AssertMany("b/d");
	}

	[Fact]
	public async Task Cancelling_a_conflict_stops_everything_without_leftovers()
	{
		WriteMany("a/d");
		_t.Write("b/d/d0/0.txt", "původní");
		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false, ConflictChoice.Cancel));
		Assert.Equal("původní", _t.Read("b/d/d0/0.txt"));
		Assert.DoesNotContain(_t.Tree("b"), p => p.EndsWith(".twtmp", StringComparison.Ordinal));
	}

	[Fact]
	public async Task Archive_is_extracted_and_can_be_deleted_right_after()
	{
		WriteMany("a/d");
		ZipFile.CreateFromDirectory(_t["a/d"], _t["a.zip"]);
		ZipFileSystem zip = new(_t["a.zip"]);
		Location root = new(zip, "/");
		OperationResult result = await Copying.Run(CopyEngine.Items(root, await zip.ListAsync("/"), _t.At("b")), move: false);
		Assert.Empty(result.Errors);
		AssertMany("b");
		File.Delete(_t["a.zip"]);
	}

	[Fact]
	public async Task Move_from_archive_leaves_nothing_behind()
	{
		WriteMany("a/d");
		ZipFile.CreateFromDirectory(_t["a/d"], _t["a.zip"]);
		ZipFileSystem zip = new(_t["a.zip"]);
		OperationResult result = await Copying.Run(CopyEngine.Items(new Location(zip, "/"), await zip.ListAsync("/"), _t.At("b")), move: true);
		Assert.Empty(result.Errors);
		Assert.Equal(Count, result.FilesDone);
		AssertMany("b");
		using ZipArchive left = ZipFile.OpenRead(_t["a.zip"]);
		Assert.Empty(left.Entries);
	}

	[Fact]
	public async Task Names_differing_only_in_case_are_not_lost_silently()
	{
		_t.MakeDirectory("b");
		using (ZipArchive archive = ZipFile.Open(_t["a.zip"], ZipArchiveMode.Create))
		{
			foreach (string name in new[] { "x.txt", "X.txt", "y.txt" })
			{
				using StreamWriter writer = new(archive.CreateEntry(name).Open());
				writer.Write(name);
			}
		}
		ZipFileSystem zip = new(_t["a.zip"]);
		OperationResult result = await Copying.Run(CopyEngine.Items(new Location(zip, "/"), await zip.ListAsync("/"), _t.At("b")), move: false, ConflictChoice.KeepBoth);
		Assert.Empty(result.Errors);
		Assert.Equal(3, _t.Tree("b").Length);
	}

	[Fact]
	public async Task Attributes_and_download_mark_are_kept()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		_t.MakeDirectory("b");
		string source = _t.Write("a/f.txt", "x");
		File.WriteAllText(source + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
		File.SetAttributes(source, FileAttributes.Hidden);
		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "f.txt"), move: false);
		Assert.Empty(result.Errors);
		Assert.Contains("ZoneId=3", File.ReadAllText(_t["b/f.txt"] + ":Zone.Identifier"));
		Assert.True(File.GetAttributes(_t["b/f.txt"]).HasFlag(FileAttributes.Hidden));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Files_from_a_downloaded_archive_are_marked_too(bool replace)
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}
		_t.MakeDirectory("b");
		if (replace)
		{
			_t.Write("b/x.txt", "starý");
		}
		using (ZipArchive archive = ZipFile.Open(_t["a.zip"], ZipArchiveMode.Create))
		{
			ZipArchiveEntry entry = archive.CreateEntry("x.txt");
			entry.LastWriteTime = new DateTimeOffset(TestFolder.Time.ToLocalTime()); // ZIP ukládá místní čas bez pásma.
			using StreamWriter writer = new(entry.Open());
			writer.Write("x");
		}
		File.WriteAllText(_t["a.zip"] + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
		ReadOnlyFileSystem zip = new(new ZipFileSystem(_t["a.zip"]));
		OperationResult result = await Copying.Run(CopyEngine.Items(new Location(zip, "/"), await zip.ListAsync("/"), _t.At("b")), move: false, ConflictChoice.Overwrite);
		Assert.Empty(result.Errors);
		Assert.Equal("x", _t.Read("b/x.txt"));
		Assert.Contains("ZoneId=3", File.ReadAllText(_t["b/x.txt"] + ":Zone.Identifier"));
		Assert.Equal(TestFolder.Time, File.GetLastWriteTimeUtc(_t["b/x.txt"]));
	}

	[Fact]
	public async Task Long_paths_are_copied()
	{
		_t.MakeDirectory("b");
		string deep = "a/d/" + string.Join('/', Enumerable.Repeat(new string('x', 60), 5)) + "/f.txt";
		_t.Write(deep, "hluboko");
		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false);
		Assert.Empty(result.Errors);
		Assert.Equal("hluboko", _t.Read("b" + deep[1..]));
	}
}
