using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

/// <summary>
/// Trvalé mazání a synchronizace. Koš Windows se tu netestuje, aby testy neplnily koš uživatele;
/// synchronizace proto běží nad <see cref="RemoteFileSystem"/>, který maže přímo.
/// </summary>
public sealed class DeleteTests : IDisposable
{
	private readonly TestFolder _t = new();

	private readonly RemoteFileSystem _left = new("left");

	private readonly RemoteFileSystem _right = new("right");

	public DeleteTests()
	{
		_t.MakeDirectory("a");
		_t.MakeDirectory("b");
	}

	public void Dispose() => _t.Dispose();

	[Fact]
	public async Task Delete_removes_only_given_items()
	{
		_t.Write("a/d/sub/y.txt", "yy");
		_t.Write("a/f.txt", "f");
		_t.Write("a/keep.txt", "keep");

		await LocalFileSystem.Instance.DeleteAsync(await _t.Entry("a/d"));
		await LocalFileSystem.Instance.DeleteAsync(await _t.Entry("a/f.txt"));

		Assert.Equal(["keep.txt"], _t.Tree("a"));
	}

	[Theory]
	[InlineData("a/d")]
	[InlineData("a/d/sub/link")]
	public async Task Delete_does_not_follow_links(string deleted)
	{
		_t.Write("c/outside.txt", "outside");
		_t.Write("a/d/sub/f.txt", "f");
		_t.Link("a/d/sub/link", "c");

		await LocalFileSystem.Instance.DeleteAsync(await _t.Entry(deleted));

		Assert.False(Directory.Exists(_t[deleted]));
		Assert.Equal("outside", _t.Read("c/outside.txt"));
	}

	private async Task<OperationResult> Sync(Func<CompareItem, SyncAction> choose)
	{
		Location left = _t.At("a", _left);
		Location right = _t.At("b", _right);
		IReadOnlyList<CompareItem> items = await FolderComparer.CompareAsync(left, right, new CompareOptions());
		return await SyncRunner.RunAsync(left, right, items.Select(i => (i, choose(i))));
	}

	[Fact]
	public async Task Suggested_sync_copies_both_ways_and_deletes_nothing()
	{
		_t.Write("a/left/l.txt", "l");
		_t.Write("b/r.txt", "r");
		_t.Write("a/d/newer.txt", "newer", TestFolder.Time.AddHours(1));
		_t.Write("b/d/newer.txt", "older");
		_t.Write("a/same.txt", "same");
		_t.Write("b/same.txt", "same");

		OperationResult result = await Sync(i => i.SuggestedAction);

		Assert.Empty(result.Errors);
		Assert.Equal(3, result.FilesDone);
		string[] expected = ["d", "d/newer.txt", "left", "left/l.txt", "r.txt", "same.txt"];
		Assert.Equal(expected, _t.Tree("a"));
		Assert.Equal(expected, _t.Tree("b"));
		Assert.Equal("newer", _t.Read("b/d/newer.txt"));
	}

	[Theory]
	[InlineData(SyncAction.DeleteLeft)]
	[InlineData(SyncAction.DeleteRight)]
	public async Task Sync_deletes_only_on_chosen_side(SyncAction action)
	{
		foreach (string side in new[] { "a", "b" })
		{
			_t.Write(side + "/d/f.txt", side);
			_t.Write(side + "/keep.txt", side);
		}

		OperationResult result = await Sync(i => i.Name == "f.txt" ? action : SyncAction.None);

		Assert.Empty(result.Errors);
		string[] whole = ["d", "d/f.txt", "keep.txt"];
		string[] deleted = ["d", "keep.txt"];
		Assert.Equal(action == SyncAction.DeleteLeft ? deleted : whole, _t.Tree("a"));
		Assert.Equal(action == SyncAction.DeleteRight ? deleted : whole, _t.Tree("b"));
	}

	[Fact]
	public async Task No_action_changes_nothing()
	{
		_t.Write("a/l.txt", "l");
		_t.Write("b/r.txt", "r");

		await Sync(_ => SyncAction.None);

		Assert.Equal(["l.txt"], _t.Tree("a"));
		Assert.Equal(["r.txt"], _t.Tree("b"));
	}
}
