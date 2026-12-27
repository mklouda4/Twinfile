using Twinfile.Core.FileSystems;
using Twinfile.Web.Tests;

namespace Twinfile.Core.Tests;

/// <summary>Velká složka na S3 přijde po stránkách a žádná se nesmí ztratit.</summary>
public sealed class S3Tests
{
    private static readonly string[] Names = ["a.txt", "b.txt", "c.txt", "d.txt", "e.txt"];

    [Fact]
    public async Task Lists_every_page()
    {
        using FakeS3 server = Filled();
        await using S3FileSystem s3 = Open(server);
        IReadOnlyList<FileEntry> entries = await s3.ListAsync("/sklad/slozka");
        Assert.Equal([.. Names, "vnitrni"], entries.Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Moves_and_deletes_the_whole_folder()
    {
        using FakeS3 server = Filled();
        await using S3FileSystem s3 = Open(server);
        await s3.RenameAsync((await s3.FindAsync("/sklad/slozka"))!, "/sklad/jinam");
        Assert.Equal(["sklad/jinam/a.txt", "sklad/jinam/b.txt", "sklad/jinam/c.txt", "sklad/jinam/d.txt", "sklad/jinam/e.txt", "sklad/jinam/vnitrni/x.txt", "sklad/zustane.txt"], server.Files.Keys.Order(StringComparer.Ordinal));

        await s3.DeleteAsync((await s3.FindAsync("/sklad/jinam"))!);
        Assert.Equal(["sklad/zustane.txt"], server.Files.Keys);
    }

    [Fact]
    public async Task Incomplete_listing_deletes_nothing()
    {
        using FakeS3 server = Filled(forgetsToken: true);
        await using S3FileSystem s3 = Open(server);
        FileEntry folder = (await s3.FindAsync("/sklad/slozka"))!;
        await Assert.ThrowsAsync<IOException>(() => s3.DeleteAsync(folder));
        await Assert.ThrowsAsync<IOException>(() => s3.RenameAsync(folder, "/sklad/jinam"));
        Assert.Equal(7, server.Files.Count);
    }

    private static FakeS3 Filled(bool forgetsToken = false)
    {
        FakeS3 server = new() { ForgetsToken = forgetsToken };
        foreach (string name in Names)
        {
            server.Files["sklad/slozka/" + name] = [1];
        }
        server.Files["sklad/slozka/vnitrni/x.txt"] = [1];
        server.Files["sklad/zustane.txt"] = [1];
        return server;
    }

    private static S3FileSystem Open(FakeS3 server) => new(new S3Options(server.Address, "test", "test"), "Sklad");
}
