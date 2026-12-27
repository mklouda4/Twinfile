using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Net.Http.Headers;
using Twinfile.Core.FileSystems;
using Twinfile.Web.Auth;
using Twinfile.Web.Components;
using Twinfile.Web.Explorer;
using Twinfile.Web.Files;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
builder.AddWebAuth();
// Správce celého počítače jen v místním režimu; na serveru zůstává čtení vyjmenovaných složek.
bool local = builder.IsLocalOnly();
if (local)
{
    builder.Services.AddSingleton<Sidebar>();
    builder.Services.AddSingleton<Servers>();
    builder.Services.AddSingleton<Places>();
    builder.Services.AddSingleton<Jobs>();
    builder.Services.AddSingleton<Comparisons>();
    builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
}
builder.Services.AddSingleton(services => new SharedFolders(services.GetRequiredService<IConfiguration>(), allowEmpty: local));
builder.Services.AddSingleton<CompareLimit>();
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
_ = app.Services.GetRequiredService<SharedFolders>(); // chybné nastavení má zastavit start, ne až první stránku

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
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
if (local)
{
    // Stránky nad vyjmenovanými složkami tu nemají co ukázat.
    app.Use((context, next) =>
    {
        if (context.Request.Path == "/")
        {
            context.Response.Redirect("/explorer");
            return Task.CompletedTask;
        }
        if (context.Request.Path == "/explorer")
        {
            // Místní režim má jediného uživatele, takže jazyk smí platit pro celý program.
            Twinfile.Core.Localization.L.Use(context.Request.Cookies[ExplorerApi.LanguageCookie] ?? "cs");
        }
        return next();
    });
}
else
{
    app.Use((context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/explorer"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        return next();
    });
}

app.MapStaticAssets().AllowAnonymous();
app.MapGet("/health", () => "ok").AllowAnonymous();

app.MapGet("/download", async (string folder, string? path, SharedFolders folders, HttpContext context, ILogger<Program> log) =>
{
    try
    {
        SharedFolder shared = folders.Get(folder);
        Stream stream = await shared.OpenReadAsync(path ?? "", context.RequestAborted);
        log.LogInformation("Stažení {Folder}/{Path}, uživatel {User}", folder, path, context.User.Identity?.Name);
        FileEntry? entry = await shared.FindAsync(path ?? "", context.RequestAborted);
        return Results.File(stream, "application/octet-stream", Path.GetFileName(path), entry?.ModifiedUtc, enableRangeProcessing: true);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Results.NotFound();
    }
});

app.MapGet("/image", async (string folder, string? path, SharedFolders folders, HttpContext context) =>
{
    if (Preview.ImageType(path ?? "") is not { } type)
    {
        return Results.NotFound();
    }
    try
    {
        Stream stream = await folders.Get(folder).OpenReadAsync(path!, context.RequestAborted);
        context.Response.Headers[HeaderNames.CacheControl] = "private, no-cache";
        return Results.File(stream, type);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Results.NotFound();
    }
});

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
    app.MapExplorer();
}

app.MapRazorComponents<App>();

await app.RunAsync();

/// <summary>Porovnání čte celé stromy, takže jich smí běžet jen pár najednou.</summary>
public sealed class CompareLimit
{
    public SemaphoreSlim Slots { get; } = new(2);
}

public partial class Program;
