using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

/// <summary>Přesun. Hlavní pravidlo: zdroj smí zmizet, jen když je v cíli celý.</summary>
public sealed class MoveTests : IDisposable
{
	private readonly TestFolder _t = new();

	public MoveTests()
	{
		_t.MakeDirectory("a");
		_t.MakeDirectory("b");
	}

	public void Dispose() => _t.Dispose();

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Folder_moves_whole(bool fromRemote)
	{
		_t.Write("a/d/x.txt", "x");
		_t.Write("a/d/sub/y.txt", "yy");
		_t.MakeDirectory("a/d/prazdna");
		Location from = _t.At("a", fromRemote ? new RemoteFileSystem() : null);

		OperationResult result = await Copying.Run(await Copying.Items(from, _t.At("b"), "d"), move: true);

		Assert.Empty(result.Errors);
		Assert.Empty(_t.Tree("a"));
		Assert.Equal(["d", "d/prazdna", "d/sub", "d/sub/y.txt", "d/x.txt"], _t.Tree("b"));
		Assert.Equal("yy", _t.Read("b/d/sub/y.txt"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Skipped_file_stays_in_source_with_its_folder(bool fromRemote)
	{
		_t.Write("a/d/same.txt", "source");
		_t.Write("a/d/new.txt", "new");
		_t.Write("a/d/sub/z.txt", "z");
		_t.Write("b/d/same.txt", "target");
		Location from = _t.At("a", fromRemote ? new RemoteFileSystem() : null);

		OperationResult result = await Copying.Run(await Copying.Items(from, _t.At("b"), "d"), move: true, ConflictChoice.Skip);

		Assert.Equal(1, result.Skipped);
		Assert.Equal(["d", "d/same.txt"], _t.Tree("a"));
		Assert.Equal("source", _t.Read("a/d/same.txt"));
		Assert.Equal("target", _t.Read("b/d/same.txt"));
		Assert.Equal(["d", "d/new.txt", "d/same.txt", "d/sub", "d/sub/z.txt"], _t.Tree("b"));
	}

	[Fact]
	public async Task Overwriting_move_replaces_target_and_removes_source()
	{
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target");

		await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b"), "f.txt"), move: true, ConflictChoice.Overwrite);

		Assert.Equal("source", _t.Read("b/f.txt"));
		Assert.Empty(_t.Tree("a"));
	}

	[Fact]
	public async Task Failed_file_stays_in_source_with_its_folder()
	{
		RemoteFileSystem remote = new()
		{
			OnRead = (path, s) => path.EndsWith("bad.txt") ? new InterruptedStream(s, () => throw new IOException("chyba")) : s
		};
		_t.Write("a/d/bad.txt", "source");
		_t.Write("a/d/good.txt", "good");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", remote), _t.At("b"), "d"), move: true);

		Assert.Single(result.Errors);
		Assert.Equal(["d", "d/bad.txt"], _t.Tree("a"));
		Assert.Equal(["d", "d/good.txt"], _t.Tree("b"));
	}

	[Fact]
	public async Task Folder_that_cannot_be_created_keeps_its_source()
	{
		RemoteFileSystem target = new("target")
		{
			OnCreateDirectory = path =>
			{
				if (path.EndsWith("sub"))
				{
					throw new IOException("plný disk");
				}
			}
		};
		_t.Write("a/d/sub/y.txt", "yy");
		_t.Write("a/d/x.txt", "x");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b", target), "d"), move: true);

		Assert.NotEmpty(result.Errors);
		Assert.Equal(["d", "d/sub", "d/sub/y.txt"], _t.Tree("a"));
		Assert.Equal(["d", "d/x.txt"], _t.Tree("b"));
	}

	[Fact]
	public async Task Link_in_remote_folder_is_kept_when_folder_moves()
	{
		_t.Write("c/outside.txt", "outside");
		_t.Write("a/d/f.txt", "source");
		_t.Link("a/d/link", "c");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", new RemoteFileSystem()), _t.At("b"), "d"), move: true);

		Assert.Single(result.Errors);
		Assert.True(Directory.Exists(_t["a/d/link"]));
		Assert.Equal("outside", _t.Read("c/outside.txt"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task File_added_during_move_is_not_lost(bool fromRemote)
	{
		RemoteFileSystem target = new("target") { OnWritten = _ => _t.Write("a/d/late.txt", "late") };
		_t.Write("a/d/f.txt", "source");
		Location from = _t.At("a", fromRemote ? new RemoteFileSystem() : null);

		OperationResult result = await Copying.Run(await Copying.Items(from, _t.At("b", target), "d"), move: true);

		Assert.True(File.Exists(_t["a/d/late.txt"]), "Soubor přidaný během přesunu zmizel, i když se nezkopíroval.");
		Assert.Equal(_t["a/d"], Assert.Single(result.Errors).Path);
		Assert.Equal("source", _t.Read("b/d/f.txt"));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task Transfer_onto_itself_through_link_is_refused(bool remote, bool move)
	{
		_t.Write("a/f.txt", "source");
		_t.MakeDirectory("a/prazdna");
		_t.Write("a/d/g.txt", "g");
		_t.Link("odkaz", "a");
		_t.Link("odkaz2", "odkaz");
		IFileSystem fs = remote ? new RemoteFileSystem() : LocalFileSystem.Instance;

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", fs), _t.At("odkaz2", fs), "f.txt", "prazdna", "d"), move, ConflictChoice.Overwrite);

		Assert.Equal(0, result.FilesDone);
		Assert.Contains(result.Errors, e => e.Path == _t["a/f.txt"]);
		Assert.Equal(["d", "d/g.txt", "f.txt", "prazdna"], _t.Tree("a"));
		Assert.Equal("source", _t.Read("a/f.txt"));
	}

	[Fact]
	public async Task Overwrite_through_link_to_other_folder_works()
	{
		_t.Write("a/f.txt", "source");
		_t.Write("b/f.txt", "target");
		_t.Link("odkaz", "b");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("odkaz"), "f.txt"), move: true, ConflictChoice.Overwrite);

		Assert.Empty(result.Errors);
		Assert.Empty(_t.Tree("a"));
		Assert.Equal("source", _t.Read("b/f.txt"));
	}

	[Theory]
	[InlineData(ConflictChoice.Overwrite)]
	[InlineData(ConflictChoice.KeepBoth)]
	public async Task Move_to_the_same_place_over_two_connections_keeps_the_file(ConflictChoice answer)
	{
		_t.Write("a/f.txt", "source");
		_t.Write("a/d/g.txt", "inside");

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a", new RemoteFileSystem()), _t.At("a", new RemoteFileSystem()), "f.txt", "d"), move: true, answer);

		Assert.Equal(2, result.Errors.Count);
		Assert.Equal(["d", "d/g.txt", "f.txt"], _t.Tree("a"));
		Assert.Equal("source", _t.Read("a/f.txt"));
	}

	[Fact]
	public async Task Read_only_folder_is_moved_away_between_storages()
	{
		_t.Write("a/d/f.txt", "f");
		File.SetAttributes(_t["a/d/f.txt"], FileAttributes.ReadOnly);
		new DirectoryInfo(_t["a/d"]).Attributes |= FileAttributes.ReadOnly;

		OperationResult result = await Copying.Run(await Copying.Items(_t.At("a"), _t.At("b", new RemoteFileSystem()), "d"), move: true);

		Assert.Empty(result.Errors);
		Assert.Empty(_t.Tree("a"));
		Assert.Equal("f", _t.Read("b/d/f.txt"));
	}
}
