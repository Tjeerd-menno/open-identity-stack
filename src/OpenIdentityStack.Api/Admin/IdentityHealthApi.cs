using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Admin;

public sealed record IdentityCheck(string Id, string Title, string Status, string Detail);
public sealed record CredentialAlert(Guid ApplicationId, string ClientId, Guid CredentialId, string? Thumbprint, DateTimeOffset ExpiresAt);
public sealed record TemporaryGrant(Guid UserId, string Email, Guid RoleId, string Role, DateTimeOffset ExpiresAt);
public sealed record IdentityHealthReport(DateTimeOffset CheckedAt, IReadOnlyList<IdentityCheck> Checks, int TemporaryRoles,
    IReadOnlyList<CredentialAlert>? CredentialAlerts = null, IReadOnlyList<TemporaryGrant>? TemporaryGrants = null,
    int CredentialCount = 0, int ExpiredCredentialCount = 0, int ExpiringCredentialCount = 0);

internal static class IdentityHealthApi
{
    public static void MapIdentityHealthApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/admin/identity-health", ReadAsync)
            .RequireAuthorization(Permissions.System.ViewMetrics)
            .WithName("GetIdentityHealth").WithTags("Identity health")
            .Produces<IdentityHealthReport>().Produces(400).Produces(403);
    }

    private static async Task<IResult> ReadAsync(HttpResponse response, HealthCheckService readiness,
        IOptionsMonitor<OpenIddictServerOptions> server, IConfiguration configuration,
        IPermissionDiagnosticsReader diagnostics, ClaimsPrincipal user, AdministrativeRequestAuthorization authorization,
        OpenIdentityStackDbContext db, CancellationToken ct, int credentialPage = 1, int grantPage = 1,
        string? credentialStatus = null)
    {
        response.Headers.CacheControl = "no-store";
        const int pageSize = 20;
        if (credentialPage < 1 || grantPage < 1)
        {
            return Results.BadRequest("Page numbers must be positive.");
        }
        if (credentialStatus is not (null or "expired" or "expiring"))
        {
            return Results.BadRequest("Choose expired or expiring credentials.");
        }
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

        IReadOnlyList<string> permissions = await authorization.EvaluateAsync(user);
        bool Can(string permission) => permissions.Any(value => Permissions.Matches(value, permission));
        DateTimeOffset deadline = now.AddDays(30);
        IQueryable<ApplicationCredential> credentials = db.ApplicationCredentials.AsNoTracking()
            .Where(item => item.RevokedAt == null && item.ExpiresAt <= deadline);
        int expired = await credentials.CountAsync(item => item.ExpiresAt <= now, ct);
        int due = await credentials.CountAsync(item => item.ExpiresAt > now, ct);
        checks.Add(new("credentials", "Application credentials", expired + due > 0 ? "warning" : "healthy",
            $"{expired} expired and {due} expire within 30 days. Review rotation before retiring old credentials."));

        int issues = (await diagnostics.ListIssuesAsync(ct)).Issues.Count;
        checks.Add(new("permissions", "Role permission catalog", issues == 0 ? "healthy" : "warning",
            issues == 0 ? "No permission catalog issues found." : $"{issues} permission references need review. Check role grants against the active catalog."));
        IQueryable<RoleAssignment> assignments = db.RoleAssignments.AsNoTracking().Where(item => item.ExpiresAtUnixSeconds > now.ToUnixTimeSeconds());
        int temporary = await assignments.CountAsync(ct);
        List<CredentialAlert>? alerts = null;
        if (Can(Permissions.Applications.Read))
        {
            int count = expired + due;
            if (credentialStatus == "expired")
            {
                credentials = credentials.Where(item => item.ExpiresAt <= now);
                count = expired;
            }
            else if (credentialStatus == "expiring")
            {
                credentials = credentials.Where(item => item.ExpiresAt > now);
                count = due;
            }
            alerts = await (from credential in credentials
                            join app in db.Applications on credential.ApplicationId equals app.Id
                            orderby credential.ExpiresAt, credential.Id
                            select new CredentialAlert(app.Id.Value, app.ClientId, credential.Id, credential.Thumbprint, credential.ExpiresAt!.Value))
                .Skip(Math.Min(credentialPage - 1, (count - 1) / pageSize) * pageSize)
                .Take(pageSize).ToListAsync(ct);
        }

        List<TemporaryGrant>? grants = null;
        if (Can(Permissions.Users.Read) && Can(Permissions.Roles.Read))
        {
            grants = await (from assignment in assignments
                            join account in db.Users on assignment.UserId equals account.Id
                            join role in db.Roles on assignment.RoleId equals role.Id
                            orderby assignment.ExpiresAtUnixSeconds, account.Id, role.Id
                            select new TemporaryGrant(account.Id.Value, account.Email, role.Id.Value, role.DisplayName,
                                DateTimeOffset.FromUnixTimeSeconds(assignment.ExpiresAtUnixSeconds!.Value)))
                .Skip(Math.Min(grantPage - 1, (temporary - 1) / pageSize) * pageSize)
                .Take(pageSize).ToListAsync(ct);
        }

        return TypedResults.Ok(new IdentityHealthReport(now, checks, temporary, alerts, grants, expired + due, expired, due));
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
