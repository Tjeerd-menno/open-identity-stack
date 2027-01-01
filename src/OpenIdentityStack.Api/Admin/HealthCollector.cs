using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography.X509Certificates;
using OpenIdentityStack.Domain.Common;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Server;
using OpenIdentityStack.Api.Provisioning;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Admin;

internal sealed partial class HealthWorker(IServiceScopeFactory scopes, ILogger<HealthWorker> logger) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Health evaluation unavailable for {Category}. Retrying next cycle.")]
    private partial void Unavailable(string category);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            foreach (string category in HealthFindings.Visibility.Keys)
            {
                try
                {
                    await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<HealthCollector>().RunAsync(category, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception) { Unavailable(category); }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed class HealthCollector(OpenIdentityStackDbContext db, HealthFindings findings, IConfiguration config,
    HealthCheckService readiness, IOptionsMonitor<OpenIddictServerOptions> server, IPermissionDiagnosticsReader diagnostics)
{
    public Task RunAsync(string category, CancellationToken ct) =>
        category == "credentials" ? findings.CredentialsAsync(ct)
            : findings.EvaluateAsync(category, (now, token) => CollectAsync(category, now, token), ct);

    private async Task<List<HealthSignal>> CollectAsync(string category, DateTimeOffset now, CancellationToken ct)
    {
        var signals = new List<HealthSignal>();
        switch (category)
        {
            case "readiness":
                HealthReport health = await readiness.CheckHealthAsync(ct);
                if (health.Status != HealthStatus.Healthy)
                {
                    signals.Add(new("service", health.Status == HealthStatus.Degraded ? "warning" : "critical", health.Status.ToString()));
                }
                break;
            case "issuer":
                if (!Uri.TryCreate(config["OpenIddict:Issuer"], UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                { signals.Add(new("https", "warning", "configuration")); }
                void Inspect(string purpose, IEnumerable<SecurityKey> keys)
                {
                    SecurityKey[] configured = keys.ToArray();
                    X509Certificate2[] certificates = configured.OfType<X509SecurityKey>().Select(k => k.Certificate).DistinctBy(c => c.Thumbprint).ToArray();
                    if (certificates.Length == 0)
                    {
                        signals.Add(new(purpose, configured.Length == 0 ? "critical" : "warning", configured.Length == 0 ? "missing" : "unmonitored"));
                    }
                    else if (!certificates.Any(c => c.NotBefore.ToUniversalTime() <= now && c.NotAfter.ToUniversalTime() > now))
                    { signals.Add(new(purpose, "critical", "invalid")); }
                    foreach (X509Certificate2 cert in certificates)
                    {
                        if (HealthFindings.Expiry($"{purpose}/{cert.Thumbprint}", cert.NotAfter.ToUniversalTime(), now) is { } warning) { signals.Add(warning); }
                    }
                }
                Inspect("signing", server.CurrentValue.SigningCredentials.Select(k => k.Key));
                Inspect("encryption", server.CurrentValue.EncryptionCredentials.Select(k => k.Key));
                break;
            case "owners":
                var owners = await db.RegisteredApplications.Where(a => a.Status == ApplicationLifecycleStatus.Active)
                    .Select(a => new { a.Id, a.OwnerType, a.OwnerId }).ToListAsync(ct);
                IQueryable<User> eligible = db.Users.Where(u => u.Status == UserStatus.Active && !u.RequiresPasswordChange);
                foreach (var owner in owners)
                {
                    bool found = Guid.TryParse(owner.OwnerId, out Guid id) && (owner.OwnerType == OwnerType.User
                        ? await eligible.AnyAsync(u => u.Id == new UserId(id), ct)
                        : owner.OwnerType == OwnerType.Group && await db.Set<GroupMembership>().AnyAsync(m =>
                            m.GroupId == new GroupId(id) && eligible.Any(u => u.Id == m.UserId), ct));
                    if (!found) { signals.Add(new(owner.Id.Value.ToString(), "warning", "unowned")); }
                }
                break;
            case "providers":
                string? provider = await db.AuthenticationSettings.Select(s => s.DefaultProviderId).FirstOrDefaultAsync(ct);
                if (provider is not (null or AuthenticationSettings.LocalProviderId) && (!Guid.TryParse(provider, out Guid providerId) ||
                    !await db.UpstreamProviders.AnyAsync(p => p.Id == new UpstreamProviderId(providerId) && p.Status == ProviderStatus.Active, ct)))
                { signals.Add(new("default", "critical", "unavailable")); }
                break;
            case "directory":
                foreach (DirectorySource source in DirectorySource.Read(config))
                {
                    if (source.ExpectedIntervalMinutes is not int minutes) { continue; }
                    DateTimeOffset since = now.AddMinutes(-minutes);
                    if (!await db.ProvisioningEvents.AnyAsync(e => e.Source == source.Id && e.Status >= 200 && e.Status < 300 &&
                        !e.Operation.StartsWith("Apply ") && !e.Operation.EndsWith(" Discovery") &&
                        e.Timestamp >= since && e.Timestamp <= now, ct))
                    { signals.Add(new(source.Id, "warning", "late")); }
                }
                break;
            case "reviews":
                long due = now.ToUnixTimeSeconds();
                foreach (Guid id in await db.AccessReviews.Where(r => r.State == "open" && r.DueAt <= due).Select(r => r.Id).ToListAsync(ct))
                { signals.Add(new(id.ToString(), "warning", "overdue")); }
                break;
            case "mail":
                if (await findings.DeliveryFailedAsync(ct)) { signals.Add(new("relay", "critical", "failed")); }
                break;
            case "permissions":
                if ((await diagnostics.ListIssuesAsync(ct)).Issues.Count != 0) { signals.Add(new("catalog", "warning", "unresolved")); }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(category));
        }
        return signals;
    }
}
