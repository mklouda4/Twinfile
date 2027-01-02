using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Twinfile.Web.Auth;
using Twinfile.Web.Components;
using Twinfile.Web.Explorer;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
builder.AddWebAuth();
// Správce celého počítače jen v místním režimu; na serveru vidí jen přidané servery.
bool local = builder.IsLocalOnly();
if (local)
{
    builder.Services.AddSingleton<Places, LocalPlaces>();
    builder.Services.AddSingleton(new Passwords());
}
else
{
    builder.Services.AddSingleton<Places, ServerPlaces>();
    builder.Services.AddSingleton(s => new Passwords(s.GetRequiredService<IDataProtectionProvider>()));
}
builder.Services.AddSingleton(s => new Sidebar(s.GetRequiredService<IConfiguration>(), s.GetRequiredService<Passwords>(), shared: !local));
builder.Services.AddSingleton<Servers>();
builder.Services.AddSingleton<Jobs>();
builder.Services.AddSingleton<Comparisons>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddRazorComponents();
// Čeština v HTML přímo, ne jako &#x…; entity.
builder.Services.AddSingleton(HtmlEncoder.Create(UnicodeRanges.All));

// Klíče k přihlašovací cookie musí přežít nový kontejner.
var protection = builder.Services.AddDataProtection().SetApplicationName("Twinfile.Web");
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keys)
{
    protection.PersistKeysToFileSystem(new DirectoryInfo(keys));
}

// Bez výslovně uvedené sítě proxy se hlavičkám X-Forwarded-* věří jen z téhož počítače.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (string network in builder.Configuration.GetSection("Proxy:Networks").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

var app = builder.Build();
if (local)
{
    ShellApi.ForgetOwnEnvironment();
}
_ = app.Services.GetRequiredService<Places>(); // chybné nastavení má zastavit start, ne až první stránku

if (!local)
{
    app.UseForwardedHeaders();
}
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
    app.UseHsts();
}
app.Use((context, next) =>
{
    IHeaderDictionary headers = context.Response.Headers;
    headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; "
        + "connect-src 'self'; manifest-src 'self'; form-action 'self'; base-uri 'self'; frame-ancestors 'none'";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer"; // v adrese je cesta k souboru
    headers["Cross-Origin-Resource-Policy"] = "same-origin";
    return next();
});
// Blazor při stavu 404 pošle prázdnou odpověď, obsah doplní až tato stránka.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.Use((context, next) =>
{
    // Chybu rozhraní nesmí nahradit stránka „nenalezeno“, skript z ní čte stav.
    if (context.Request.Path.StartsWithSegments("/api") && context.Features.Get<IStatusCodePagesFeature>() is { } pages)
    {
        pages.Enabled = false;
    }
    return next();
});
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.Use((context, next) =>
{
    if (context.Request.Path == "/explorer" && local)
    {
        // Místní režim má jediného uživatele, takže jazyk smí platit pro celý program.
        Twinfile.Core.Localization.L.Use(context.Request.Cookies[ExplorerApi.LanguageCookie] ?? "cs");
    }
    return next();
});

app.MapStaticAssets().AllowAnonymous();
app.MapGet("/health", () => "ok").AllowAnonymous();

app.MapGet("/", () => Results.LocalRedirect("/explorer"));

app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context))
    {
        return Results.BadRequest();
    }
    if (await context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync(CookieAuthenticationDefaults.AuthenticationScheme) != null)
    {
        await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
    return Results.LocalRedirect("/signed-out");
}).AllowAnonymous();

if (local)
{
    app.MapGet("/open", (string? key, LocalKey expected, HttpContext context) => expected.Open(context, key)).AllowAnonymous();
}
app.MapExplorer(shared: !local);

app.MapRazorComponents<App>();

await app.RunAsync();

public partial class Program;
