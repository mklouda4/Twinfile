using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

public sealed class CopyTests : IDisposable
{
	private readonly TestFolder _t = new();

	public CopyTests()
	{
		_t.MakeDirectory("a");
		_t.MakeDirectory("b");
	}

	public void Dispose() => _t.Dispose();

	[Fact]
	public async Task Folder_is_copied_whole_with_times()
	{
		_t.Write("a/d/x.txt", "x");
		_t.Write("a/d/sub/y.txt", "yy");
		_t.MakeDirectory("a/d/prazdna");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false);

		Assert.Empty(result.Errors);
		Assert.Equal(2, result.FilesDone);
		Assert.Equal(["d", "d/prazdna", "d/sub", "d/sub/y.txt", "d/x.txt"], _t.Tree("b"));
		Assert.Equal("yy", _t.Read("b/d/sub/y.txt"));
		Assert.Equal(TestFolder.Time, File.GetLastWriteTimeUtc(_t["b/d/x.txt"]));
		Assert.Equal("x", _t.Read("a/d/x.txt"));
	}

	[Fact]
	public async Task Copy_merges_into_existing_folder()
	{
		_t.Write("a/d/new.txt", "new");
		_t.Write("b/d/old.txt", "old");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false);

		Assert.Empty(result.Errors);
		Assert.Equal(["d", "d/new.txt", "d/old.txt"], _t.Tree("b"));
	}

	[Theory]
	[InlineData(ConflictChoice.Overwrite, "source", 1, 0)]
	[InlineData(ConflictChoice.Skip, "target", 0, 1)]
	public async Task Conflict_answer_is_respected(ConflictChoice answer, string expected, int done, int skipped)
	{
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "f.txt"), move: false, answer);

		Assert.Equal((done, skipped), (result.FilesDone, result.Skipped));
		Assert.Equal(expected, _t.Read("b/f.txt"));
		Assert.Equal("source", _t.Read("a/f.txt"));
		Assert.Equal(["f.txt"], _t.Tree("b"));
	}

	[Theory]
	[InlineData(-1, "source")]
	[InlineData(0, "target")]
	[InlineData(1, "target")]
	public async Task Overwrite_older_replaces_only_older_target(int targetHours, string expected)
	{
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target", TestFolder.Time.AddHours(targetHours));

		await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "f.txt"), move: false, ConflictChoice.OverwriteOlder);

		Assert.Equal(expected, _t.Read("b/f.txt"));
	}

	[Fact]
	public async Task Keep_both_finds_first_free_name()
	{
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target");
		_t.Write("b/f (2).txt", "second");

		await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "f.txt"), move: false, ConflictChoice.KeepBoth);

		Assert.Equal("target", _t.Read("b/f.txt"));
		Assert.Equal("second", _t.Read("b/f (2).txt"));
		Assert.Equal("source", _t.Read("b/f (3).txt"));
	}

	[Fact]
	public async Task Copy_into_same_folder_gets_new_name()
	{
		_t.Write("a/f.tar.gz", "file");
		_t.Write("a/v1.0/in.txt", "inside");
		_t.Write("a/.env", "dot");
		_t.Write("b/other.txt", "other");
		IReadOnlyList<CopyItem> plain = await Copying.Items(_t.At("a"), _t.At("a"), "f.tar.gz", "v1.0", ".env");
		List<FileEntry> entries = plain.Select(i => i.Entry).ToList();
		entries.AddRange((await Copying.Items(_t.At("b"), _t.At("a"), "other.txt")).Select(i => i.Entry));
		Assert.True(CopyEngine.AnyInPlace(_t.At("a"), entries, _t.At("a")));
		Assert.False(CopyEngine.AnyInPlace(_t.At("a"), entries.Take(3), _t.At("b")));

		for (int i = 0; i < 2; i++)
		{
			IReadOnlyList<CopyItem> items = await CopyEngine.DuplicatesAsync(_t.At("a"), i == 0 ? entries : entries.Take(3), _t.At("a"));
			Assert.Empty((await Copying.Run(items, move: false)).Errors);
		}

		Assert.Equal(new[] { ".env", ".env - kopie", ".env - kopie (2)", "f.tar - kopie (2).gz", "f.tar - kopie.gz", "f.tar.gz", "other.txt",
			"v1.0", "v1.0 - kopie", "v1.0 - kopie (2)", "v1.0 - kopie (2)/in.txt", "v1.0 - kopie/in.txt", "v1.0/in.txt" }.Order(StringComparer.Ordinal), _t.Tree("a").Order(StringComparer.Ordinal));
		Assert.Equal("inside", _t.Read("a/v1.0 - kopie (2)/in.txt"));
	}

	[Theory]
	[InlineData(true, 1)]
	[InlineData(false, 2)]
	public async Task Apply_to_all_asks_once(bool applyToAll, int questions)
	{
		foreach (string name in new[] { "1.txt", "2.txt" })
		{
			_t.Write("a/" + name, "source");
			_t.Write("b/" + name, "target");
		}
		int asked = 0;
		CopyEngine engine = new((_, _, _) =>
		{
			asked++;
			return Task.FromResult(new ConflictDecision(ConflictChoice.Overwrite, applyToAll));
		});

		await engine.RunAsync(await Copying.Items(_t.At("a"), _t.At("b"), "1.txt", "2.txt"), move: false);

		Assert.Equal(questions, asked);
		Assert.Equal("source", _t.Read("b/2.txt"));
	}

	[Fact]
	public async Task Cancel_in_conflict_stops_everything()
	{
		_t.Write("a/1.txt", "source");
		_t.Write("a/2.txt", "source");
		_t.Write("b/1.txt", "target");

		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
			await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "1.txt", "2.txt"), move: false, ConflictChoice.Cancel));

		// Druhý soubor se mohl zkopírovat souběžně, než přišla odpověď. Konfliktní cíl i zdroj musí zůstat.
		Assert.Equal("target", _t.Read("b/1.txt"));
		Assert.Equal(["1.txt", "2.txt"], _t.Tree("a"));
		Assert.Empty(_t.Tree("b").Except(["1.txt", "2.txt"]));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task File_onto_itself_is_refused(bool move)
	{
		_t.Write("a/f.txt", "source");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("a"), "f.txt"), move);

		Assert.Single(result.Errors);
		Assert.Equal("source", _t.Read("a/f.txt"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Folder_into_itself_is_refused(bool move)
	{
		_t.Write("a/d/f.txt", "source");
		_t.MakeDirectory("a/d/sub");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("a/d/sub"), "d"), move);

		Assert.Single(result.Errors);
		Assert.Equal(["d", "d/f.txt", "d/sub"], _t.Tree("a"));
	}

	[Fact]
	public async Task File_and_folder_of_same_name_do_not_replace_each_other()
	{
		_t.Write("a/x", "file");
		_t.Write("b/x/keep.txt", "keep");
		_t.Write("a/y/new.txt", "new");
		_t.Write("b/y", "file");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "x", "y"), move: true);

		Assert.NotEmpty(result.Errors);
		Assert.Equal(["x", "x/keep.txt", "y"], _t.Tree("b"));
		Assert.Equal(["x", "y", "y/new.txt"], _t.Tree("a"));
	}

	[Fact]
	public async Task Failed_read_keeps_original_target_and_no_temporary_file()
	{
		RemoteFileSystem remote = new() { OnRead = (_, s) => new InterruptedStream(s, () => throw new IOException("spojení spadlo")) };
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", remote), _t.At("b"), "f.txt"), move: true, ConflictChoice.Overwrite);

		Assert.Equal("spojení spadlo", Assert.Single(result.Errors).Message);
		Assert.Equal("target", _t.Read("b/f.txt"));
		Assert.Equal(["f.txt"], _t.Tree("b"));
		Assert.Equal("source", _t.Read("a/f.txt"));
	}

	[Fact]
	public async Task One_failed_file_does_not_stop_others()
	{
		RemoteFileSystem remote = new()
		{
			OnRead = (path, s) => path.EndsWith("1.txt") ? new InterruptedStream(s, () => throw new IOException("chyba")) : s
		};
		_t.Write("a/1.txt", "source");
		_t.Write("a/2.txt", "source");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", remote), _t.At("b"), "1.txt", "2.txt"), move: false);

		Assert.Equal(_t["a/1.txt"], Assert.Single(result.Errors).Path);
		Assert.Equal(["2.txt"], _t.Tree("b"));
	}

	[Fact]
	public async Task Cancel_during_copy_leaves_no_partial_file()
	{
		using CancellationTokenSource stop = new();
		RemoteFileSystem remote = new() { OnRead = (_, s) => new InterruptedStream(s, stop.Cancel) };
		_t.Write("a/f.txt", "source");
		IReadOnlyList<CopyItem> items = await Copying.Items(_t.At("a", remote), _t.At("b"), "f.txt");

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Copying.Run(items, move: true, ct: stop.Token));

		Assert.Empty(_t.Tree("b"));
		Assert.Equal("source", _t.Read("a/f.txt"));
	}

	[Fact]
	public async Task Link_to_folder_is_reported_and_not_followed()
	{
		_t.Write("c/outside.txt", "outside");
		_t.Write("a/d/f.txt", "source");
		_t.Link("a/d/link", "c");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "d"), move: false);

		Assert.Equal(_t["a/d/link"], Assert.Single(result.Errors).Path);
		Assert.Equal(["d", "d/f.txt"], _t.Tree("b"));
	}

	[Theory]
	[InlineData("")]
	[InlineData(".")]
	[InlineData("..")]
	[InlineData("x/y")]
	public void Dangerous_names_are_refused(string name)
	{
		Assert.Throws<IOException>(() => CopyEngine.CheckName(LocalFileSystem.Instance, name));
		Assert.Throws<IOException>(() => CopyEngine.CheckName(new RemoteFileSystem(), name));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Confirmed_overwrite_replaces_a_read_only_file(bool fromRemote)
	{
		_t.Write("a/f.txt", "new");
		_t.Write("b/f.txt", "old");
		File.SetAttributes(_t["b/f.txt"], FileAttributes.ReadOnly);

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", fromRemote ? new RemoteFileSystem() : null), _t.At("b"), "f.txt"), move: false, ConflictChoice.Overwrite);

		Assert.Empty(result.Errors);
		Assert.Equal("new", _t.Read("b/f.txt"));
		Assert.Equal(["f.txt"], _t.Tree("b"));
	}

	[Theory]
	[InlineData(".gitignore", ".gitignore (2)")]
	[InlineData("a.tar.gz", "a.tar (2).gz")]
	[InlineData("README", "README (2)")]
	public async Task Kept_file_gets_a_sensible_name(string name, string expected)
	{
		_t.Write("a/" + name, "new");
		_t.Write("b/" + name, "old");

		await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), name), move: false, ConflictChoice.KeepBoth);

		Assert.Equal("old", _t.Read("b/" + name));
		Assert.Equal("new", _t.Read("b/" + expected));
	}
}
