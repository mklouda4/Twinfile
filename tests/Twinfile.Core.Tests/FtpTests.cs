using Twinfile.Core.FileSystems;
using Twinfile.Core.Operations;
using Twinfile.Core.Storage;

namespace Twinfile.Core.Tests;

public class FtpTests
{
    private static ConnectionProfile Profile(FakeFtp server, ConnectionKind kind = ConnectionKind.Ftp, string? fingerprint = null) =>
        new() { Name = "Sklad", Kind = kind, Address = "127.0.0.1", Port = server.Port, User = "test", HostFingerprint = fingerprint };

    private static async Task<FtpFileSystem> ConnectAsync(FakeFtp server) =>
        (FtpFileSystem)(await Connections.OpenAsync(Profile(server, server.Fingerprint == null ? ConnectionKind.Ftp : ConnectionKind.Ftps, server.Fingerprint), "test", default)).FileSystem;

    private static Stream Content(string text) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));

    private static async Task<string> ReadAsync(IFileSystem fs, string path)
    {
        await using Stream stream = await fs.OpenReadAsync(path);
        return await new StreamReader(stream).ReadToEndAsync();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Works_with_files_and_folders(bool machineListing, bool tls)
    {
        using FakeFtp server = new(tls) { MachineListing = machineListing };
        server.Add("/data/žluťoučký kůň [1].txt", "ahoj");
        server.Add("/data/.skryty", "x");
        await using FtpFileSystem fs = await ConnectAsync(server);
        Assert.Equal(machineListing, fs.PreservesTimestamps);

        IReadOnlyList<FileEntry> list = await fs.ListAsync("/data");
        Assert.Equal([".skryty", "žluťoučký kůň [1].txt"], list.Select(e => e.Name).Order(StringComparer.Ordinal));
        FileEntry file = list.Single(e => !e.IsHidden);
        Assert.Equal(("/data/žluťoučký kůň [1].txt", false, 4L), (file.Path, file.IsDirectory, file.Size));
        Assert.Equal(new DateTime(2024, 5, 6), file.ModifiedUtc.Date);
        Assert.Equal("ahoj", await ReadAsync(fs, file.Path));
        Assert.True(Assert.Single(await fs.ListAsync("/")).IsDirectory);
        Assert.True((await fs.FindAsync("/data"))!.IsDirectory);
        Assert.Null(await fs.FindAsync("/data/neni"));
        Assert.Null(await fs.FindAsync("/neni/neni"));
        await Assert.ThrowsAsync<IOException>(() => fs.ListAsync("/neni"));

        await fs.CreateDirectoryAsync("/data/nová");
        await Assert.ThrowsAsync<IOException>(() => fs.CreateDirectoryAsync("/data/nová"));
        DateTime time = new(2023, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await fs.WriteAsync("/data/nová/b.txt", Content("první"), time);
        await fs.WriteAsync("/data/nová/b.txt", Content("druhý"), time);
        Assert.Equal("druhý", server.Text("/data/nová/b.txt"));
        if (machineListing)
        {
            Assert.Equal(time, server.Files["/data/nová/b.txt"].Time);
            Assert.Equal(time, (await fs.FindAsync("/data/nová/b.txt"))!.ModifiedUtc);
        }
        await fs.OverwriteAsync("/data/nová/b.txt", Content("třetí"));
        Assert.Equal("třetí", server.Text("/data/nová/b.txt"));

        await Assert.ThrowsAsync<IOException>(async () => await fs.RenameAsync((await fs.FindAsync("/data/nová/b.txt"))!, file.Path));
        await fs.RenameAsync((await fs.FindAsync("/data/nová"))!, "/jiná");
        Assert.Equal("třetí", server.Text("/jiná/b.txt"));
        await fs.DeleteAsync((await fs.FindAsync("/jiná"))!);
        Assert.Equal(2, server.Files.Count);
        Assert.Equal(["/", "/data"], server.Folders.Keys.Order());
        Assert.Equal(!tls, !server.Commands.Contains("PROT P"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_a_link_keeps_its_target(bool machineListing)
    {
        using FakeFtp server = new() { MachineListing = machineListing };
        server.Add("/cil/dulezite.txt", "x");
        server.Folders["/data"] = true;
        server.Links["/data/odkaz"] = "/cil";
        await using FtpFileSystem fs = await ConnectAsync(server);
        Assert.True(Assert.Single(await fs.ListAsync("/data")).IsDirectory);

        await fs.DeleteAsync((await fs.FindAsync("/data"))!);

        Assert.Empty(server.Links);
        Assert.False(server.Folders.ContainsKey("/data"));
        Assert.True(server.Files.ContainsKey("/cil/dulezite.txt"));
    }

    /// <summary>Knihovna taková jména jinak odmítá jako pokus o podstrčení příkazu.</summary>
    [Fact]
    public async Task Name_may_look_like_an_encoded_address()
    {
        using FakeFtp server = new();
        await using FtpFileSystem fs = await ConnectAsync(server);

        await fs.WriteAsync("/a%20b 100%25.txt", Content("ahoj"), null);

        Assert.Equal("ahoj", await ReadAsync(fs, "/a%20b 100%25.txt"));
        await Assert.ThrowsAsync<IOException>(() => fs.OpenReadAsync("/a\r\nDELE /a%20b 100%25.txt"));
        Assert.Equal(["/a%20b 100%25.txt"], server.Files.Keys);
    }

    [Fact]
    public async Task Interrupted_transfer_is_an_error()
    {
        using FakeFtp server = new();
        server.Add("/a.txt", "0123456789");
        await using FtpFileSystem fs = await ConnectAsync(server);
        server.BreakTransfers = true;

        await Assert.ThrowsAsync<IOException>(() => ReadAsync(fs, "/a.txt"));
        await Assert.ThrowsAsync<IOException>(() => fs.WriteAsync("/a.txt", Content("nový"), null));

        server.BreakTransfers = false;
        Assert.Equal("0123456789", await ReadAsync(fs, "/a.txt"));
        Assert.Equal(["/a.txt"], server.Files.Keys);
    }

    [Fact]
    public async Task Replaces_a_file_where_rename_refuses_it()
    {
        using FakeFtp server = new() { RenameRefusesExisting = true };
        server.Add("/a.txt", "starý");
        await using FtpFileSystem fs = await ConnectAsync(server);

        await fs.WriteAsync("/a.txt", Content("nový"), null);

        Assert.Equal("nový", server.Text("/a.txt"));
        Assert.Equal(["/a.txt"], server.Files.Keys);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(100)]
    public async Task Copies_within_the_server(int maxConnections)
    {
        using FakeFtp server = new() { MaxConnections = maxConnections };
        for (int i = 0; i < 10; i++)
        {
            server.Add($"/a/{i}.txt", $"obsah {i}");
        }
        server.Folders["/b"] = true;
        await using FtpFileSystem fs = await ConnectAsync(server);
        Location from = new(fs, "/a"), to = new(fs, "/b");

        OperationResult result = await Copying.Run(CopyEngine.Items(from, await fs.ListAsync("/a"), to), move: false);

        Assert.Empty(result.Errors);
        Assert.All(Enumerable.Range(0, 10), i => Assert.Equal($"obsah {i}", server.Text($"/b/{i}.txt")));
    }

    [Fact]
    public async Task Folder_can_be_listed_during_a_download()
    {
        using FakeFtp server = new() { MaxConnections = 2 };
        server.Add("/a.txt", "ahoj");
        await using FtpFileSystem fs = await ConnectAsync(server);
        await using (await fs.OpenReadAsync("/a.txt"))
        {
            Assert.Single(await fs.ListAsync("/"));
            Task<IReadOnlyList<FileEntry>>[] many = [.. Enumerable.Range(0, 8).Select(_ => fs.ListAsync("/"))];
            Assert.All(await Task.WhenAll(many), l => Assert.Single(l));
        }
        // Nedočtené stahování spojení zahodí, další se otevře.
        Assert.Equal("ahoj", await ReadAsync(fs, "/a.txt"));
    }

    [Fact]
    public async Task Certificate_has_to_be_confirmed()
    {
        using FakeFtp server = new(tls: true);
        UnknownHostKeyException unknown = await Assert.ThrowsAsync<UnknownHostKeyException>(() => Connections.OpenAsync(Profile(server, ConnectionKind.Ftps), "test", default));
        Assert.Equal((server.Fingerprint, false), (unknown.Fingerprint, unknown.Changed));
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("PASS") || c.StartsWith("USER"));

        UnknownHostKeyException changed = await Assert.ThrowsAsync<UnknownHostKeyException>(() => Connections.OpenAsync(Profile(server, ConnectionKind.Ftps, "AB"), "test", default));
        Assert.True(changed.Changed);
    }

    [Fact]
    public async Task Data_connection_needs_the_same_certificate()
    {
        using FakeFtp server = new(tls: true);
        server.Add("/a.txt", "tajné");
        await using FtpFileSystem fs = await FtpFileSystem.ConnectAsync(
            new FtpOptions("127.0.0.1", server.Port, "test", "test", true, server.Fingerprint) { ReadTimeout = TimeSpan.FromSeconds(1) }, "Sklad");
        Assert.Single(await fs.ListAsync("/"));
        server.SwapDataCertificate = true;

        Assert.Contains("certifik", (await Assert.ThrowsAsync<IOException>(() => fs.ListAsync("/"))).Message);
        await Assert.ThrowsAsync<IOException>(() => ReadAsync(fs, "/a.txt"));
        await Assert.ThrowsAsync<IOException>(() => fs.WriteAsync("/b.txt", Content("tajné"), null));
        await Assert.ThrowsAsync<IOException>(() => fs.OverwriteAsync("/a.txt", Content("jiné")));
        Assert.DoesNotContain(server.Files, f => f.Key != "/a.txt" && f.Value.Content.Length > 0);

        server.SwapDataCertificate = false;
        Assert.Contains(await fs.ListAsync("/"), e => e.Name == "a.txt");
    }

    [Fact]
    public async Task Encrypted_connection_never_falls_back_to_plain()
    {
        using FakeFtp server = new();
        await Assert.ThrowsAsync<IOException>(() => Connections.OpenAsync(Profile(server, ConnectionKind.Ftps), "test", default));
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("PASS") || c.StartsWith("USER"));
    }

    [Fact]
    public async Task Wrong_password_and_anonymous_login()
    {
        using FakeFtp server = new();
        IOException wrong = await Assert.ThrowsAsync<IOException>(() => Connections.OpenAsync(Profile(server), "spatne", default));
        Assert.Contains("Login incorrect", wrong.Message);

        ConnectionProfile anonymous = Profile(server);
        (anonymous.User, anonymous.Address) = ("", "ftp://127.0.0.1/");
        Assert.True(Connections.IsAnonymous(anonymous));
        await (await Connections.OpenAsync(anonymous, null, default)).FileSystem.DisposeAsync();
    }

    [Theory]
    [InlineData("/a\r\nDELE /b.txt")]
    [InlineData("/slozka\\b.txt")]
    public async Task Dangerous_names_are_refused(string path)
    {
        using FakeFtp server = new();
        server.Add("/b.txt", "x");
        await using FtpFileSystem fs = await ConnectAsync(server);
        await Assert.ThrowsAsync<IOException>(() => fs.CreateDirectoryAsync(path));
        await Assert.ThrowsAsync<IOException>(() => fs.DeleteAsync(new FileEntry("x", path, false, 0, default, false)));
        Assert.Single(server.Files);
    }

    [Fact]
    public async Task Disconnecting_closes_all_connections()
    {
        using FakeFtp server = new();
        server.Add("/a.txt", "x");
        FtpFileSystem fs = await ConnectAsync(server);
        await using Stream open = await fs.OpenReadAsync("/a.txt");
        await fs.ListAsync("/");
        Assert.Equal(2, server.Connections);

        await fs.DisposeAsync();

        for (int i = 0; i < 50 && server.Connections > 0; i++)
        {
            await Task.Delay(50);
        }
        Assert.Equal(0, server.Connections);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fs.ListAsync("/"));
    }
}
