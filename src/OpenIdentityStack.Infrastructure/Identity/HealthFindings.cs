using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Resources;

namespace OpenIdentityStack.Infrastructure.Identity;

public sealed record HealthSignal(string Target, string Severity, string Threshold);
public sealed record HealthDelivery(Guid FindingId, string Notice, string Status, int Failures);

public sealed class HealthFindings(OpenIdentityStackDbContext db, IDateTimeProvider clock, IAccessMailSettings settings)
{
    public static readonly Dictionary<string, string[]> Visibility = new(StringComparer.Ordinal)
    {
        ["credentials"] = [Permissions.Applications.Read],
        ["owners"] = [Permissions.ApplicationPermissions.Read],
        ["providers"] = [Permissions.Providers.Read],
        ["directory"] = [Permissions.Users.Read, Permissions.Groups.Read, Permissions.Roles.Read, Permissions.AuditLogs.Read],
        ["reviews"] = [.. AccessReviewService.Reads, Permissions.Roles.Assign, Permissions.AuditLogs.Read],
        ["mail"] = [Permissions.System.ManageSettings],
        ["permissions"] = [Permissions.ApplicationPermissions.Read, Permissions.Roles.Read],
        ["issuer"] = [],
        ["readiness"] = []
    };

    public static HealthSignal? Expiry(string target, DateTimeOffset expires, DateTimeOffset now)
    {
        if (expires <= now) { return new(target, "critical", "expired"); }
        if (expires <= now.AddDays(7)) { return new(target, "critical", "7d"); }
        if (expires <= now.AddDays(14)) { return new(target, "warning", "14d"); }
        return expires <= now.AddDays(30) ? new(target, "warning", "30d") : null;
    }

    public Task CredentialsAsync(CancellationToken ct) => EvaluateAsync("credentials", async (now, token) =>
    {
        DateTimeOffset deadline = now.AddDays(30);
        var credentials = await (from item in db.ApplicationCredentials
            join app in db.Applications on item.ApplicationId equals app.Id
            where app.Status == ApplicationStatus.Active && item.RevokedAt == null && item.ExpiresAt <= deadline
            select new { app.Id, Credential = item.Id, Expires = item.ExpiresAt!.Value }).ToListAsync(token);
        return credentials.Select(c => Expiry($"{c.Id.Value}/{c.Credential}", c.Expires, now)!).ToList();
    }, ct);

    public async Task EvaluateAsync(string category, Func<DateTimeOffset, CancellationToken, Task<List<HealthSignal>>> collect, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        // Lock before sampling so an older observation cannot resolve a newer occurrence.
        if (db.Database.IsNpgsql())
        {
            string key = "ois-health-" + category;
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({key}))", ct);
        }
        DateTimeOffset now = clock.UtcNow;
        HealthObservation? sample = await db.HealthObservations.SingleOrDefaultAsync(s => s.Category == category, ct);
        if (sample is null)
        {
            sample = new HealthObservation { Category = category };
            db.HealthObservations.Add(sample);
        }
        sample.AttemptedAt = now;
        List<HealthFinding> open = await db.HealthFindings.Where(f => f.Category == category && f.ResolvedAt == null).ToListAsync(ct);
        Dictionary<string, HealthSignal>? current = null;
        await tx.CreateSavepointAsync("collection", ct);
        try
        {
            current = (await collect(now, ct)).ToDictionary(s => s.Target, StringComparer.Ordinal);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A failed SQL statement can leave the transaction aborted. Preserve the last successful observation.
            await tx.RollbackToSavepointAsync("collection", ct);
        }
        sample.Unknown = current is null;
        if (current is not null) { sample.LastSuccess = now; }
        var changes = new List<HealthFinding>();
        foreach (HealthFinding finding in open)
        {
            finding.Revision++;
            finding.Unknown = current is null;
            if (current is null) { continue; }
            if (!current.Remove(finding.Target, out HealthSignal? signal))
            {
                finding.ResolvedAt = now;
                changes.Add(finding);
                continue;
            }

            finding.LastSeen = now;
            if (finding.Threshold == signal.Threshold && finding.Severity == signal.Severity) { continue; }
            if (finding.AcknowledgedThreshold == finding.Threshold && finding.Severity == signal.Severity && signal.Threshold != "expired")
            {
                finding.AcknowledgedThreshold = signal.Threshold;
            }
            finding.Severity = signal.Severity;
            finding.Threshold = signal.Threshold;
            changes.Add(finding);
        }
        if (current is not null)
        {
            foreach (HealthSignal signal in current.Values)
            {
                var finding = new HealthFinding
                {
                    Category = category, Target = signal.Target, Severity = signal.Severity, Threshold = signal.Threshold,
                    FirstSeen = now, LastSeen = now
                };
                db.HealthFindings.Add(finding);
                changes.Add(finding);
            }
        }
        if (changes.Count > 0 && category != "mail") { await QueueAsync(changes, ct); }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<bool> DeliveryFailedAsync(CancellationToken ct) =>
        await db.AccessRequestEmails.AsNoTracking().AnyAsync(e => e.Failures >= 3 && (e.Status == "failed" || e.Status == "pending"), ct);

    public async Task<HealthDelivery[]> DeliveriesAsync(Guid[] ids, CancellationToken ct) =>
        await db.AccessRequestEmails.AsNoTracking().Where(e => e.FindingId.HasValue && ids.Contains(e.FindingId.Value))
            .OrderByDescending(e => e.QueuedAt).Select(e => new HealthDelivery(e.FindingId!.Value, e.HealthNotice!, e.Status, e.Failures)).ToArrayAsync(ct);

    private async Task QueueAsync(List<HealthFinding> changes, CancellationToken ct)
    {
        HealthSubscription? route = await db.HealthSubscriptions.AsNoTracking().SingleOrDefaultAsync(ct);
        if (route is null || route.Recipients.Length == 0) { return; }
        MailConfiguration options = await settings.ReadAsync(ct);
        if (!options.Enabled) { return; }
        Guid[] ids = changes.Select(f => f.Id).ToArray();
        var prior = await db.AccessRequestEmails.AsNoTracking().Where(e => e.FindingId != null && ids.Contains(e.FindingId.Value))
            .Select(e => new { e.FindingId, e.Administrator, e.HealthNotice, e.Status }).ToListAsync(ct);
        foreach (HealthFinding finding in changes)
        {
            foreach (string recipient in route.Recipients)
            {
                string notice = finding.ResolvedAt.HasValue ? "recovered" : finding.Threshold;
                if (!Eligible(route, options.Enabled, options.Administrators, finding, recipient, notice)) { continue; }
                var existing = prior.Where(e => e.FindingId == finding.Id && e.Administrator == recipient);
                if (existing.Any(e => e.HealthNotice == notice) ||
                    (finding.ResolvedAt.HasValue && !existing.Any(e => e.Status == "sent"))) { continue; }
                db.AccessRequestEmails.Add(new AccessRequestEmail
                {
                    FindingId = finding.Id, Administrator = recipient, HealthNotice = notice
                });
            }
        }
    }

    internal static bool Eligible(HealthSubscription? route, bool enabled, IEnumerable<string> administrators, HealthFinding finding, string recipient, string notice) =>
        enabled && administrators.Contains(recipient, StringComparer.OrdinalIgnoreCase) &&
        route is not null && route.Recipients.Contains(recipient, StringComparer.OrdinalIgnoreCase) &&
        route.Categories.Contains(finding.Category) && finding.Category != "mail" && !finding.Unknown &&
        (finding.ResolvedAt.HasValue ? notice == "recovered" && route.Recovery :
            notice == finding.Threshold && route.Severities.Contains(finding.Severity) &&
            finding.AcknowledgedThreshold != finding.Threshold);
}
