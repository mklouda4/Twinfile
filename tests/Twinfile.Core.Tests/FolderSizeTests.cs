using System.IO.Compression;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;

namespace Twinfile.Core.Tests;

public sealed class FolderSizeTests : IDisposable
{
	private readonly TestFolder _t = new();

	public void Dispose() => _t.Dispose();

	[Fact]
	public async Task Counts_everything_inside_but_not_behind_links()
	{
		_t.Write("a/1.txt", "12345");
		_t.Write("a/b/c/2.txt", "123");
		_t.Write("jinde/3.txt", "1234567890");
		_t.Link("a/odkaz", "jinde");

		Assert.Equal(new FolderTotal(8, 2, 0), await FolderSize.MeasureAsync(LocalFileSystem.Instance, [await _t.Entry("a")]));
		Assert.Equal(new FolderTotal(13, 3, 0), await FolderSize.MeasureAsync(LocalFileSystem.Instance, [await _t.Entry("a"), await _t.Entry("a/1.txt")]));
	}

	[Fact]
	public async Task Unreadable_folder_is_reported()
	{
		FileEntry gone = new("neni", _t["neni"], true, 0, default);
		Assert.Equal(new FolderTotal(0, 0, 1), await FolderSize.MeasureAsync(LocalFileSystem.Instance, [gone]));
	}

	[Fact]
	public async Task Works_inside_an_archive()
	{
		_t.Write("a/b/1.txt", "12345");
		ZipFile.CreateFromDirectory(_t["a"], _t["a.zip"]);
		ZipFileSystem zip = new(_t["a.zip"]);
		Assert.Equal(new FolderTotal(5, 1, 0), await FolderSize.MeasureAsync(zip, await zip.ListAsync("/")));
	}
}
