using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Resources;
using OpenIdentityStack.Infrastructure.Audit;

namespace OpenIdentityStack.Infrastructure.Identity;

internal sealed partial class AccessMailWorker(IServiceScopeFactory scopes, IOptions<AccessMailOptions> settings,
    IAccessMailSender sender, ILogger<AccessMailWorker> logger, IDataProtectionProvider protection) : BackgroundService
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Access request email queue unavailable. Retrying on the next poll.")]
    private partial void QueueUnavailable();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Email delivery {DeliveryId} failed on attempt {Attempt}.")]
    private partial void DeliveryFailed(Guid deliveryId, int attempt);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                await using AsyncServiceScope reviews = scopes.CreateAsyncScope();
                await reviews.ServiceProvider.GetRequiredService<AccessReviewService>().TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { this.QueueUnavailable(); }
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                await this.ProcessAsync(scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                // Transport and database exceptions can include addresses and server details.
                this.QueueUnavailable();
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task ProcessAsync(OpenIdentityStackDbContext db, CancellationToken ct)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        AccessMailOptions initial = await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? settings.Value;
        List<AccessRequestEmail> batch = await db.AccessRequestEmails.AsNoTracking()
            .Where(item => item.AvailableAt <= now && (item.Status == "pending" || item.Status == "failed") &&
                (item.FindingId == null || !db.HealthFindings.Any(f => f.Id == item.FindingId && f.Unknown)) &&
                (initial.Enabled || (item.RequestId == null && !item.AccountMail && item.ReviewId == null && item.FindingId == null)))
            .OrderBy(item => item.AvailableAt).ThenBy(item => item.QueuedAt).Take(50).ToListAsync(ct);
        foreach (AccessRequestEmail email in batch)
        {
            AccessMailOptions options = await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? settings.Value;
            if (!options.Enabled && (email.RequestId.HasValue || email.AccountMail || email.ReviewId.HasValue || email.FindingId.HasValue)) { continue; }
            // Compare-and-swap a two-minute lease so a crashed replica cannot strand a message.
            IQueryable<AccessRequestEmail> row = db.AccessRequestEmails.Where(item => item.Id == email.Id);
            long started = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long lease = started + 120;
            int claimed = await row.Where(item => item.AvailableAt == email.AvailableAt && item.Status == email.Status)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AvailableAt, lease)
                    .SetProperty(item => item.Status, "pending").SetProperty(item => item.LastAttemptAt, started), ct);
            if (claimed == 0) { continue; }
            IQueryable<AccessRequestEmail> owned = row.Where(item => item.AvailableAt == lease);

            bool accepted;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                bool? result = await this.DeliverAsync(db, email, options, timeout.Token);
                if (result is null) { continue; } // Retry deferred notices when the lease expires.
                accepted = result.Value;
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                int failures = email.Failures + 1;
                this.DeliveryFailed(email.Id, failures);
                long retry = (email.RequestId is null && !email.AccountMail && email.ReviewId is null && email.FindingId is null) || error is MailTemplateRenderException ? long.MaxValue :
                    DateTimeOffset.UtcNow.AddMinutes(1 << Math.Min(6, failures - 1)).ToUnixTimeSeconds();
                string detail = MailFailure.Describe(error);
                await owned.ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AvailableAt, retry)
                    .SetProperty(item => item.Status, "failed").SetProperty(item => item.Recipient, email.Recipient)
                    .SetProperty(item => item.LastError, detail)
                    .SetProperty(item => item.Failures, failures), ct);
                await AuditHealthAsync(db, email, "Failed", ct);
                continue;
            }

            long? sent = accepted ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : null;
            string? reason = accepted ? email.LastError : "Recipient removed or request no longer eligible.";
            await owned.ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AvailableAt, long.MaxValue)
                .SetProperty(item => item.ProtectedAccountMessage, (string?)null)
                .SetProperty(item => item.ProtectedTestMessage, (string?)null)
                .SetProperty(item => item.Status, accepted ? "sent" : "skipped")
                .SetProperty(item => item.Recipient, email.Recipient).SetProperty(item => item.SentAt, sent)
                .SetProperty(item => item.LastError, reason), ct);
            await AuditHealthAsync(db, email, accepted ? "Sent" : "Skipped", ct);
        }
    }

    private static async Task AuditHealthAsync(OpenIdentityStackDbContext db, AccessRequestEmail email, string outcome, CancellationToken ct)
    {
        if (email.FindingId is null) { return; }
        db.AuditLogEntries.Add(new AuditLogEntry
        {
            UserId = "system", Action = $"HealthDelivery.{outcome}", EntityType = "HealthFinding",
            EntityId = email.FindingId.Value.ToString(), Details = email.Id.ToString(), Timestamp = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool?> DeliverAsync(OpenIdentityStackDbContext db, AccessRequestEmail email, AccessMailOptions options, CancellationToken ct)
    {
        if (email.FindingId is Guid findingId)
        {
            HealthSubscription? route = await db.HealthSubscriptions.AsNoTracking().SingleOrDefaultAsync(ct);
            HealthFinding? finding = await db.HealthFindings.AsNoTracking().SingleOrDefaultAsync(f => f.Id == findingId, ct);
            if (finding is { Unknown: true }) { return null; }
            if (finding is null || !HealthFindings.Eligible(route, options.Administrators, finding, email.Administrator, email.HealthNotice!))
            { return false; }
            if (email.HealthNotice == "recovered")
            {
                // Resolution can race the SMTP handoff. Wait for in-flight notices before deciding who received one.
                List<string> prior = await db.AccessRequestEmails.Where(e => e.FindingId == findingId &&
                    e.Administrator == email.Administrator && e.Id != email.Id).Select(e => e.Status).ToListAsync(ct);
                if (prior.Contains("pending")) { return null; }
                if (!prior.Contains("sent")) { return false; }
            }
            MailContent alert = MailTemplates.Health(finding, email.HealthNotice!, options.ReviewUrl);
            await sender.SendAsync(options, email.Administrator, alert.Subject, alert.Body, ct);
            return true;
        }
        if (email.ReviewId.HasValue)
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            email.Recipient = await scope.ServiceProvider.GetRequiredService<AccessReviewService>().RecipientAsync(email, ct);
            if (email.Recipient is null) { return false; }
            var link = new Uri(new Uri(options.ReviewUrl), "/access-reviews");
            await sender.SendAsync(options, email.Recipient, $"Access review {email.ReviewNotice}",
                $"Review your outstanding assignments in the reviewer inbox at {link}", ct);
            return true;
        }
        if (email.AccountMail)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (email.ProtectedAccountMessage is null || email.Recipient is null ||
                (email.ActionRevision is Guid revision && !await db.AccountActions.AnyAsync(
                    action => action.Revision == revision && action.ExpiresAt > now && db.Users.Any(user =>
                        user.Id == action.UserId && user.SecurityVersion == action.SecurityVersion), ct))) { return false; }
            string payload = AccountMail.Protector(protection, email).Unprotect(email.ProtectedAccountMessage);
            MailContent content = JsonSerializer.Deserialize<MailContent>(payload)!;
            await sender.SendAsync(options, email.Recipient, content.Subject, content.Body, ct);
            return true;
        }
        if (email.Administrator.Length > 0 && !options.Administrators.Contains(email.Administrator, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }
        if (email.RequestId is null)
        {
            if (email.TemplateTestKind is not null)
            {
                if (email.ProtectedTestMessage is null) { return false; }
                string payload = AccessMailSettings.TestProtector(protection, email).Unprotect(email.ProtectedTestMessage);
                MailContent sample = JsonSerializer.Deserialize<MailContent>(payload)!;
                await sender.SendAsync(options, email.Administrator, sample.Subject, sample.Body, ct);
                return true;
            }
            await AccessMailSettings.SendProbeAsync(sender, options, email.Administrator, ct);
            return true;
        }
        var request = await (from item in db.RoleAccessRequests
                             join user in db.Users on item.UserId equals user.Id
                             where item.Id == email.RequestId
                             select new { user.Email, item.RequestedAt, item.DurationMinutes, item.GrantedUntil, item.Approved })
            .SingleOrDefaultAsync(ct);
        if (request is null) { return false; }
        bool submitted = email.Administrator.Length > 0;
        if (!submitted && request.Approved is null) { return false; }
        email.Recipient = submitted ? email.Administrator : request.Email;
        string kind = submitted ? "submitted" : request.Approved == true ? "approved" : "denied";
        AccessMailTemplate? saved = await db.AccessMailTemplates.AsNoTracking().SingleOrDefaultAsync(row => row.Kind == kind, ct);
        MailDraft draft = MailTemplates.View(kind, saved).Draft;
        SharedKernel.Result<MailContent> message = MailTemplates.Render(draft, email.RequestId.Value,
            request.RequestedAt, request.DurationMinutes,
            request.GrantedUntil is long end ? DateTimeOffset.FromUnixTimeSeconds(end) : null, options.ReviewUrl, options.AccountUrl);
        if (message.IsFailure) { throw new MailTemplateRenderException(); }
        await sender.SendAsync(options, email.Recipient, message.Value.Subject, message.Value.Body, ct);
        return true;
    }
}
