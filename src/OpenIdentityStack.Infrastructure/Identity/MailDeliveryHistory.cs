using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

public sealed record MailDelivery(Guid Id, Guid? RequestId, string Kind, string Recipient, string Status, int Failures,
    DateTimeOffset QueuedAt, DateTimeOffset? LastAttemptAt, DateTimeOffset? SentAt, DateTimeOffset? NextRetryAt,
    string? LastError, bool CanRetry);

public sealed record MailDeliveryPage(IReadOnlyList<MailDelivery> Items, int Total, int Page, int PageSize, bool Enabled);

internal static class MailFailure
{
    // Never persist exception messages, SMTP replies, or message bodies.
    public static string Describe(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => "Delivery timed out or was interrupted. Check relay connectivity before retrying.",
        SmtpFailedRecipientException recipient => $"The relay rejected the recipient (SMTP {(int)recipient.StatusCode}). Check the mailbox and relay policy.",
        SmtpException { InnerException: not null } smtp when smtp.InnerException is SocketException or AuthenticationException
            => Describe(smtp.InnerException),
        SmtpException { StatusCode: SmtpStatusCode.MustIssueStartTlsFirst } => "The relay requires STARTTLS. Check the TLS configuration.",
        SmtpException smtp when (int)smtp.StatusCode > 0 => $"SMTP {(int)smtp.StatusCode}. Check relay authentication and sending policy.",
        AuthenticationException => "TLS negotiation failed. Check the relay certificate and STARTTLS support.",
        SocketException => "Could not connect to the SMTP relay. Check the hostname, port and network.",
        CryptographicException or InvalidOperationException => "Check SMTP credentials and the shared protection keys.",
        MailTemplateRenderException => "Could not render the notification template. Check the template and configured links before retrying.",
        FormatException => "Invalid email address. Check the sender and recipient.",
        _ => "Delivery failed. Check SMTP settings and relay availability."
    };
}

internal sealed partial class AccessMailSettings
{
    public async Task<MailDeliveryPage> HistoryAsync(string? status, int page, CancellationToken ct)
    {
        const int size = 25;
        AccessMailOptions options = await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? defaults.Value;
        IQueryable<AccessRequestEmail> query = db.AccessRequestEmails.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) { query = query.Where(item => item.Status == status); }
        int total = await query.CountAsync(ct);
        var rows = await (from item in query
                          join request in db.RoleAccessRequests on item.RequestId equals request.Id into requests
                          from request in requests.DefaultIfEmpty()
                          join user in db.Users on request.UserId equals user.Id into users
                          from user in users.DefaultIfEmpty()
                          orderby item.QueuedAt descending, item.Id descending
                          select new { Item = item, request.Approved, user.Email })
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        var entries = new List<MailDelivery>();
        foreach (var row in rows)
        {
            AccessRequestEmail item = row.Item;
            string kind = item.FindingId.HasValue ? $"Identity health {item.HealthNotice}" :
                item.ReviewId.HasValue ? $"Access review {item.ReviewNotice}" :
                item.AccountMail ? "Account security" : item.TemplateTestKind is not null ? $"Template test ({item.TemplateTestKind})" :
                item.RequestId is null ? "Test email" : item.Administrator.Length > 0 ? "New request" :
                row.Approved == true ? "Request approved" : "Request denied";
            string address = item.Administrator.Length > 0 ? item.Administrator : item.Recipient ?? row.Email ?? "Unavailable";
            entries.Add(new MailDelivery(item.Id, item.RequestId, kind, address, item.Status, item.Failures,
                DateTimeOffset.FromUnixTimeMilliseconds(item.QueuedAt), Timestamp(item.LastAttemptAt), Timestamp(item.SentAt),
                Eligible(item, options) && item.AvailableAt != long.MaxValue ? Timestamp(item.AvailableAt) : null,
                item.LastError, Eligible(item, options)));
        }

        return new MailDeliveryPage(entries, total, page, size, options.Enabled);
    }

    private static DateTimeOffset? Timestamp(long? value) =>
        value.HasValue ? DateTimeOffset.FromUnixTimeSeconds(value.Value) : null;

    private static bool Eligible(AccessRequestEmail item, AccessMailOptions options) =>
        item.Status == "failed" && ((item.RequestId is null && !item.AccountMail && item.ReviewId is null && item.FindingId is null) || options.Enabled) &&
        (item.Administrator.Length == 0 || options.Administrators.Contains(item.Administrator, StringComparer.OrdinalIgnoreCase));

    public async Task<Result> RetryAsync(Guid id, int failures, CancellationToken ct)
    {
        AccessRequestEmail? item = await db.AccessRequestEmails.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (item is null) { return DomainError.NotFound("MailNotFound", "Delivery not found."); }
        AccessMailOptions options = await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? defaults.Value;
        if (!Eligible(item, options))
        {
            return DomainError.Conflict("MailNotRetryable", "Check the latest status, delivery settings and recipient.");
        }

        // A worker claim or another review must win against a stale retry.
        int updated = await db.AccessRequestEmails.Where(row => row.Id == id && row.Status == "failed" && row.Failures == failures)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Status, "pending")
                .SetProperty(row => row.AvailableAt, 0L), ct);
        if (updated == 0) { return DomainError.Conflict("MailChanged", "Delivery changed. Refresh the history."); }
        return Result.Success();
    }
}
