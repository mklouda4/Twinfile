using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Twinfile.Web.Auth;

public sealed class AuthlyOptions
{
    /// <summary>Přesně včetně koncového lomítka, např. https://auth.example.cz/.</summary>
    public string Authority { get; set; } = "";

    public string ClientId { get; set; } = "";

    /// <summary>Jen z proměnné prostředí nebo user-secrets, nikdy v souboru v repozitáři.</summary>
    public string ClientSecret { get; set; } = "";

    /// <summary>Role, kterou musí uživatel v Authly mít.</summary>
    public string Role { get; set; } = "admin";
}

public static class WebAuth
{
    /// <summary>
    /// Bez nastaveného přihlášení se aplikace nespustí. Výjimka je jen pro vývoj: Development + LocalOnly=true
    /// pustí dovnitř bez přihlášení, ale výhradně z téhož počítače.
    /// </summary>
    public static bool IsLocalOnly(this WebApplicationBuilder builder) =>
        builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("LocalOnly");

    public static void AddWebAuth(this WebApplicationBuilder builder)
    {
        AuthlyOptions authly = builder.Configuration.GetSection("Authly").Get<AuthlyOptions>() ?? new AuthlyOptions();
        if (builder.IsLocalOnly())
        {
            builder.Services.AddSingleton(new LocalKey(builder.Configuration["LocalKey"], builder.Configuration["LocalHost"]));
            builder.Services.AddAuthentication(LocalOnlyHandler.Scheme)
                .AddScheme<AuthenticationSchemeOptions, LocalOnlyHandler>(LocalOnlyHandler.Scheme, null);
        }
        else
        {
            if (authly.Authority == "" || authly.ClientId == "" || authly.ClientSecret == "" || authly.Role == "")
            {
                throw new InvalidOperationException("Chybí nastavení přihlášení: Authly:Authority, Authly:ClientId, Authly:ClientSecret a Authly:Role.");
            }
            AddAuthly(builder.Services, authly);
        }

        AuthorizationPolicy policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(c => c.User.HasClaim("roles", authly.Role) || c.User.HasClaim("role", authly.Role))
            .Build();
        builder.Services.AddAuthorizationBuilder().SetDefaultPolicy(policy).SetFallbackPolicy(policy);
        builder.Services.AddCascadingAuthenticationState();
    }

    private static void AddAuthly(IServiceCollection services, AuthlyOptions authly)
    {
        services.AddAuthentication(o =>
        {
            o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            o.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        }).AddCookie(o =>
        {
            o.Cookie.Name = "__Host-Twinfile";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            // Role se čte jen při přihlášení, proto se platnost sama neprodlužuje.
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = false;
            o.AccessDeniedPath = "/denied";
        }).AddOpenIdConnect(o =>
        {
            o.Authority = authly.Authority;
            o.ClientId = authly.ClientId;
            o.ClientSecret = authly.ClientSecret;
            o.ResponseType = "code";
            o.ResponseMode = "query";
            o.UsePkce = true;
            o.SaveTokens = false;
            o.MapInboundClaims = false;
            o.TokenValidationParameters.NameClaimType = "name";
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("profile");
            o.CorrelationCookie.SameSite = SameSiteMode.Lax;
            o.NonceCookie.SameSite = SameSiteMode.Lax;
            o.Events.OnRedirectToIdentityProvider = context =>
            {
                // Skript stránky se na přihlášení přesměrovat nedá, potřebuje poznat, že vypršelo.
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.HandleResponse();
                }
                return Task.CompletedTask;
            };
            o.Events.OnRemoteFailure = context =>
            {
                context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Twinfile.Web.Auth")
                    .LogWarning(context.Failure, "Přihlášení přes Authly se nepovedlo");
                context.Response.Redirect("/denied");
                context.HandleResponse();
                return Task.CompletedTask;
            };
        });
    }
}

/// <summary>
/// Klíč k místnímu webu. Na localhost se dostane každý, kdo je na počítači přihlášený, i přes vzdálenou
/// plochu; klíč ale zná jen ten, kdo web spustil.
/// </summary>
/// <param name="host">
/// Vlastní jméno webu, třeba „twinfile-a1b2.localhost“. Cookie se posílá na všechny porty téhož jména, takže na
/// „localhost“ by ji dostal i cizí program na jiném portu. Když je jméno zadané, jiné neplatí.
/// </param>
public sealed class LocalKey(string? value, string? host = null)
{
    private readonly string? _host = string.IsNullOrEmpty(host) || host.EndsWith(".localhost", StringComparison.Ordinal)
        ? host : throw new InvalidOperationException("LocalHost musí končit na .localhost.");

    public string Value { get; } = value is { Length: >= 32 } ? value : Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Hodnota cookie, platí do ukončení webu. Klíč může být stálý, a kdyby byl v cookie on sám, zachytil by ho
    /// program, který obsadí port, když web zrovna neběží.
    /// </summary>
    public string Session { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // Cookie se mezi porty téhož jména sdílejí, proto je port ve jméně.
    private static string CookieName(HttpContext context) => "Twinfile-" + context.Request.Host.Port;

    // Cizí stránka v prohlížeči může své jméno přesměrovat na 127.0.0.1; adresa pak sedí, jméno serveru ale ne.
    public bool IsThisComputer(HttpContext context)
    {
        string name = context.Request.Host.Host;
        return context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address)
            && (string.IsNullOrEmpty(_host) ? name is "localhost" or "127.0.0.1" or "[::1]" : name.Equals(_host, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Same(string? given, string expected) =>
        given != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    public bool IsValid(string? key) => Same(key, Value);

    public bool IsSignedIn(HttpContext context) => Same(context.Request.Cookies[CookieName(context)], Session);

    /// <summary>
    /// Otevření s klíčem v adrese přihlásí prohlížeč do ukončení webu. Cookie přežije i zavření prohlížeče, jinak by
    /// se nainstalovaná aplikace po každém zavření nedostala dovnitř.
    /// </summary>
    public IResult Open(HttpContext context, string? key)
    {
        if (!IsThisComputer(context) || !IsValid(key))
        {
            return Results.Text(LocalOnlyHandler.Help, "text/plain; charset=utf-8", statusCode: StatusCodes.Status401Unauthorized);
        }
        context.Response.Cookies.Append(CookieName(context), Session, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, IsEssential = true, MaxAge = TimeSpan.FromDays(30) });
        return Results.LocalRedirect("/explorer");
    }
}

/// <summary>Místní režim bez přihlášení, jen z téhož počítače a s klíčem.</summary>
internal sealed class LocalOnlyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration, LocalKey key)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "LocalOnly";

    public const string Help = "Otevři web zástupcem Twinfile Web, nebo adresou s klíčem, kterou vypsal web.ps1.";

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.ContentType = "text/plain; charset=utf-8";
        await Response.WriteAsync(Help);
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!key.IsThisComputer(Context) || !key.IsSignedIn(Context))
        {
            return Task.FromResult(AuthenticateResult.Fail("Bez přihlášení jen z téhož počítače a s klíčem."));
        }
        ClaimsIdentity identity = new([new Claim("name", "Vývoj"), new Claim("role", configuration["Authly:Role"] ?? "admin")], Scheme, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}
