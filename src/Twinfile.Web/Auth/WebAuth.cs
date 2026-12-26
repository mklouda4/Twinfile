using System.Net;
using System.Security.Claims;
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
    public static void AddWebAuth(this WebApplicationBuilder builder)
    {
        AuthlyOptions authly = builder.Configuration.GetSection("Authly").Get<AuthlyOptions>() ?? new AuthlyOptions();
        if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("LocalOnly"))
        {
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

/// <summary>Vývoj bez přihlášení, jen z téhož počítače.</summary>
internal sealed class LocalOnlyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "LocalOnly";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))
        {
            return Task.FromResult(AuthenticateResult.Fail("Bez přihlášení jen z téhož počítače."));
        }
        // Cizí stránka v prohlížeči může své jméno přesměrovat na 127.0.0.1; adresa pak sedí, jméno serveru ale ne.
        if (Request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]"))
        {
            return Task.FromResult(AuthenticateResult.Fail("Bez přihlášení jen přes localhost."));
        }
        ClaimsIdentity identity = new([new Claim("name", "Vývoj"), new Claim("role", configuration["Authly:Role"] ?? "admin")], Scheme, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}
