using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Twinfile.Web.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Twinfile.Core.Localization;
using Twinfile.Core.Tests;
using Twinfile.Web.Explorer;

namespace Twinfile.Web.Tests;

/// <summary>Správce souborů v místním režimu. Všechno, co něco mění, pracuje jen v dočasné složce.</summary>
public sealed class ExplorerTests : IDisposable
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private readonly TestFolder _t = new();
    private readonly WebApplicationFactory<Program> _host;

    public ExplorerTests()
    {
        _t.Write("a/x.txt", "x", TestFolder.Time);
        _t.Write("a/složka/y & z.txt", "yy");
        _t.MakeDirectory("a/prázdná");
        _t.MakeDirectory("b");
        _host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("LocalOnly", "true");
            b.UseSetting("LocalKey", Key);
            // Skutečné nastavení uživatele testy nesmí ani číst.
            b.UseSetting("DataDirectory", _t["data"]);
        });
    }

    public void Dispose()
    {
        _host.Dispose();
        _t.Dispose();
    }

    /// <summary>Na „localhost“ by cookie dostaly i programy na jiných portech, proto s vlastním jménem jiné neplatí.</summary>
    [Theory]
    [InlineData("twinfile-a1b2.localhost", 302)]
    [InlineData("localhost", 401)]
    [InlineData("127.0.0.1", 401)]
    [InlineData("jiny.localhost", 401)]
    public async Task Own_name_is_the_only_one_accepted(string name, int expected)
    {
        using WebApplicationFactory<Program> host = _host.WithWebHostBuilder(b => b.UseSetting("LocalHost", "twinfile-a1b2.localhost"));
        HttpContext open = await Send("/open", "?key=" + Key, "");
        Assert.Equal(expected, open.Response.StatusCode);
        Assert.Equal(expected == 302, open.Response.Headers.SetCookie.Count > 0);
        Assert.DoesNotContain("domain=", open.Response.Headers.SetCookie.ToString());
        Assert.Equal(expected == 302 ? 200 : 401, (await Send("/api/places", "", "Twinfile-5188=" + Session(host))).Response.StatusCode);

        Task<HttpContext> Send(string path, string query, string cookie) => host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Loopback;
            c.Request.Method = "GET";
            c.Request.Scheme = "http";
            c.Request.Host = new HostString(name, 5188);
            c.Request.Path = path;
            c.Request.QueryString = new QueryString(query);
            c.Request.Headers.Cookie = cookie;
        });
    }

    [Theory]
    [InlineData("localhost", "127.0.0.1", Key, 200)]
    [InlineData("127.0.0.1", "127.0.0.1", Key, 200)]
    [InlineData("[::1]", "::1", Key, 200)]
    [InlineData("localhost", "127.0.0.1", null, 401)]
    [InlineData("localhost", "127.0.0.1", "0123456789abcdef0123456789abcdeX", 401)]
    [InlineData("utok.example", "127.0.0.1", Key, 401)]
    [InlineData("localhost.utok.example", "127.0.0.1", Key, 401)]
    [InlineData("localhost", "192.0.2.1", Key, 401)]
    public async Task Only_this_computer_with_the_key(string name, string from, string? key, int expected)
    {
        foreach (string path in new[] { "/api/places", "/explorer" })
        {
            Assert.Equal(expected, (await Send(path, "", key == null ? "" : "Twinfile-5188=" + (key == Key ? Session(_host) : key))).Response.StatusCode);
        }
        HttpContext open = await Send("/open", "?key=" + key, "");
        Assert.Equal(expected == 200 ? 302 : 401, open.Response.StatusCode);
        Assert.Equal(expected == 200, open.Response.Headers.SetCookie.ToString().Contains("samesite=strict; httponly"));

        Task<HttpContext> Send(string path, string query, string cookie) => _host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(from);
            c.Request.Method = "GET";
            c.Request.Scheme = "http";
            c.Request.Host = new HostString(name, 5188);
            c.Request.Path = path;
            c.Request.QueryString = new QueryString(query);
            c.Request.Headers.Cookie = cookie;
        });
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("folder")]
    [InlineData("download")]
    [InlineData("jobs/1/close")]
    [InlineData("upload?path=x&name=y&mode=Overwrite")]
    [InlineData("upload/folders")]
    [InlineData("compare")]
    [InlineData("compare/1/run")]
    [InlineData("language")]
    [InlineData("jobs/1/answer")]
    public async Task Another_page_cannot_change_anything(string action)
    {
        HttpResponseMessage response = await Client(header: false).PostAsJsonAsync("/api/" + action,
            new { path = _t["a"], name = "z", paths = new[] { _t["a/x.txt"] }, target = _t["b"], permanent = false, choice = "Skip", all = false });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(["prázdná/", "složka/", "složka/y & z.txt", "x.txt"], Sorted("a"));
        Assert.Empty(Sorted("b"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData(@"..\a")]
    [InlineData(@"\\?\C:\")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("//?/C:/")]
    [InlineData(@"\\server")]
    [InlineData(@"C:\neni-tu-zadna-takova-slozka")]
    public async Task Bad_paths_are_explained(string path)
    {
        HttpResponseMessage response = await Client().GetAsync("/api/list?path=" + Uri.EscapeDataString(path));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEqual("", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    /// <summary>Jen vyhodnocení cesty, žádný požadavek na změnu.</summary>
    [Fact]
    public async Task Whole_drive_or_archive_cannot_be_selected()
    {
        Places places = _host.Services.GetRequiredService<Places>();
        ZipFile.CreateFromDirectory(_t["a"], _t["b/a.zip"]);
        await Assert.ThrowsAsync<ExplorerException>(() => places.FindAsync([Path.GetPathRoot(_t.Root)!], default));
        await Assert.ThrowsAsync<ExplorerException>(() => places.FindAsync([_t["b/a.zip"] + "|/"], default));
        await Assert.ThrowsAsync<ExplorerException>(() => places.FindAsync([], default));
        await Assert.ThrowsAsync<ExplorerException>(() => places.FindAsync([_t["a/x.txt"], _t["b/a.zip"]], default));
        Assert.Equal("x.txt", (await places.FindAsync([_t["a/x.txt"]], default)).Entries.Single().Name);
    }

    [Fact]
    public async Task Lists_folders_and_archives()
    {
        JsonElement list = await List(_t["a"]);
        Assert.Equal(_t.Root, list.GetProperty("parent").GetString());
        Assert.Equal(["prázdná", "složka", "x.txt"], Names(list));

        ZipFile.CreateFromDirectory(_t["a"], _t["b/a.zip"]);
        Assert.True((await List(_t["b"])).GetProperty("items")[0].GetProperty("archive").GetBoolean());
        JsonElement zip = await List(_t["b/a.zip"] + "|/");
        Assert.Contains("x.txt", Names(zip));
        Assert.Equal(_t["b"], zip.GetProperty("parent").GetString());
        JsonElement inner = await List(_t["b/a.zip"] + "|/složka");
        Assert.Equal(["y & z.txt"], Names(inner));
        Assert.Equal(_t["b/a.zip"] + "|/", inner.GetProperty("parent").GetString());
        JsonElement preview = await Client().GetFromJsonAsync<JsonElement>("/api/preview?path=" + Uri.EscapeDataString(_t["b/a.zip"] + "|/x.txt"));
        Assert.Equal("x", preview.GetProperty("preview").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Copies_and_moves()
    {
        await Run("copy", new { paths = new[] { _t["a/x.txt"], _t["a/složka"] }, target = _t["b"], move = false });
        Assert.Equal(["složka/", "složka/y & z.txt", "x.txt"], Sorted("b"));
        Assert.True(File.Exists(_t["a/x.txt"]));

        _t.MakeDirectory("c");
        await Run("copy", new { paths = new[] { _t["b/x.txt"] }, target = _t["c"], move = true });
        Assert.Equal(["x.txt"], Sorted("c"));
        Assert.False(File.Exists(_t["b/x.txt"]));
    }

    [Fact]
    public async Task Measures_a_folder()
    {
        JsonElement size = await Client().GetFromJsonAsync<JsonElement>("/api/size?path=" + Uri.EscapeDataString(_t["a"]));
        Assert.Equal(3, size.GetProperty("bytes").GetInt64());
        Assert.False(size.GetProperty("partial").GetBoolean());
        Assert.True((await List(_t["a"])).GetProperty("measureAll").GetBoolean());
        _t.Write("data/settings.json", "{\"FolderSizes\":false}");
        Assert.False((await List(_t["a"])).GetProperty("measureAll").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync("/api/size?path=" + Uri.EscapeDataString("Server|/x"))).StatusCode);
    }

    [Fact]
    public async Task Copy_into_same_folder_asks_first()
    {
        JsonElement answer = await Post("copy", new { paths = new[] { _t["a/x.txt"] }, target = _t["a"], move = false });
        Assert.True(answer.GetProperty("same").GetBoolean());
        Assert.False(File.Exists(_t["a/x - kopie.txt"]));

        await Run("copy", new { paths = new[] { _t["a/x.txt"] }, target = _t["a"], move = false, duplicate = true });
        Assert.Equal("x", File.ReadAllText(_t["a/x - kopie.txt"]));
    }

    [Theory]
    [InlineData("Overwrite", "x")]
    [InlineData("Skip", "starý")]
    [InlineData("Cancel", "starý")]
    public async Task Asks_before_overwriting(string choice, string expected)
    {
        _t.Write("b/x.txt", "starý");
        int id = await Start("copy", new { paths = new[] { _t["a/x.txt"] }, target = _t["b"], move = false });
        JsonElement asking = await Wait(id, s => s == "asking");
        Assert.Equal("x.txt", asking.GetProperty("conflict").GetProperty("name").GetString());
        Assert.Equal("starý", _t.Read("b/x.txt"));

        int question = asking.GetProperty("conflict").GetProperty("question").GetInt32();
        (await Client().PostAsJsonAsync($"/api/jobs/{id}/answer", new { question, choice, all = false })).EnsureSuccessStatusCode();
        await Wait(id, s => s is "done" or "cancelled");
        Assert.Equal(expected, _t.Read("b/x.txt"));
    }

    [Fact]
    public async Task Late_answer_from_another_tab_is_not_used_for_the_next_file()
    {
        foreach (string name in new[] { "1.txt", "2.txt" })
        {
            _t.Write("c/" + name, "nový");
            _t.Write("b/" + name, "starý");
        }
        int id = await Start("copy", new { paths = new[] { _t["c/1.txt"], _t["c/2.txt"] }, target = _t["b"], move = false });
        int first = Question(await Wait(id, s => s == "asking"));
        (await Answer(first, "Skip")).EnsureSuccessStatusCode();
        int second;
        while ((second = Question(await Wait(id, s => s == "asking"))) == first)
        {
            await Task.Delay(20);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await Answer(first, "Overwrite")).StatusCode);
        (await Answer(second, "Skip")).EnsureSuccessStatusCode();

        await Wait(id, s => s == "done");
        Assert.Equal(("starý", "starý"), (_t.Read("b/1.txt"), _t.Read("b/2.txt")));

        static int Question(JsonElement job) => job.GetProperty("conflict").GetProperty("question").GetInt32();
        Task<HttpResponseMessage> Answer(int question, string choice) => Client().PostAsJsonAsync($"/api/jobs/{id}/answer", new { question, choice, all = false });
    }

    [Fact]
    public async Task Closing_a_waiting_job_cancels_it()
    {
        _t.Write("b/x.txt", "starý");
        int id = await Start("copy", new { paths = new[] { _t["a/x.txt"] }, target = _t["b"], move = true });
        await Wait(id, s => s == "asking");
        (await Client().PostAsJsonAsync($"/api/jobs/{id}/close", new { })).EnsureSuccessStatusCode();
        await Wait(id, s => s == "cancelled");
        Assert.Equal(("x", "starý"), (_t.Read("a/x.txt"), _t.Read("b/x.txt")));
    }

    [Fact]
    public async Task Creates_renames_and_deletes()
    {
        HttpClient client = Client();
        (await client.PostAsJsonAsync("/api/folder", new { path = _t["b"], name = "nová" })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/rename", new { path = _t["b/nová"], name = "Nová" })).EnsureSuccessStatusCode();
        Assert.Equal("Nová", new DirectoryInfo(_t["b"]).GetDirectories().Single().Name);
        foreach (string name in new[] { "", "..", "x/y", "Nová" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/folder", new { path = _t["b"], name })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/rename", new { path = _t["a/x.txt"], name = @"..\x.txt" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/rename", new { path = _t["a/x.txt"], name = "složka" })).StatusCode);

        await Run("delete", new { paths = new[] { _t["a/složka"] }, permanent = true });
        Assert.Equal(["prázdná/", "x.txt"], Sorted("a"));
    }

    [Fact]
    public async Task Never_deletes_permanently_without_saying_so()
    {
        ZipFile.CreateFromDirectory(_t["a"], _t["b/a.zip"]);
        HttpResponseMessage response = await Client().PostAsJsonAsync("/api/delete", new { paths = new[] { _t["b/a.zip"] + "|/x.txt" }, permanent = false });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("x.txt", Names(await List(_t["b/a.zip"] + "|/")));
    }

    [Fact]
    public async Task Downloads_a_file_as_it_is_and_a_folder_as_zip()
    {
        _t.Link("a/složka/zpět", "a");
        HttpResponseMessage file = await Download(_t["a/x.txt"]);
        Assert.Equal("x", await file.Content.ReadAsStringAsync());
        Assert.Equal("x.txt", file.Content.Headers.ContentDisposition!.FileNameStar);

        HttpResponseMessage folder = await Download(_t["a"]);
        Assert.Equal("a.zip", folder.Content.Headers.ContentDisposition!.FileNameStar);
        using ZipArchive zip = new(new MemoryStream(await folder.Content.ReadAsByteArrayAsync()));
        Assert.Equal(["_nestaženo.txt", "a/prázdná/", "a/složka/y & z.txt", "a/x.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using StreamReader reader = new(zip.GetEntry("a/složka/y & z.txt")!.Open());
        Assert.Equal("yy", reader.ReadToEnd());
        Assert.Equal(TestFolder.Time.ToLocalTime(), zip.GetEntry("a/x.txt")!.LastWriteTime.DateTime);
    }

    [Fact]
    public async Task Uploads_into_new_folders_with_the_time()
    {
        await Upload("b", "nová/pod složka/ž & č.txt", "New", "obsah");
        Assert.Equal("obsah", _t.Read("b/nová/pod složka/ž & č.txt"));
        Assert.Equal(TestFolder.Time, File.GetLastWriteTimeUtc(_t["b/nová/pod složka/ž & č.txt"]));

        (await Client().PostAsJsonAsync("/api/upload/folders", new { path = _t["b"], names = new[] { "prázdná/uvnitř" } })).EnsureSuccessStatusCode();
        Assert.True(Directory.Exists(_t["b/prázdná/uvnitř"]));
    }

    [Fact]
    public async Task Upload_reports_and_respects_existing_files()
    {
        JsonElement existing = await (await Client().PostAsJsonAsync("/api/upload/check", new { path = _t["a"], names = new[] { "x.txt", "nic.txt", "není/x.txt", "složka/y & z.txt" } })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["x.txt", "složka/y & z.txt"], existing.EnumerateArray().Select(e => e.GetProperty("name").GetString()));

        await Upload("a", "x.txt", "New", "jiný", HttpStatusCode.BadRequest);
        Assert.Equal("x", _t.Read("a/x.txt"));
        await Upload("a", "x.txt", "KeepBoth", "druhý");
        Assert.Equal(("x", "druhý"), (_t.Read("a/x.txt"), _t.Read("a/x (2).txt")));
        await Upload("a", "x.txt", "Overwrite", "jiný");
        Assert.Equal("jiný", _t.Read("a/x.txt"));
        await Upload("a", "složka", "Overwrite", "soubor", HttpStatusCode.BadRequest);
        Assert.True(Directory.Exists(_t["a/složka"]));
    }

    [Theory]
    [InlineData("../ven.txt")]
    [InlineData("nová/../../ven.txt")]
    [InlineData(@"..\ven.txt")]
    [InlineData("/ven.txt")]
    [InlineData("C:ven.txt")]
    [InlineData("x.txt:proud")]
    [InlineData("")]
    public async Task Upload_cannot_leave_the_folder(string name)
    {
        string before = string.Join("|", Directory.GetFileSystemEntries(_t.Root, "*", SearchOption.AllDirectories));
        await Upload("b", name, "Overwrite", "zlo", HttpStatusCode.BadRequest);
        Assert.Equal(before, string.Join("|", Directory.GetFileSystemEntries(_t.Root, "*", SearchOption.AllDirectories)));
    }

    [Fact]
    public async Task Uploads_into_an_archive()
    {
        ZipFile.CreateFromDirectory(_t["a"], _t["b/a.zip"]);
        HttpResponseMessage response = await Client().PostAsync($"/api/upload?path={Uri.EscapeDataString(_t["b/a.zip"] + "|/")}&name=nov%C3%BD.txt&mode=New", new StringContent("v zipu"));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using ZipArchive zip = ZipFile.OpenRead(_t["b/a.zip"]);
        using StreamReader reader = new(zip.GetEntry("nový.txt")!.Open());
        Assert.Equal("v zipu", reader.ReadToEnd());
    }

    [Fact]
    public async Task Tree_lists_only_folders()
    {
        JsonElement folders = await Client().GetFromJsonAsync<JsonElement>("/api/folders?path=" + Uri.EscapeDataString(_t["a"]));
        Assert.Equal(["prázdná", "složka"], folders.EnumerateArray().Select(f => f.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        Assert.Contains(_t["a/složka"].Replace('/', Path.DirectorySeparatorChar), folders.EnumerateArray().Select(f => f.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task Hidden_items_are_compared_only_on_request_and_never_shown_in_the_tree()
    {
        _t.Write("a/.git/config", "g");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(_t["a/.git"], File.GetAttributes(_t["a/.git"]) | FileAttributes.Hidden);
        }

        Assert.DoesNotContain((await Compare()).Items, i => i.GetProperty("path").GetString() == ".git");
        Assert.Contains((await Compare(hidden: true)).Items, i => i.GetProperty("path").GetString() == ".git");
        JsonElement folders = await Client().GetFromJsonAsync<JsonElement>("/api/folders?path=" + Uri.EscapeDataString(_t["a"]));
        Assert.DoesNotContain(folders.EnumerateArray(), f => f.GetProperty("name").GetString() == ".git");
    }

    [Fact]
    public async Task Compares_folders_and_synchronizes_only_what_was_chosen()
    {
        _t.Write("b/x.txt", "jiný", TestFolder.Time.AddHours(1));
        _t.Write("b/navíc.txt", "n");
        _t.Write("b/zůstane.txt", "z");
        (int id, JsonElement[] items) = await Compare();
        Assert.Equal(["RightNewer", "LeftOnly", "LeftOnly", "RightOnly", "RightOnly"], new[] { "x.txt", "složka", "prázdná", "navíc.txt", "zůstane.txt" }.Select(n => items[At(n)].GetProperty("state").GetString()));

        Dictionary<int, string> actions = new() { [At("x.txt")] = "CopyToLeft", [At("složka")] = "CopyToRight", [At("prázdná")] = "None", [At("navíc.txt")] = "CopyToRight" };
        await Run($"compare/{id}/run", new { actions, permanent = false });
        Assert.Equal("jiný", _t.Read("a/x.txt"));
        Assert.Equal(["navíc.txt", "složka/", "složka/y & z.txt", "x.txt", "zůstane.txt"], Sorted("b"));
        Assert.Equal(["prázdná/", "složka/", "složka/y & z.txt", "x.txt"], Sorted("a"));

        int At(string name) => Array.FindIndex(items, i => i.GetProperty("path").GetString() == name);
    }

    [Fact]
    public async Task Comparison_does_not_accept_unknown_items_or_permanent_deletion_without_saying_so()
    {
        (int id, _) = await Compare();
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsJsonAsync($"/api/compare/{id}/run", new { actions = new Dictionary<int, string> { [99] = "CopyToRight" }, permanent = true })).StatusCode);
        (await Client().PostAsJsonAsync($"/api/compare/{id}/close", new { })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync("/api/compare/" + id)).StatusCode);

        ZipFile.CreateFromDirectory(_t["a"], _t["c.zip"]);
        (id, JsonElement[] items) = await Compare(_t["c.zip"] + "|/");
        int only = Array.FindIndex(items, i => i.GetProperty("state").GetString() == "RightOnly");
        Assert.True(only >= 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsJsonAsync($"/api/compare/{id}/run", new { actions = new Dictionary<int, string> { [only] = "DeleteRight" }, permanent = false })).StatusCode);
        Assert.Contains("x.txt", Names(await List(_t["c.zip"] + "|/")));
    }

    [Fact]
    public async Task Compares_the_content_of_files()
    {
        _t.Write("b/1.txt", "a\nb  b\nc");
        _t.Write("b/2.txt", "a\nb b\nc\nd");
        File.WriteAllBytes(_t["b/1.bin"], [1, 0, 3]);
        File.WriteAllBytes(_t["b/2.bin"], [1, 0, 4]);
        Assert.Equal([0, 1, 0, 3], (await Diff("1.txt", "2.txt")).GetProperty("rows").EnumerateArray().Select(r => r[0].GetInt32()));
        Assert.Equal([0, 0, 0, 3], (await Diff("1.txt", "2.txt", space: true)).GetProperty("rows").EnumerateArray().Select(r => r[0].GetInt32()));
        JsonElement binary = await Diff("1.bin", "2.bin");
        Assert.False(binary.GetProperty("text").GetBoolean());
        Assert.Equal(2, binary.GetProperty("firstDifference").GetInt64());
        Assert.Equal(JsonValueKind.Null, (await Diff("1.bin", "1.bin")).GetProperty("firstDifference").ValueKind);

        Task<JsonElement> Diff(string left, string right, bool space = false) => Client().GetFromJsonAsync<JsonElement>($"/api/diff?left={Uri.EscapeDataString(_t["b/" + left])}&right={Uri.EscapeDataString(_t["b/" + right])}&space={space}");
    }

    [Fact]
    public async Task Switches_the_language()
    {
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Client().PostAsJsonAsync("/api/language", new { code = "xx" })).StatusCode);
            HttpResponseMessage response = await Client().PostAsJsonAsync("/api/language", new { code = "en" });
            response.EnsureSuccessStatusCode();
            Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("Twinfile-Language=en"));
            HttpClient client = Client();
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", $"Twinfile-5188={Session(_host)}; Twinfile-Language=en");
            string page = await client.GetStringAsync("/explorer");
            Assert.Contains("lang=\"en\"", page);
            Assert.Contains("Folder tree", page);
            Assert.Matches(@"<small>\d+\.\d+\.\d+(-dev)?</small>", page);
            Assert.Equal("item", (await client.GetFromJsonAsync<JsonElement>("/api/texts")).GetProperty("texts").GetProperty("položka").GetString());
        }
        finally
        {
            L.Use("cs");
        }
    }

    /// <summary>Bez překladu by se v angličtině ukázal český text.</summary>
    [Fact]
    public void Every_text_is_translated()
    {
        string web = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Twinfile.Web"));
        IReadOnlyDictionary<string, string> english = L.Load("en");
        List<string> missing = [];
        int found = 0;
        foreach (string file in Directory.GetFiles(Path.Combine(web, "wwwroot/js")).Concat(Directory.GetFiles(Path.Combine(web, "Explorer"))).Append(Path.Combine(web, "Components/Pages/Explorer.razor")))
        {
            string source = File.ReadAllText(file);
            if (file.EndsWith(".js", StringComparison.Ordinal))
            {
                source = source.Replace(@"\\", @"\");
            }
            foreach (string text in Regex.Matches(source, "(?<![\\w.])(?:L\\.T|t)\\(@?\"([^\"]*)\"").Select(m => m.Groups[1].Value)
                .Concat(Regex.Matches(source, "count\\([^\"]*\"([^\"]+)\", \"([^\"]+)\", \"([^\"]+)\"\\)").SelectMany(m => m.Groups.Values.Skip(1).Select(g => g.Value)))
                .Concat(Regex.Matches(source, "L\\.F\\(\\$\"((?:[^\"{]|\\{[^}]*\\})*)\"").Select(m => { int n = 0; return Regex.Replace(m.Groups[1].Value, "\\{[^}:]*(:[^}]*)?\\}", v => $"{{{n++}{v.Groups[1].Value}}}"); })))
            {
                found++;
                if (!english.ContainsKey(text))
                {
                    missing.Add($"{Path.GetFileName(file)}: {text}");
                }
            }
        }
        Assert.True(found > 100);
        Assert.Empty(missing);
    }

    [Fact]
    public async Task Pinned_folders_and_sections_are_kept()
    {
        await Post("sidebar/pin", new { path = _t["a"], pinned = true });
        await Post("sidebar/pin", new { path = _t["a"] + "\\", pinned = true });
        await Post("sidebar/section", new { newName = "Práce" });
        await Post("sidebar/section", new { newName = "Domov" });
        await Post("sidebar/pin", new { path = _t["b"], section = "Práce", pinned = true });
        await Post("sidebar/section", new { newName = "Práce" }, HttpStatusCode.BadRequest);
        await Post("sidebar/section", new { newName = " " }, HttpStatusCode.BadRequest);
        await Post("sidebar/pin", new { path = "nesmysl", pinned = true }, HttpStatusCode.BadRequest);
        await Post("sidebar/section", new { name = "Domov", move = -1 });
        JsonElement view = await Post("sidebar/section", new { name = "Práce", newName = "Firma" });

        Assert.Equal(["a"], view.GetProperty("pinned").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        Assert.Equal(["Domov", "Firma"], view.GetProperty("sections").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        // Nové spuštění webu čte ze souboru.
        SidebarView again = new Sidebar(_host.Services.GetRequiredService<IConfiguration>(), new Passwords(), shared: false).View();
        Assert.Equal(_t["b"], again.Sections[1].Folders.Single().Path);

        await Post("sidebar/section/remove", new { name = "Firma" });
        view = await Post("sidebar/pin", new { path = _t["a"], pinned = false });
        Assert.Equal(0, view.GetProperty("pinned").GetArrayLength());
        Assert.Equal(1, view.GetProperty("sections").GetArrayLength());
        Assert.True(Directory.Exists(_t["b"]));
    }

    [Fact]
    public async Task Desktop_settings_are_shown_and_never_changed()
    {
        string settings = JsonSerializer.Serialize(new
        {
            Theme = "Dark",
            Pinned = new[] { _t["a"] },
            Sections = new[] { new { Name = "Práce", Folders = new[] { _t["b"] } } },
            Connections = new[] { new { Name = "NAS", Kind = "Sftp", Address = "nas.invalid", Port = 22, User = "jan", ProtectedSecret = "tajne-zasifrovane", HostFingerprint = "otisk" } }
        });
        _t.Write("data/settings.json", settings);

        await Post("sidebar/pin", new { path = _t["a/složka"], section = "Práce", pinned = true });
        await Post("sidebar/section", new { name = "NAS" }, HttpStatusCode.BadRequest);
        await Post("server/remove", new { name = "NAS" }, HttpStatusCode.BadRequest);
        await Post("server", new { original = "NAS", name = "Jiný", kind = "Sftp", address = "x", port = 22 }, HttpStatusCode.BadRequest);
        string view = await Client().GetStringAsync("/api/sidebar");
        JsonElement json = JsonDocument.Parse(view).RootElement;

        Assert.False(json.GetProperty("pinned")[0].GetProperty("own").GetBoolean());
        Assert.Equal([false, true], json.GetProperty("sections")[0].GetProperty("folders").EnumerateArray().Select(f => f.GetProperty("own").GetBoolean()));
        Assert.True(json.GetProperty("servers")[0].GetProperty("remembered").GetBoolean());
        Assert.DoesNotContain("tajne", view);
        Assert.DoesNotContain("otisk", view);
        Assert.Equal(settings, File.ReadAllText(_t["data/settings.json"]));
    }

    [Theory]
    [InlineData("Sftp", "", 22)]
    [InlineData("Sftp", "nas", 0)]
    [InlineData("S3", "file:///c:/", 0)]
    [InlineData("Smb", @"\\nas", 0)]
    [InlineData("Smb", @"\\?\C:\Windows", 0)]
    [InlineData("Smb", @"C:\Windows", 0)]
    public async Task Wrong_server_is_refused(string kind, string address, int port)
    {
        await Post("server", new { name = "Server", kind, address, port }, HttpStatusCode.BadRequest);
        Assert.False(File.Exists(_t["data/web.json"]));
    }

    /// <summary>Celá cesta přes S3: dotaz na klíč, výpis, kopírování oběma směry, náhled, stažení a přejmenování připojení.</summary>
    [Fact]
    public async Task Server_works_like_a_folder()
    {
        using FakeS3 s3 = new();
        s3.Files["dokumenty/slozka/a.txt"] = "ahoj"u8.ToArray();
        await Post("server", new { name = "Sklad", kind = "S3", address = s3.Address, user = "test", region = "us-east-1" });

        HttpResponseMessage closed = await Client().GetAsync("/api/list?path=" + Uri.EscapeDataString("Sklad|/"));
        Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);
        Assert.Equal("Sklad", (await closed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("server").GetString());
        Assert.True((await Post("server/connect", new { name = "Sklad" })).GetProperty("password").GetBoolean());
        Assert.Equal("Sklad|/", (await Post("server/connect", new { name = "Sklad", secret = "test" })).GetProperty("path").GetString());

        Assert.Equal(["dokumenty"], Names(await List("Sklad|/")));
        JsonElement folder = await List("Sklad|/dokumenty/slozka");
        Assert.Equal(["a.txt"], Names(folder));
        Assert.Equal("Sklad|/dokumenty", folder.GetProperty("parent").GetString());
        Assert.False(folder.GetProperty("recycle").GetBoolean());

        await Run("copy", new { paths = new[] { "Sklad|/dokumenty/slozka/a.txt" }, target = _t["b"], move = false });
        Assert.Equal("ahoj", File.ReadAllText(_t["b/a.txt"]));
        await Run("copy", new { paths = new[] { _t["a/x.txt"] }, target = "Sklad|/dokumenty/slozka", move = false });
        Assert.Equal("x", System.Text.Encoding.UTF8.GetString(s3.Files["dokumenty/slozka/x.txt"]));
        Assert.Equal("x", await (await Download("Sklad|/dokumenty/slozka/x.txt")).Content.ReadAsStringAsync());
        Assert.Contains("ahoj", await Client().GetStringAsync("/api/preview?path=" + Uri.EscapeDataString("Sklad|/dokumenty/slozka/a.txt")));

        await Post("sidebar/pin", new { path = "Sklad|/dokumenty", pinned = true });
        JsonElement view = await Post("server", new { original = "Sklad", name = "Archiv", kind = "S3", address = s3.Address, user = "test" });
        Assert.Equal("Archiv|/dokumenty", view.GetProperty("pinned")[0].GetProperty("path").GetString());
        Assert.Contains("tu není", await (await Client().GetAsync("/api/list?path=" + Uri.EscapeDataString("Sklad|/"))).Content.ReadAsStringAsync());
        Assert.DoesNotContain("secret\": \"test", File.ReadAllText(_t["data/web.json"]));
    }

    [Fact]
    public async Task Remembered_password_is_encrypted_and_survives_an_edit()
    {
        if (!Twinfile.Core.Storage.Secrets.CanStore)
        {
            return;
        }
        using FakeS3 s3 = new();
        await Post("server", new { name = "Sklad", kind = "S3", address = s3.Address, user = "test", secret = "zkusebni-heslo", remember = true });
        JsonElement view = await Post("server", new { original = "Sklad", name = "Sklad", kind = "S3", address = s3.Address, user = "test", secret = "", remember = true });

        Assert.True(view.GetProperty("servers")[0].GetProperty("remembered").GetBoolean());
        Assert.DoesNotContain("zkusebni-heslo", File.ReadAllText(_t["data/web.json"]));
        Assert.Equal("Sklad|/", (await Post("server/connect", new { name = "Sklad" })).GetProperty("path").GetString());
    }

    [Fact]
    public async Task Disconnects_a_server_and_asks_before_interrupting_work()
    {
        using FakeS3 s3 = new();
        s3.Files["dokumenty/slozka/x.txt"] = "server"u8.ToArray();
        await Post("server", new { name = "Sklad", kind = "S3", address = s3.Address, user = "test" });
        await Post("server/connect", new { name = "Sklad", secret = "test" });
        Assert.True(await Connected());

        // Kopírování čeká na odpověď, co s existujícím souborem.
        int id = (await Post("copy", new { paths = new[] { _t["a/x.txt"] }, target = "Sklad|/dokumenty/slozka", move = false })).GetProperty("id").GetInt32();
        Assert.Contains("x.txt", (await Post("server/disconnect", new { name = "Sklad" })).GetProperty("busy")[0].GetString());
        Assert.True(await Connected());

        Assert.Equal(0, (await Post("server/disconnect", new { name = "Sklad", force = true })).GetProperty("busy").GetArrayLength());
        Assert.False(await Connected());
        JsonElement job = (await Client().GetFromJsonAsync<JsonElement>("/api/jobs")).EnumerateArray().Single(j => j.GetProperty("id").GetInt32() == id);
        Assert.Equal("cancelled", job.GetProperty("state").GetString());
        Assert.Equal("server"u8.ToArray(), s3.Files["dokumenty/slozka/x.txt"]);
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync("/api/list?path=" + Uri.EscapeDataString("Sklad|/"))).StatusCode);

        await Post("server/connect", new { name = "Sklad", secret = "test" });
        Assert.Equal(["dokumenty"], Names(await List("Sklad|/")));
        Assert.Equal(0, (await Post("server/disconnect", new { name = "Sklad" })).GetProperty("busy").GetArrayLength());
        Assert.False(await Connected());

        async Task<bool> Connected() => (await Client().GetFromJsonAsync<JsonElement>("/api/sidebar")).GetProperty("servers")[0].GetProperty("connected").GetBoolean();
    }

    [Fact]
    public async Task Git_shows_changes_commits_and_switches_branches()
    {
        string root = _t["repo"];
        _t.Write("repo/složka/a.txt", "a\n");
        _t.Write("repo/b.txt", "b\n");
        Git("init", "-q", "-b", "main");
        foreach ((string key, string value) in new[] { ("user.name", "Test"), ("user.email", "test@example.invalid"), ("commit.gpgsign", "false"), ("core.hooksPath", "nic"), ("core.autocrlf", "false") })
        {
            Git("config", key, value);
        }
        Git("add", "-A");
        Git("commit", "-qm", "první");
        _t.Write("repo/složka/a.txt", "a2\n");
        _t.Write("repo/c.txt", "c\n");

        JsonElement status = await Get("git?path=" + Uri.EscapeDataString(root));
        Assert.Equal(("main", 2), (status.GetProperty("branch").GetString(), status.GetProperty("changed").GetInt32()));
        Assert.Equal("""{"složka":"Modified","c.txt":"Untracked"}""", Text(status.GetProperty("marks")));
        Assert.Equal("""{"a.txt":"Modified"}""", Text((await Get("git?path=" + Uri.EscapeDataString(_t["repo/složka"]))).GetProperty("marks")));
        Assert.Equal(HttpStatusCode.NoContent, (await Client().GetAsync("/api/git?path=" + Uri.EscapeDataString(_t["a"]))).StatusCode);

        string query = "root=" + Uri.EscapeDataString(root);
        Assert.Equal(2, (await Get("git/changes?" + query)).GetProperty("changes").GetArrayLength());
        JsonElement diff = await Get($"git/diff?{query}&path={Uri.EscapeDataString("složka/a.txt")}");
        Assert.Equal("a|a2", diff.GetProperty("rows")[0][2].GetString() + "|" + diff.GetProperty("rows")[0][4].GetString());
        // Soubor, který se nezměnil, ani cesta ven z repozitáře se nevydají.
        foreach (string path in new[] { "b.txt", "../a/x.txt" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync($"/api/git/diff?{query}&path={Uri.EscapeDataString(path)}")).StatusCode);
        }

        await Send("git/commit", new { root, paths = new[] { "složka/a.txt" }, message = " " }, HttpStatusCode.BadRequest);
        await Send("git/commit", new { root, paths = new[] { "nic.txt" }, message = "x" }, HttpStatusCode.BadRequest);
        await Send("git/commit", new { root = _t["a"], paths = new[] { "x.txt" }, message = "x" }, HttpStatusCode.BadRequest);
        await Send("git/commit", new { root, paths = new[] { "složka/a.txt" }, message = "druhý" }, HttpStatusCode.NoContent);
        await Send("git/discard", new { root, paths = new[] { "c.txt" }, permanent = true }, HttpStatusCode.NoContent);
        Assert.False(File.Exists(_t["repo/c.txt"]));

        JsonElement commit = (await Get("git/log?" + query))[0].GetProperty("commit");
        Assert.Equal("druhý", commit.GetProperty("subject").GetString());
        string ids = $"&id={commit.GetProperty("id").GetString()}&parent={commit.GetProperty("parents")[0].GetString()}";
        Assert.Equal("složka/a.txt", (await Get("git/show?" + query + ids)).GetProperty("files")[0].GetProperty("path").GetString());
        Assert.True((await Get($"git/diff?{query}{ids}&path={Uri.EscapeDataString("složka/a.txt")}")).GetProperty("text").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await Client().GetAsync($"/api/git/show?{query}&id=--output=x")).StatusCode);

        await Run("git/run", new { root, action = "create", branch = "nová" });
        Assert.Equal("nová", (await Get("git?path=" + Uri.EscapeDataString(root))).GetProperty("branch").GetString());
        await Run("git/run", new { root, action = "rebase", branch = "main" });
        await Run("git/run", new { root, action = "switch", branch = "main" });
        await Send("git/run", new { root, action = "switch", branch = "--detach" }, HttpStatusCode.BadRequest);
        await Send("git/run", new { root, action = "gc" }, HttpStatusCode.BadRequest);
        Assert.True((await Get($"git/merged?{query}&branch={Uri.EscapeDataString("nová")}")).GetProperty("merged").GetBoolean());
        await Run("git/run", new { root, action = "delete", branch = "nová" });
        Assert.Equal(1, (await Get("git/branches?" + query)).GetProperty("branches").GetArrayLength());

        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            // Objekty gitu jsou jen pro čtení a úklid by je na Windows nesmazal.
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Task<JsonElement> Get(string path) => Client().GetFromJsonAsync<JsonElement>("/api/" + path);

        static string Text(JsonElement element) => Regex.Unescape(element.GetRawText());

        async Task Send(string path, object body, HttpStatusCode expected)
        {
            HttpResponseMessage response = await Client().PostAsJsonAsync("/api/" + path, body);
            Assert.True(response.StatusCode == expected, $"{path}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        void Git(params string[] args)
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", args) { WorkingDirectory = root, CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }

    [Fact]
    public async Task Command_runs_in_the_folder_and_streams_its_output()
    {
        string path = _t["a"];
        string output = await Command(path, OperatingSystem.IsWindows() ? "echo žluť> nový.txt & type nový.txt & echo chyba>&2 & exit /b 3" : "echo žluť> nový.txt; cat nový.txt; echo chyba >&2; exit 3");
        JsonElement[] lines = [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).SelectMany(b => JsonDocument.Parse(b).RootElement.EnumerateArray())];
        Assert.Contains(lines, l => l[0].GetInt32() == 0 && l[1].GetString()!.Trim() == "žluť");
        Assert.Contains(lines, l => l[0].GetInt32() == 1 && l[1].GetString()!.Trim() == "chyba");
        Assert.Equal(2, lines[^1][0].GetInt32());
        Assert.Contains("3", lines[^1][1].GetString());
        Assert.True(File.Exists(Path.Combine(path, "nový.txt")));

        Assert.Equal(_t.Root, (await Post("shell", new { path, command = "cd .." })).GetProperty("go").GetString());
        await Post("shell", new { path = _t["neexistuje"], command = "echo x" }, HttpStatusCode.BadRequest);
        await Post("shell", new { path = "Server|/složka", command = "echo x" }, HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(header: false).PostAsJsonAsync("/api/shell", new { path, command = "echo x" })).StatusCode);

        async Task<string> Command(string folder, string command)
        {
            HttpResponseMessage response = await Client().PostAsJsonAsync("/api/shell", new { path = folder, command });
            Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
            return await response.Content.ReadAsStringAsync();
        }
    }

    [Fact]
    public async Task Command_stops_when_the_page_goes_away()
    {
        string path = _t["a"];
        bool windows = OperatingSystem.IsWindows();
        using CancellationTokenSource page = new();
        HttpRequestMessage request = new(HttpMethod.Post, "/api/shell")
        {
            Content = JsonContent.Create(new { path, command = windows ? "echo start & ping -n 60 127.0.0.1 >bezi.txt & echo x> hotovo.txt" : "echo start; sleep 2; echo x> hotovo.txt" })
        };
        HttpResponseMessage response = await Client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, page.Token);
        using (Stream stream = await response.Content.ReadAsStreamAsync(page.Token))
        {
            Assert.True(await stream.ReadAsync(new byte[100], page.Token) > 0);
            await page.CancelAsync();
        }
        response.Dispose();
        if (windows)
        {
            // Dokud příkaz běží, drží bezi.txt otevřený. Pomalý počítač ho může ukončovat i pár sekund, sám by ale běžel minutu.
            for (int i = 0; ; i++)
            {
                try
                {
                    File.Delete(Path.Combine(path, "bezi.txt"));
                    break;
                }
                catch (IOException) when (i < 300)
                {
                    await Task.Delay(100);
                }
            }
        }
        await Task.Delay(TimeSpan.FromSeconds(windows ? 0.5 : 3.5));
        Assert.False(File.Exists(Path.Combine(path, "hotovo.txt")));
    }

    [Fact]
    public async Task Path_is_split_into_folders_that_can_be_opened()
    {
        JsonElement[] parts = [.. (await List(_t["a"])).GetProperty("parts").EnumerateArray()];
        Assert.Equal(System.IO.Path.GetPathRoot(_t["a"]), parts[0].GetProperty("text").GetString());
        Assert.Equal("a", parts[^1].GetProperty("text").GetString());
        Assert.Equal(_t[""].TrimEnd('\\', '/'), parts[^2].GetProperty("path").GetString());
        await List(parts[^2].GetProperty("path").GetString()!);

        using FakeS3 s3 = new();
        s3.Files["dokumenty/slozka/x.txt"] = [1];
        await Post("server", new { name = "Sklad", kind = "S3", address = s3.Address, user = "test" });
        await Post("server/connect", new { name = "Sklad", secret = "test" });
        parts = [.. (await List("Sklad|/dokumenty/slozka")).GetProperty("parts").EnumerateArray()];
        Assert.Equal(["Sklad", "dokumenty", "slozka"], parts.Select(p => p.GetProperty("text").GetString()));
        Assert.Equal(["Sklad|/", "Sklad|/dokumenty", "Sklad|/dokumenty/slozka"], parts.Select(p => p.GetProperty("path").GetString()));
    }

    [Fact]
    public async Task Works_with_an_encrypted_ftp_server()
    {
        using Twinfile.Core.Tests.FakeFtp ftp = new(tls: true);
        ftp.Add("/data/a.txt", "ahoj");
        await Post("server", new { name = "Web", kind = "Ftps", address = "127.0.0.1", port = ftp.Port, user = "test" });
        Assert.True((await Post("server/connect", new { name = "Web" })).GetProperty("password").GetBoolean());

        JsonElement unknown = await Post("server/connect", new { name = "Web", secret = "test" });
        Assert.Equal(ftp.Fingerprint, unknown.GetProperty("fingerprint").GetString());
        Assert.Equal("Web|/", (await Post("server/connect", new { name = "Web", secret = "test", fingerprint = ftp.Fingerprint })).GetProperty("path").GetString());

        Assert.Equal(["a.txt"], Names(await List("Web|/data")));
        await Wait((await Post("copy", new { paths = new[] { _t["a/x.txt"] }, target = "Web|/data", move = false })).GetProperty("id").GetInt32(), s => s is not ("running" or "asking"));
        Assert.True(ftp.Files.ContainsKey("/data/x.txt"));

        await Post("server/disconnect", new { name = "Web" });
        // Potvrzený otisk si web pamatuje.
        Assert.Equal("Web|/", (await Post("server/connect", new { name = "Web", secret = "test" })).GetProperty("path").GetString());
    }

    /// <summary>Na serveru může být v jménu zpětné lomítko; při rozbalení na Windows by soubor skončil mimo cílovou složku.</summary>
    [Fact]
    public async Task Zip_leaves_out_names_that_could_escape_the_folder()
    {
        using FakeS3 s3 = new();
        s3.Files["dokumenty/slozka/a.txt"] = "ahoj"u8.ToArray();
        s3.Files[@"dokumenty/slozka/..\..\zle.txt"] = "x"u8.ToArray();
        await Post("server", new { name = "Sklad", kind = "S3", address = s3.Address, user = "test" });
        await Post("server/connect", new { name = "Sklad", secret = "test" });

        using ZipArchive zip = new(await (await Download("Sklad|/dokumenty/slozka")).Content.ReadAsStreamAsync());

        Assert.Equal(["_nestaženo.txt", "slozka/a.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using StreamReader report = new(zip.GetEntry("_nestaženo.txt")!.Open());
        Assert.Contains("zle.txt", report.ReadToEnd());
    }

    private async Task<JsonElement> Post(string path, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        HttpResponseMessage response = await Client().PostAsJsonAsync("/api/" + path, body);
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{path}: {response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task Upload(string folder, string name, string mode, string content, HttpStatusCode expected = HttpStatusCode.NoContent)
    {
        HttpResponseMessage response = await Client().PostAsync($"/api/upload?path={Uri.EscapeDataString(_t[folder])}&name={Uri.EscapeDataString(name)}&mode={mode}&time={TestFolder.Time:yyyy-MM-ddTHH:mm:ss}Z", new StringContent(content));
        Assert.True(response.StatusCode == expected, response.StatusCode + await response.Content.ReadAsStringAsync());
    }

    private async Task<(int Id, JsonElement[] Items)> Compare(string? right = null, bool hidden = false)
    {
        // S archivem se porovnává prázdnější složka, aby v něm něco bylo navíc.
        int id = await Start("compare", new { left = right == null ? _t["a"] : _t["b"], right = right ?? _t["b"], recursive = true, byContent = false, ignoreTime = false, hidden });
        for (int i = 0; i < 50; i++)
        {
            JsonElement result = await Client().GetFromJsonAsync<JsonElement>("/api/compare/" + id);
            if (!result.GetProperty("running").GetBoolean())
            {
                return (id, [.. result.GetProperty("items").EnumerateArray()]);
            }
        }
        throw new TimeoutException();
    }

    private static string Session(WebApplicationFactory<Program> host) => host.Services.GetRequiredService<LocalKey>().Session;

    /// <summary>Stálý klíč v cookie být nesmí a cookie z minulého spuštění už neplatí.</summary>
    [Fact]
    public async Task Cookie_is_not_the_key_and_ends_with_the_web()
    {
        using WebApplicationFactory<Program> restarted = _host.WithWebHostBuilder(_ => { });
        string old = Session(_host);
        Assert.NotEqual(old, Session(restarted));

        HttpContext open = await Send(_host, "/open", "?key=" + Key, "");
        Assert.Contains(old, open.Response.Headers.SetCookie.ToString());
        Assert.DoesNotContain(Key, open.Response.Headers.SetCookie.ToString());
        Assert.Equal(200, (await Send(_host, "/api/places", "", old)).Response.StatusCode);
        Assert.Equal(401, (await Send(_host, "/api/places", "", Key)).Response.StatusCode);
        Assert.Equal(401, (await Send(restarted, "/api/places", "", old)).Response.StatusCode);

        static Task<HttpContext> Send(WebApplicationFactory<Program> host, string path, string query, string cookie) => host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Loopback;
            c.Request.Method = "GET";
            c.Request.Scheme = "http";
            c.Request.Host = new HostString("localhost", 5188);
            c.Request.Path = path;
            c.Request.QueryString = new QueryString(query);
            c.Request.Headers.Cookie = "Twinfile-5188=" + cookie;
        });
    }

    private HttpClient Client(bool header = true)
    {
        HttpClient client = new(_host.Server.CreateHandler(c => c.Connection.RemoteIpAddress = IPAddress.Loopback)) { BaseAddress = new Uri("http://localhost:5188") };
        client.DefaultRequestHeaders.Add("Cookie", "Twinfile-5188=" + Session(_host));
        if (header)
        {
            client.DefaultRequestHeaders.Add("X-Twinfile", "1");
        }
        return client;
    }

    private async Task<HttpResponseMessage> Download(string path)
    {
        HttpClient client = Client();
        JsonElement ticket = await (await client.PostAsJsonAsync("/api/download", new { paths = new[] { path } })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        return (await client.GetAsync("/api/download/" + ticket.GetProperty("id").GetString())).EnsureSuccessStatusCode();
    }

    private Task<JsonElement> List(string path) => Client().GetFromJsonAsync<JsonElement>("/api/list?path=" + Uri.EscapeDataString(path));

    private static string[] Names(JsonElement list) => [.. list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];

    private string[] Sorted(string folder) => [.. Directory.EnumerateFileSystemEntries(_t[folder], "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(_t[folder], p).Replace('\\', '/') + (Directory.Exists(p) ? "/" : "")).Order(StringComparer.Ordinal)];

    private async Task<int> Start(string action, object body)
    {
        HttpResponseMessage response = await Client().PostAsJsonAsync("/api/" + action, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    private async Task Run(string action, object body)
    {
        JsonElement job = await Wait(await Start(action, body), s => s is "done" or "failed");
        Assert.True(job.GetProperty("state").GetString() == "done", job.ToString());
    }

    private async Task<JsonElement> Wait(int id, Func<string, bool> until)
    {
        for (int i = 0; i < 200; i++)
        {
            JsonElement job = (await Client().GetFromJsonAsync<JsonElement>("/api/jobs")).EnumerateArray().Single(j => j.GetProperty("id").GetInt32() == id);
            if (until(job.GetProperty("state").GetString()!))
            {
                return job;
            }
            await Task.Delay(25);
        }
        throw new TimeoutException();
    }
}
