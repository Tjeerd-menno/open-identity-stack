using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Admin;

public sealed record IdentityCheck(string Id, string Title, string Status, string Detail);
public sealed record IdentityHealthReport(DateTimeOffset CheckedAt, IReadOnlyList<IdentityCheck> Checks, int TemporaryRoles);

internal static class IdentityHealthApi
{
    public static void MapIdentityHealthApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/admin/identity-health", ReadAsync)
            .RequireAuthorization(Permissions.System.ViewMetrics)
            .WithName("GetIdentityHealth").WithTags("Identity health")
            .Produces<IdentityHealthReport>().Produces(403);
    }

    private static async Task<IResult> ReadAsync(HttpResponse response, HealthCheckService readiness,
        IOptionsMonitor<OpenIddictServerOptions> server, IConfiguration configuration,
        IPermissionDiagnosticsReader diagnostics,
        OpenIdentityStackDbContext db, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var checks = new List<IdentityCheck>();
        HealthReport health = await readiness.CheckHealthAsync(ct);
        checks.Add(new("readiness", "Service readiness", health.Status switch
        {
            HealthStatus.Healthy => "healthy",
            HealthStatus.Degraded => "warning",
            _ => "critical"
        }, $"{health.Entries.Count} checks ran. {health.Entries.Count(entry => entry.Value.Status != HealthStatus.Healthy)} need attention."));

        bool secureIssuer = Uri.TryCreate(configuration["OpenIddict:Issuer"], UriKind.Absolute, out Uri? issuer)
            && issuer.Scheme == Uri.UriSchemeHttps;
        checks.Add(new("issuer", "Issuer configuration", secureIssuer ? "healthy" : "warning",
            secureIssuer ? "An HTTPS issuer is configured." : "Set OpenIddict__Issuer to a stable public HTTPS URL."));
        checks.Add(CheckKeys("signing", "Token signing", server.CurrentValue.SigningCredentials.Select(item => item.Key), now));
        checks.Add(CheckKeys("encryption", "Token encryption", server.CurrentValue.EncryptionCredentials.Select(item => item.Key), now));

        string? provider = await db.AuthenticationSettings.AsNoTracking().Select(item => item.DefaultProviderId).FirstOrDefaultAsync(ct);
        bool local = provider is null or AuthenticationSettings.LocalProviderId;
        bool available = local ||
            (Guid.TryParse(provider, out Guid providerId) &&
                await db.UpstreamProviders.AnyAsync(item => item.Id == new UpstreamProviderId(providerId) &&
                    item.Status == ProviderStatus.Active, ct));
        checks.Add(new("provider", "Default sign-in method", available ? "healthy" : "critical",
            available ? (local ? "Local sign-in is the default." : "The default upstream provider is enabled.")
                : "Review authentication settings and select an enabled sign-in provider."));

        List<DateTimeOffset?> expirations = await db.ApplicationCredentials.AsNoTracking()
            .Where(item => item.RevokedAt == null && item.ExpiresAt != null)
            .Select(item => item.ExpiresAt).ToListAsync(ct);
        int expired = expirations.Count(end => end <= now);
        int due = expirations.Count(end => end > now && end <= now.AddDays(30));
        checks.Add(new("credentials", "Application credentials", expired + due > 0 ? "warning" : "healthy",
            $"{expired} expired and {due} expire within 30 days. Review rotation before retiring old credentials."));

        int issues = (await diagnostics.ListIssuesAsync(ct)).Issues.Count;
        checks.Add(new("permissions", "Role permission catalog", issues == 0 ? "healthy" : "warning",
            issues == 0 ? "No permission catalog issues found." : $"{issues} permission references need review. Check role grants against the active catalog."));
        int temporary = await db.RoleAssignments.CountAsync(item => item.ExpiresAtUnixSeconds != null, ct);
        return TypedResults.Ok(new IdentityHealthReport(now, checks, temporary));
    }

    private static IdentityCheck CheckKeys(string id, string title, IEnumerable<SecurityKey> keys, DateTimeOffset now)
    {
        SecurityKey[] configured = keys.ToArray();
        if (configured.Length == 0) { return new(id, title, "critical", "No key configured."); }
        X509Certificate2[] certificates = configured.OfType<X509SecurityKey>().Select(item => item.Certificate).ToArray();
        if (certificates.Length == 0) { return new(id, title, "warning", "No X.509 certificate available for expiry monitoring."); }
        DateTimeOffset? end = certificates.Where(cert => cert.NotBefore.ToUniversalTime() <= now && cert.NotAfter.ToUniversalTime() > now)
            .Select(cert => (DateTimeOffset?)cert.NotAfter.ToUniversalTime()).Min();
        if (end is null) { return new(id, title, "critical", "No currently valid certificate. Review certificate deployment."); }
        return new(id, title, end <= now.AddDays(30) ? "warning" : "healthy",
            $"Next certificate expiry {end:yyyy-MM-dd HH:mm} UTC. {(end <= now.AddDays(30) ? "Verify rotation." : string.Empty)}".TrimEnd());
    }
}
