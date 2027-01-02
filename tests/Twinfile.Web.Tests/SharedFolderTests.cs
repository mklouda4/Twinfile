using System.Text;
using Microsoft.Extensions.Configuration;
using Twinfile.Core.Compare;
using Twinfile.Core.FileSystems;
using Twinfile.Core.Tests;
using Twinfile.Web.Files;

namespace Twinfile.Web.Tests;

public sealed class SharedFolderTests : IDisposable
{
    private readonly TestFolder _t = new();
    private readonly SharedFolder _folder;

    public SharedFolderTests()
    {
        _t.Write("povolená/a.txt", "a");
        _t.Write("povolená/pod/b.txt", "b");
        _t.Write("tajná/heslo.txt", "tajné");
        _t.Write("povolená2/c.txt", "c");
        _t.Link("povolená/ven", "tajná");
        _t.Link("povolená/dovnitř", "povolená/pod");
        _folder = new SharedFolder("data", _t["povolená"]);
    }

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Lists_and_reads_with_relative_paths()
    {
        Assert.Contains("pod/b.txt", (await _folder.ListAsync("pod")).Select(e => e.Path));
        Assert.Equal("b", await ReadAsync("pod/b.txt"));
        Assert.Equal("b", await ReadAsync("dovnitř/b.txt"));
        Assert.Equal("data", (await _folder.FindAsync(""))!.Name);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../tajná/heslo.txt")]
    [InlineData("../povolená2/c.txt")]
    [InlineData("pod/../../tajná/heslo.txt")]
    [InlineData("pod/../a.txt")]
    [InlineData("./a.txt")]
    [InlineData("/a.txt")]
    [InlineData("pod//b.txt")]
    [InlineData("a.txt\0")]
    [InlineData("ven")]
    [InlineData("ven/heslo.txt")]
    [InlineData("chybí.txt")]
    public async Task Rejects_everything_else(string path)
    {
        await Assert.ThrowsAsync<NotAvailableException>(() => _folder.OpenReadAsync(path));
        await Assert.ThrowsAsync<NotAvailableException>(() => _folder.ListAsync(path));
        await Assert.ThrowsAsync<NotAvailableException>(() => _folder.FindAsync(path));
    }

    [Theory]
    [InlineData(@"..\tajná\heslo.txt")]
    [InlineData(@"pod\b.txt")]
    [InlineData("a.txt:proud")]
    [InlineData("a.txt.")]
    [InlineData("a.txt ")]
    [InlineData("C:")]
    [InlineData("C:/Windows/win.ini")]
    public async Task Rejects_names_with_special_meaning_on_Windows(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<NotAvailableException>(() => _folder.OpenReadAsync(path));
        }
    }

    [Fact]
    public async Task Absolute_path_is_rejected()
    {
        await Assert.ThrowsAsync<NotAvailableException>(() => _folder.OpenReadAsync(_t["tajná/heslo.txt"]));
        await Assert.ThrowsAsync<NotAvailableException>(() => _folder.OpenReadAsync(_t["povolená/a.txt"].Replace('\\', '/')));
    }

    [Fact]
    public async Task Cannot_write()
    {
        FileEntry entry = (await _folder.FindAsync("a.txt"))!;
        await Assert.ThrowsAsync<NotSupportedException>(async () => await _folder.WriteAsync("x", Stream.Null, null));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await _folder.OverwriteAsync("a.txt", Stream.Null));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await _folder.DeleteAsync(entry));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await _folder.RenameAsync(entry, "x"));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await _folder.CreateDirectoryAsync("x"));
        Assert.Equal("a", _t.Read("povolená/a.txt"));
    }

    [Fact]
    public async Task Compare_does_not_follow_links_out()
    {
        IReadOnlyList<CompareItem> result = await FolderComparer.CompareAsync(new Location(_folder, ""), new Location(_folder, "pod"), new CompareOptions { ByContent = true });

        Assert.DoesNotContain(result, i => i.RelativePath.Contains("heslo"));
        Assert.Contains(result, i => i.RelativePath == "a.txt" && i.State == CompareState.LeftOnly);
    }

    [Fact]
    public async Task Preview_pages_cover_the_whole_text()
    {
        string text = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"řádek {i} žluťoučký\n")) + new string('ž', 200_000);
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(text));
        StringBuilder read = new();
        long from = 0;
        while (from < stream.Length)
        {
            Preview page = await Preview.ReadAsync(stream, from, default);
            Assert.Equal("UTF-8", page.Encoding);
            Assert.True(page.Next > from);
            read.Append(page.Text);
            from = page.Next;
        }
        Assert.Equal(text, read.ToString());
    }

    [Fact]
    public async Task Preview_recognizes_encoding_and_binary()
    {
        Assert.Equal("žluť", (await Preview.ReadAsync(new MemoryStream([0x9E, 0x6C, 0x75, 0x9D]), 0, default)).Text);
        Assert.Equal("ž", (await Preview.ReadAsync(new MemoryStream([0xFF, 0xFE, 0x7E, 0x01]), 0, default)).Text);
        Assert.True((await Preview.ReadAsync(new MemoryStream([1, 0, 2]), 0, default)).IsBinary);
        Assert.Equal("", (await Preview.ReadAsync(new MemoryStream(), 5, default)).Text);
    }

    [Fact]
    public void Root_shares_visible_subfolders_but_not_links()
    {
        _t.Write("kořen/b/x.txt", "x");
        _t.Write("kořen/a/x.txt", "x");
        _t.Write("kořen/.skrytá/x.txt", "x");
        _t.Write("kořen/soubor.txt", "x");
        _t.Link("kořen/ven", "tajná");

        Assert.Equal(["a", "b"], Shared(("FoldersRoot", _t["kořen"])).All.Select(f => f.Name));
        Assert.Equal(["data"], Shared(("FoldersRoot", _t["kořen"]), ("Folders:0:Name", "data"), ("Folders:0:Path", _t["povolená"])).All.Select(f => f.Name));
        Assert.Throws<InvalidOperationException>(() => Shared(("FoldersRoot", _t["povolená/pod"])));
        Assert.Throws<InvalidOperationException>(() => Shared(("FoldersRoot", _t["chybí"])));
    }

    private static SharedFolders Shared(params (string Key, string Value)[] settings) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build());

    private async Task<string> ReadAsync(string path)
    {
        using StreamReader reader = new(await _folder.OpenReadAsync(path));
        return await reader.ReadToEndAsync();
    }
}
