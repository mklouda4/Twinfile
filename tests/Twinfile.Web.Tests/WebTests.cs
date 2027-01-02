using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Twinfile.Core.Tests;

namespace Twinfile.Web.Tests;

public sealed class WebTests : IDisposable
{
    private readonly TestFolder _t = new();
    private readonly List<IDisposable> _hosts = [];

    private readonly FakeFtp _ftp = new(tls: true);

    public WebTests()
    {
        _ftp.Folders["/pod"] = true;
        _ftp.Add("/100% #1 & žluť.txt", "obsah <script>alert(1)</script>");
        _ftp.Add("/pod/b.txt", "b");
        _ftp.Add("/zlý.svg", "<svg onload='alert(1)'/>");
        _t.Write("mimo/tajné.txt", "tajné");
    }

    public void Dispose()
    {
        _hosts.ForEach(h => h.Dispose());
        _ftp.Dispose();
        _t.Dispose();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/explorer")]
    public async Task Without_sign_in_leads_to_Authly(string address)
    {
        HttpResponseMessage response = await Client(role: null).GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://auth.test/connect/authorize", response.Headers.Location!.ToString());
        Assert.Contains("code_challenge_method=S256", response.Headers.Location.Query);
    }

    /// <summary>Projde všechny adresy rozhraní, aby se nová nezapomněla ochránit.</summary>
    [Theory]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    public async Task Interface_needs_the_right_role(string? role, HttpStatusCode expected)
    {
        HttpClient client = Client(role);
        List<RouteEndpoint> all = [.. Interface()];
        Assert.True(all.Count > 20);
        foreach (RouteEndpoint endpoint in all)
        {
            string address = endpoint.RoutePattern.RawText!.Replace("{id:int}", "1").Replace("{index:int}", "0").Replace("{id}", "x");
            HttpRequestMessage request = new(new HttpMethod(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods[0]), address) { Headers = { { "X-Twinfile", "1" } } };
            Assert.Equal(expected, (await client.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task Another_role_is_not_enough()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(role: "user").GetAsync("/explorer")).StatusCode);
    }

    [Fact]
    public async Task Can_be_installed_as_an_app()
    {
        // Prohlížeč si tyhle soubory bere i bez přihlášení.
        HttpClient client = Client(role: null);
        HttpResponseMessage response = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal("application/manifest+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("manifest-src 'self'", response.Headers.GetValues("Content-Security-Policy").Single());
        using System.Text.Json.JsonDocument manifest = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        IEnumerable<string> files = manifest.RootElement.GetProperty("icons").EnumerateArray().Select(i => "/" + i.GetProperty("src").GetString());

        // Kdyby jeden soubor chyběl, service worker se vůbec nenainstaluje.
        string worker = await client.GetStringAsync("/sw.js");
        string saved = worker.Split("const FILES = [")[1].Split(']')[0].Replace("OFFLINE", "\"/offline.html\"");
        foreach (string file in files.Concat(saved.Split(',').Select(f => f.Trim().Trim('"'))))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(file)).StatusCode);
        }
    }

    [Fact]
    public void Does_not_start_without_sign_in_settings()
    {
        using WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("LocalOnly", "true");
        });

        Assert.Contains("Authly", Assert.ThrowsAny<Exception>(() => host.CreateClient()).ToString());
    }

    [Fact]
    public async Task Page_has_no_commands_or_git()
    {
        HttpClient client = Client("admin");

        Assert.Equal("/explorer", (await client.GetAsync("/")).Headers.Location!.ToString());
        string page = await client.GetStringAsync("/explorer");
        Assert.Contains("data-shared", page);
        Assert.Contains("action=\"logout\"", page);
        Assert.DoesNotContain("ex-shell", page);
        Assert.Contains("ex-empty", page);
        Assert.DoesNotContain("ex-language", page);
    }

    [Theory]
    [InlineData("/api/git?path=NAS%7C/")]
    [InlineData("/browse?folder=data")]
    [InlineData("/open?key=x")]
    public async Task Parts_for_own_computer_are_missing(string address)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await Client("admin").GetAsync(address)).StatusCode);
    }

    [Fact]
    public void Commands_for_own_computer_are_missing()
    {
        Client("admin");
        List<string> addresses = [.. Interface().Select(e => e.RoutePattern.RawText!)];

        Assert.Contains(addresses, a => a.EndsWith("/list"));
        Assert.DoesNotContain(addresses, a => a.Contains("shell") || a.Contains("git") || a.Contains("language"));
    }

    /// <summary>Cesta uživatele: prázdný web, přidání NASu, ověření certifikátu a procházení.</summary>
    [Fact]
    public async Task Server_is_added_in_the_page()
    {
        HttpClient client = Client("admin");
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>("/api/places")).EnumerateArray());
        Assert.Equal("Nejdřív otevři některý server.", (await ReadAsync(await client.GetAsync("/api/list?path="))).GetProperty("error").GetString());

        JsonElement view = await ReadAsync(await PostAsync(client, "/api/server", Nas(remember: false)));
        Assert.True(view.GetProperty("canRemember").GetBoolean());
        Assert.True((await ReadAsync(await PostAsync(client, "/api/server/connect", new { name = "NAS" }))).GetProperty("password").GetBoolean());
        Assert.Equal(_ftp.Fingerprint, (await ReadAsync(await PostAsync(client, "/api/server/connect", new { name = "NAS", secret = "test" }))).GetProperty("fingerprint").GetString());
        Assert.Equal("NAS|/", (await ReadAsync(await PostAsync(client, "/api/server/connect", new { name = "NAS", secret = "test", fingerprint = _ftp.Fingerprint }))).GetProperty("path").GetString());

        Assert.Equal(["b.txt"], Names(await ListAsync(client, "NAS|/pod")));
        // Nová složka na NASu je vidět hned, nic se kvůli ní nenastavuje.
        _ftp.Folders["/přidaná"] = true;
        Assert.Contains("přidaná", Names(await ListAsync(client, "NAS|/")));
        view = await ReadAsync(await PostAsync(client, "/api/sidebar/pin", new { path = "NAS|/pod", pinned = true }));
        Assert.Equal("NAS|/pod", view.GetProperty("pinned")[0].GetProperty("path").GetString());
    }

    /// <summary>Nový kontejner se stejnými svazky se k serveru připojí sám. Bez klíčů se na heslo jen zeptá.</summary>
    [Fact]
    public async Task Password_is_encrypted_and_survives_a_restart()
    {
        HttpClient client = await ConnectedAsync(remember: true);
        string stored = File.ReadAllText(_t["nastavení/web.json"]);
        Assert.Contains("ProtectedSecret", stored);
        Assert.DoesNotContain("\"test\"", stored.Replace("\"User\": \"test\"", ""));
        Assert.DoesNotContain("test", (await client.GetStringAsync("/api/sidebar")).Replace("\"user\":\"test\"", ""));

        HttpClient next = Client("admin");
        Assert.Equal("NAS|/", (await ReadAsync(await PostAsync(next, "/api/server/connect", new { name = "NAS" }))).GetProperty("path").GetString());

        Directory.Delete(_t["klíče"], true);
        Assert.True((await ReadAsync(await PostAsync(Client("admin"), "/api/server/connect", new { name = "NAS" }))).GetProperty("password").GetBoolean());
    }

    /// <summary>Jinak by šlo změnou adresy poslat uložené heslo na cizí server.</summary>
    [Theory]
    [InlineData("Ftps", "localhost", "test", 0)]
    [InlineData("Ftp", "127.0.0.1", "test", 0)]
    [InlineData("Ftps", "127.0.0.1", "jiný", 0)]
    [InlineData("Ftps", "127.0.0.1", "test", 1)]
    public async Task Stored_password_stays_with_its_server(string kind, string address, string user, int port)
    {
        HttpClient client = await ConnectedAsync(remember: true);
        async Task<bool> SaveAsync(string k, string a, string u, int p) =>
            (await ReadAsync(await PostAsync(client, "/api/server", new { original = "NAS", name = "NAS", kind = k, address = a, port = p, user = u, secret = "", remember = true })))
            .GetProperty("servers")[0].GetProperty("remembered").GetBoolean();

        Assert.True(await SaveAsync("Ftps", "127.0.0.1", "test", _ftp.Port));
        Assert.False(await SaveAsync(kind, address, user, _ftp.Port - port));
        Assert.True((await ReadAsync(await PostAsync(client, "/api/server/connect", new { name = "NAS" }))).GetProperty("password").GetBoolean());
    }

    /// <summary>Připojení nesmí vést na disk ani do souborů toho serveru, na kterém web běží.</summary>
    [Fact]
    public async Task Connection_cannot_lead_to_the_host()
    {
        HttpClient client = Client("admin");

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/server", new { name = "x", kind = "Smb", address = @"\\localhost\c$" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/server", new { name = "x", kind = "Sftp", address = "nas", port = 22, privateKeyPath = "/keys/key.xml" })).StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonElement>("/api/sidebar")).GetProperty("servers").GetArrayLength());
    }

    [Fact]
    public async Task Downloads_as_an_attachment()
    {
        HttpClient client = await ConnectedAsync();
        HttpResponseMessage prepared = await PostAsync(client, "/api/download", new { paths = new[] { "NAS|/100% #1 & žluť.txt" } });
        Assert.True(prepared.IsSuccessStatusCode, await prepared.Content.ReadAsStringAsync());
        string id = (await ReadAsync(prepared)).GetProperty("id").GetString()!;

        HttpResponseMessage download = await client.GetAsync("/api/download/" + id);
        Assert.Equal("obsah <script>alert(1)</script>", await download.Content.ReadAsStringAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("100% #1 & žluť.txt", download.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Contains("nosniff", download.Headers.GetValues("X-Content-Type-Options"));
    }

    [Theory]
    [InlineData("NAS|/../mimo")]
    [InlineData("NAS|/pod/../..")]
    [InlineData("jiná|/")]
    [InlineData("C:\\")]
    [InlineData("C:\\|/")]
    [InlineData("/")]
    [InlineData("/etc")]
    [InlineData("")]
    public async Task Outside_is_not_available(string path)
    {
        HttpClient client = await ConnectedAsync();
        string text = Uri.EscapeDataString(path);
        foreach (string address in new[] { "/api/list?path=" + text, "/api/folders?path=" + text, "/api/preview?path=" + text })
        {
            HttpResponseMessage response = await client.GetAsync(address);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain(_t["mimo"], await response.Content.ReadAsStringAsync());
        }
        foreach ((string address, object body) in new (string, object)[]
        {
            ("/api/folder", new { path, name = "nová" }),
            ("/api/copy", new { paths = new[] { "NAS|/pod" }, target = path, move = true }),
            ("/api/download", new { paths = new[] { path + "/tajné.txt" } }),
            ("/api/delete", new { paths = new[] { path + "/tajné.txt" }, permanent = true }),
            ("/api/upload/folders", new { path, names = new[] { "nová" } })
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, address, body)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, path, "nový.txt", "x")).StatusCode);
        Assert.Equal(["tajné.txt"], Directory.GetFileSystemEntries(_t["mimo"]).Select(Path.GetFileName));
        Assert.Equal("b", _ftp.Text("/pod/b.txt"));
    }

    [Fact]
    public async Task Svg_is_not_shown_as_an_image()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await (await ConnectedAsync()).GetAsync("/api/image?path=" + Uri.EscapeDataString("NAS|/zlý.svg"))).StatusCode);
    }

    [Fact]
    public async Task Uploads_copies_moves_renames_and_deletes()
    {
        HttpClient client = await ConnectedAsync();

        (await UploadAsync(client, "NAS|/", "nové/hluboko/x.txt", "první")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, "NAS|/", "nové/hluboko/x.txt", "druhý")).StatusCode);
        Assert.Equal("první", _ftp.Text("/nové/hluboko/x.txt"));
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, "NAS|/", "../mimo/x.txt", "x")).StatusCode);

        await RunAsync(client, "/api/copy", new { paths = new[] { "NAS|/pod" }, target = "NAS|/nové" });
        Assert.Equal("b", _ftp.Text("/nové/pod/b.txt"));
        await RunAsync(client, "/api/copy", new { paths = new[] { "NAS|/pod/b.txt" }, target = "NAS|/nové/hluboko", move = true });
        Assert.Equal("b", _ftp.Text("/nové/hluboko/b.txt"));
        Assert.False(_ftp.Files.ContainsKey("/pod/b.txt"));
        (await PostAsync(client, "/api/rename", new { path = "NAS|/nové/hluboko/b.txt", name = "c.txt" })).EnsureSuccessStatusCode();
        Assert.Equal("b", _ftp.Text("/nové/hluboko/c.txt"));

        // Koš na serveru není, bez výslovného souhlasu se proto nesmaže nic.
        Assert.False((await ListAsync(client, "NAS|/nové")).GetProperty("recycle").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/delete", new { paths = new[] { "NAS|/nové/hluboko/c.txt" } })).StatusCode);
        await RunAsync(client, "/api/delete", new { paths = new[] { "NAS|/nové/hluboko/c.txt" }, permanent = true });
        Assert.False(_ftp.Files.ContainsKey("/nové/hluboko/c.txt"));
        Assert.DoesNotContain(_ftp.Files.Keys, f => f.EndsWith(".twtmp"));
    }

    [Fact]
    public async Task Another_page_cannot_change_anything()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await (await ConnectedAsync()).PostAsJsonAsync("/api/delete", new { paths = new[] { "NAS|/pod" }, permanent = true })).StatusCode);
        Assert.Equal("b", _ftp.Text("/pod/b.txt"));
    }

    [Fact]
    public async Task Sign_out_needs_a_token()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Client("admin").PostAsync("/logout", null)).StatusCode);
    }

    private IEnumerable<RouteEndpoint> Interface() =>
        ((WebApplicationFactory<Program>)_hosts[^1]).Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/"));

    private object Nas(bool remember) => new { name = "NAS", kind = "Ftps", address = "127.0.0.1", port = _ftp.Port, user = "test", secret = "test", remember };

    private async Task<HttpClient> ConnectedAsync(bool remember = false)
    {
        HttpClient client = Client("admin");
        (await PostAsync(client, "/api/server", Nas(remember))).EnsureSuccessStatusCode();
        HttpResponseMessage connected = await PostAsync(client, "/api/server/connect", new { name = "NAS", secret = remember ? null : "test", fingerprint = _ftp.Fingerprint });
        Assert.Equal("NAS|/", (await ReadAsync(connected)).GetProperty("path").GetString());
        return client;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string address, object body) =>
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, address) { Headers = { { "X-Twinfile", "1" } }, Content = JsonContent.Create(body) });

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, string path, string name, string content) =>
        await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"/api/upload?path={Uri.EscapeDataString(path)}&name={Uri.EscapeDataString(name)}&mode=New") { Headers = { { "X-Twinfile", "1" } }, Content = new StringContent(content) });

    private static Task<JsonElement> ReadAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<JsonElement> ListAsync(HttpClient client, string path) => client.GetFromJsonAsync<JsonElement>("/api/list?path=" + Uri.EscapeDataString(path));

    private static IEnumerable<string> Names(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!);

    /// <summary>Spustí úlohu a počká, až bez chyb skončí.</summary>
    private static async Task RunAsync(HttpClient client, string address, object body)
    {
        HttpResponseMessage response = await PostAsync(client, address, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        int id = (await ReadAsync(response)).GetProperty("id").GetInt32();
        for (int i = 0; i < 500; i++)
        {
            JsonElement job = (await client.GetFromJsonAsync<JsonElement>("/api/jobs")).EnumerateArray().Single(j => j.GetProperty("id").GetInt32() == id);
            if (job.GetProperty("state").GetString() != "running")
            {
                Assert.True(job.GetProperty("state").GetString() == "done", job.ToString());
                return;
            }
            await Task.Delay(20);
        }
        Assert.Fail("Úloha neskončila.");
    }

    private HttpClient Client(string? role)
    {
        WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("DataProtection:KeysPath", _t["klíče"]);
            b.UseSetting("DataDirectory", _t["nastavení"]);
            b.UseSetting("Authly:Authority", "https://auth.test/");
            b.UseSetting("Authly:ClientId", "twinfile");
            b.UseSetting("Authly:ClientSecret", "test");
            b.ConfigureTestServices(services =>
            {
                services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                    o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
                        new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://auth.test/connect/authorize" }));
                if (role != null)
                {
                    services.AddSingleton(new TestRole(role));
                    services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestSignIn>("Test", null);
                    services.PostConfigure<AuthenticationOptions>(o => o.DefaultScheme = o.DefaultChallengeScheme = "Test");
                }
            });
        });
        _hosts.Add(host);
        return host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
    }

    private sealed record TestRole(string Name);

    private sealed class TestSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, TestRole role)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "Test"), new Claim("roles", role.Name)], "Test", "name", "roles")), "Test")));
    }
}
