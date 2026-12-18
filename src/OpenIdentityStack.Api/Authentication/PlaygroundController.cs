using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace OpenIdentityStack.Api.Authentication;

internal static class OidcPlayground
{
    public const string Scheme = "PlaygroundOidc";
    public const string ResultScheme = "PlaygroundResult";
    public const string Callback = "/playground/callback";
    public static readonly string[] OptionalScopes = ["profile", "email", "roles"];

    public static string ClientId(IConfiguration configuration) => configuration["Playground:ClientId"] ?? "ois-playground";

    public static Uri? Issuer(IConfiguration configuration) =>
        Uri.TryCreate(configuration["OpenIddict:Issuer"], UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? uri : null;

    public static void AddOidcPlayground(this IServiceCollection services, IConfiguration configuration)
    {
        Uri? issuer = Issuer(configuration);
        if (issuer is null) { return; }
        services.AddAuthentication().AddCookie(ResultScheme, options =>
        {
            options.Cookie.Name = "__Host-ois-playground";
            options.Cookie.Path = "/";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(2);
            options.SlidingExpiration = false;
        }).AddOpenIdConnect(Scheme, options =>
        {
            options.Authority = issuer.AbsoluteUri;
            options.ClientId = ClientId(configuration);
            options.CallbackPath = Callback;
            options.SignedOutCallbackPath = "/playground/signed-out";
            options.RemoteSignOutPath = "/playground/remote-signout";
            options.SignInScheme = ResultScheme;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.FormPost;
            options.UsePkce = true;
            options.SaveTokens = false;
            options.MapInboundClaims = false;
            options.Events.OnTokenResponseReceived = context =>
            {
                context.Properties!.Items["granted"] = context.TokenEndpointResponse.Scope ?? context.Properties.Items["requested"];
                context.Properties.Items["expires"] = context.TokenEndpointResponse.ExpiresIn;
                context.Properties.Items["type"] = context.TokenEndpointResponse.TokenType;
                return Task.CompletedTask;
            };
            options.Events.OnTicketReceived = context =>
            {
                // Never turn playground claims into an application or administrator session.
                Claim[] claims = context.Principal!.Claims.Where(static claim =>
                    claim.Type is "iss" or "sub" or "aud" or "iat" or "exp" or "auth_time" or "name" or "email" or "role" or "amr")
                    .Take(40).ToArray();
                context.Principal = new ClaimsPrincipal(new ClaimsIdentity(claims, ResultScheme));
                context.Properties!.IsPersistent = false;
                context.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(2);
                return Task.CompletedTask;
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.Redirect("/playground?failed=true");
                return Task.CompletedTask;
            };
        });
    }
}

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PlaygroundController(IConfiguration configuration) : Controller
{
    private Uri? ActiveIssuer()
    {
        Uri? issuer = OidcPlayground.Issuer(configuration);
        return issuer is not null && this.Request.IsHttps &&
            string.Equals(this.Request.Host.Value, issuer.Authority, StringComparison.OrdinalIgnoreCase) ? issuer : null;
    }

    [HttpGet("~/playground")]
    public async Task<IActionResult> Index(bool failed = false)
    {
        Uri? issuer = this.ActiveIssuer();
        AuthenticationTicket? ticket = null;
        if (issuer is not null)
        {
            ticket = (await this.HttpContext.AuthenticateAsync(OidcPlayground.ResultScheme)).Ticket;
            if (ticket is not null) { await this.HttpContext.SignOutAsync(OidcPlayground.ResultScheme); }
        }

        return this.View(new PlaygroundView(issuer, OidcPlayground.ClientId(configuration), failed, ticket));
    }

    [HttpPost("~/playground")]
    [ValidateAntiForgeryToken, EnableRateLimiting("InteractiveLogin")]
    public IActionResult Start([FromForm] string[] scopes, [FromForm] bool fresh)
    {
        if (this.ActiveIssuer() is null || scopes.Any(scope => !OidcPlayground.OptionalScopes.Contains(scope, StringComparer.Ordinal)))
        {
            return this.BadRequest();
        }

        string[] requested = ["openid", .. scopes.Distinct(StringComparer.Ordinal)];
        var properties = new OpenIdConnectChallengeProperties { RedirectUri = "/playground", Scope = requested };
        if (fresh) { properties.Prompt = "login"; }
        properties.Items["requested"] = string.Join(' ', requested);
        return this.Challenge(properties, OidcPlayground.Scheme);
    }
}

public sealed record PlaygroundView(Uri? Issuer, string ClientId, bool Failed, AuthenticationTicket? Ticket);
