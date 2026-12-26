using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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

    public WebTests()
    {
        _t.Write("data/100% #1 & žluť.txt", "obsah <script>alert(1)</script>");
        _t.Write("data/pod/b.txt", "b");
        _t.Write("data/zlý.svg", "<svg onload='alert(1)'/>");
        _t.Write("mimo/tajné.txt", "tajné");
        _t.Link("data/ven", "mimo");
    }

    public void Dispose()
    {
        _hosts.ForEach(h => h.Dispose());
        _t.Dispose();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/browse?folder=data")]
    [InlineData("/view?folder=data&path=pod/b.txt")]
    [InlineData("/download?folder=data&path=pod/b.txt")]
    [InlineData("/image?folder=data&path=x.png")]
    [InlineData("/compare?left=data&right=data")]
    public async Task Without_sign_in_leads_to_Authly(string address)
    {
        HttpResponseMessage response = await Client(role: null).GetAsync(address);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("https://auth.test/connect/authorize", response.Headers.Location!.ToString());
        Assert.Contains("code_challenge_method=S256", response.Headers.Location.Query);
    }

    [Theory]
    [InlineData("/browse?folder=data")]
    [InlineData("/download?folder=data&path=pod/b.txt")]
    public async Task Another_role_is_not_enough(string address)
    {
        HttpResponseMessage response = await Client(role: "user").GetAsync(address);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public void Does_not_start_without_sign_in_settings()
    {
        using WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("LocalOnly", "true");
            b.UseSetting("Folders:0:Name", "data");
            b.UseSetting("Folders:0:Path", _t["data"]);
        });

        Assert.Contains("Authly", Assert.ThrowsAny<Exception>(() => host.CreateClient()).ToString());
    }

    [Fact]
    public async Task Browses_views_and_downloads()
    {
        HttpClient client = Client("admin");

        string list = await client.GetStringAsync("/browse?folder=data");
        Assert.Contains("100% #1 &amp; ", list);
        Assert.Contains("path=100%25%20%231%20%26%20", list);

        string path = Uri.EscapeDataString("100% #1 & žluť.txt");
        string view = await client.GetStringAsync("/view?folder=data&path=" + path);
        Assert.Contains("&lt;script&gt;", view);
        Assert.DoesNotContain("<script>alert", view);

        HttpResponseMessage download = await client.GetAsync("/download?folder=data&path=" + path);
        Assert.Equal("obsah <script>alert(1)</script>", await download.Content.ReadAsStringAsync());
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("100% #1 & žluť.txt", download.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Contains("nosniff", download.Headers.GetValues("X-Content-Type-Options"));
    }

    [Fact]
    public async Task Downloads_a_range()
    {
        HttpRequestMessage request = new(HttpMethod.Get, "/download?folder=data&path=zl%C3%BD.svg") { Headers = { Range = new RangeHeaderValue(1, 3) } };

        HttpResponseMessage response = await Client("admin").SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal("svg", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/browse?folder=data&path=../mimo")]
    [InlineData("/browse?folder=data&path=%2e%2e%2fmimo")]
    [InlineData("/browse?folder=data&path=ven")]
    [InlineData("/browse?folder=jina")]
    [InlineData("/browse")]
    [InlineData("/view?folder=data&path=../mimo/tajn%C3%A9.txt")]
    [InlineData("/view?folder=data&path=ven/tajn%C3%A9.txt")]
    [InlineData("/download?folder=data&path=../mimo/tajn%C3%A9.txt")]
    [InlineData("/download?folder=data&path=ven/tajn%C3%A9.txt")]
    [InlineData("/download?folder=data")]
    [InlineData("/image?folder=data&path=zl%C3%BD.svg")]
    public async Task Outside_is_not_available(string address)
    {
        HttpResponseMessage response = await Client("admin").GetAsync(address);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        string page = await response.Content.ReadAsStringAsync();
        Assert.Contains("Není k dispozici", page);
        Assert.DoesNotContain("tajn", page);
    }

    [Fact]
    public async Task Compares_folders()
    {
        string page = await Client("admin").GetStringAsync("/compare?left=data&right=data/pod&content=true");

        Assert.Contains("jen vlevo", page);
        Assert.Contains("jen vpravo", page);
        Assert.DoesNotContain("tajn", page);
        Assert.Contains("není k dispozici", await Client("admin").GetStringAsync("/compare?left=data&right=data/ven"));
    }

    [Fact]
    public async Task Sign_out_needs_a_token()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Client("admin").PostAsync("/logout", null)).StatusCode);
    }

    [Theory]
    [InlineData("localhost", "127.0.0.1", HttpStatusCode.OK)]
    [InlineData("127.0.0.1", "127.0.0.1", HttpStatusCode.OK)]
    [InlineData("[::1]", "::1", HttpStatusCode.OK)]
    [InlineData("utok.example", "127.0.0.1", HttpStatusCode.Unauthorized)]
    [InlineData("localhost.utok.example", "127.0.0.1", HttpStatusCode.Unauthorized)]
    [InlineData("localhost", "192.0.2.1", HttpStatusCode.Unauthorized)]
    public async Task Development_without_sign_in_is_only_for_this_computer(string name, string from, HttpStatusCode expected)
    {
        using WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Development");
            b.UseSetting("LocalOnly", "true");
            b.UseSetting("Folders:0:Name", "data");
            b.UseSetting("Folders:0:Path", _t["data"]);
        });

        HttpContext context = await host.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(from);
            c.Request.Method = "GET";
            c.Request.Scheme = "http";
            c.Request.Host = new HostString(name, 5188);
            c.Request.Path = "/browse";
            c.Request.QueryString = new QueryString("?folder=data");
        });

        Assert.Equal((int)expected, context.Response.StatusCode);
    }

    private HttpClient Client(string? role)
    {
        WebApplicationFactory<Program> host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Folders:0:Name", "data");
            b.UseSetting("Folders:0:Path", _t["data"]);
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
