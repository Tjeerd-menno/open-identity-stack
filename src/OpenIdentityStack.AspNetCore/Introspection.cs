using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace OpenIdentityStack.AspNetCore;

public sealed class ResourceOptions
{
    public required Uri Issuer { get; init; }
    public required string Audience { get; init; }
    public required string ClientId { get; init; }
    public required string ClientSecret { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan CacheLifetime { get; init; }

    internal void Validate()
    {
        if (Issuer is not { IsAbsoluteUri: true, Scheme: "https", UserInfo: "", Fragment: "", Query: "" }
            || !Issuer.AbsoluteUri.EndsWith('/') || !Uri.TryCreate(Audience, UriKind.Absolute, out Uri? resource)
            || resource.Fragment.Length != 0 || string.IsNullOrWhiteSpace(ClientId) || string.IsNullOrWhiteSpace(ClientSecret)
            || Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromMinutes(1)
            || CacheLifetime < TimeSpan.Zero || CacheLifetime > TimeSpan.FromMinutes(5))
        {
            throw new ArgumentException("Invalid issuer base URI, resource, credentials, timeout or cache lifetime.");
        }
    }
}

public static partial class ResourceExtensions
{
    public const string Scheme = "OpenIdentityStack";

    public static IServiceCollection AddOpenIdentityStack(this IServiceCollection services, ResourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        services.AddSingleton(options);
        services.AddHttpClient(Scheme, client =>
        {
            client.Timeout = options.Timeout;
            client.MaxResponseContentBufferSize = 256 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(static () => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
          .RemoveAllLoggers();
        services.AddMetrics();
        services.AddSingleton<Introspection>();
        services.AddHealthChecks().AddCheck<Introspection>("ois-introspection");
        services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, BearerHandler>(Scheme, null);
        services.AddAuthorization();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, AccessHandler>();
        return services;
    }
}

internal sealed class BearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, Introspection introspection)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out AuthenticationHeaderValue? header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(header.Parameter))
        {
            return AuthenticateResult.NoResult();
        }
        ResourceIdentity? identity = await introspection.ValidateAsync(header.Parameter, TimeProvider.GetUtcNow(), Context.RequestAborted);
        return identity is null ? AuthenticateResult.Fail("Bearer authentication failed.")
            : AuthenticateResult.Success(new AuthenticationTicket(new System.Security.Claims.ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}

internal sealed class Introspection(ResourceOptions options, IHttpClientFactory clients, IMeterFactory meters)
    : IHealthCheck, IDisposable
{
    // One instance per immutable API registration. Never share decisions between service providers.
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 1024 });
    private readonly Histogram<double> latency = meters.Create("OpenIdentityStack.AspNetCore")
        .CreateHistogram<double>("ois.introspection.duration", "s");
    private volatile string outcome = "unknown";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(outcome switch
        {
            "active" or "inactive" => HealthCheckResult.Healthy(),
            "unknown" => HealthCheckResult.Degraded("No introspection response yet."),
            _ => HealthCheckResult.Unhealthy(outcome)
        });

    public async Task<ResourceIdentity?> ValidateAsync(string token, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string? key = options.CacheLifetime > TimeSpan.Zero ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))) : null;
        if (key is not null && cache.TryGetValue(key, out Result? cached) && cached is not null && cached.Valid(options, now))
        {
            return cached.Identity(options);
        }

        long started = Stopwatch.GetTimestamp();
        string status = "unavailable";
        try
        {
            using HttpClient client = clients.CreateClient(ResourceExtensions.Scheme);
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = options.ClientId, ["client_secret"] = options.ClientSecret,
                ["token"] = token, ["token_type_hint"] = "access_token"
            });
            using HttpResponseMessage response = await client.PostAsync(new Uri(options.Issuer, "connect/introspect"), form, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { status = "credentials_rejected"; }
                return null;
            }
            status = "invalid_response";
            Result? result = await response.Content.ReadFromJsonAsync<Result>(cancellationToken);
            if (result?.Active == false) { status = "inactive"; }
            if (result is null || !result.Valid(options, now + Stopwatch.GetElapsedTime(started))) { return null; }

            status = "active";
            if (key is not null)
            {
                var expiry = DateTimeOffset.FromUnixTimeSeconds(result.Exp);
                cache.Set(key, result, new MemoryCacheEntryOptions
                {
                    Size = 1, AbsoluteExpiration = expiry < now + options.CacheLifetime ? expiry : now + options.CacheLifetime
                });
            }
            return result.Identity(options);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                outcome = status;
                latency.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("outcome", status));
            }
        }
    }

    public void Dispose() => cache.Dispose();

    private sealed record Result(bool? Active, string? Iss, string? Sub, JsonElement Aud, long Exp, long? Nbf, long? Iat,
        [property: JsonPropertyName("ois.actor_type")] string? Actor, string[]? Permissions,
        [property: JsonPropertyName("token_usage")] string? Usage, [property: JsonPropertyName("token_type")] string? TokenType)
    {
        public bool Valid(ResourceOptions resource, DateTimeOffset now) =>
            Active == true && Iss == resource.Issuer.AbsoluteUri && !string.IsNullOrWhiteSpace(Sub)
            && (Aud.ValueKind == JsonValueKind.String && Aud.ValueEquals(resource.Audience)
                || Aud.ValueKind == JsonValueKind.Array && Aud.GetArrayLength() == 1
                && Aud[0].ValueKind == JsonValueKind.String && Aud[0].ValueEquals(resource.Audience))
            && Exp > now.ToUnixTimeSeconds() && Exp <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            && (Nbf is null || Nbf <= now.ToUnixTimeSeconds()) && (Iat is null || Iat <= now.ToUnixTimeSeconds())
            && Usage is null or "access_token" && string.Equals(TokenType, "Bearer", StringComparison.OrdinalIgnoreCase)
            && Actor is "user" or "application" && Permissions is not null && !Permissions.Any(string.IsNullOrWhiteSpace);

        public ResourceIdentity Identity(ResourceOptions resource) =>
            new(resource.Issuer.AbsoluteUri, resource.Audience, Sub!, Actor == "user" ? ActorType.User : ActorType.Workload, Permissions!);
    }
}
