using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Infrastructure.Persistence;
using SharedKernel;

namespace OpenIdentityStack.Infrastructure.Identity;

public sealed record MailConfiguration(Guid Revision, bool Enabled, string Host, int Port, string? Username,
    string From, string[] Administrators, string ReviewUrl, string AccountUrl, bool HasPassword);

public interface IAccessMailSettings
{
    Task<MailDeliveryPage> HistoryAsync(string? status, int page, CancellationToken ct);
    Task<Result> RetryAsync(Guid id, int failures, CancellationToken ct);
    Task<MailConfiguration> ReadAsync(CancellationToken ct);
    Task<Result<MailConfiguration>> SaveAsync(MailConfiguration input, string? password, CancellationToken ct);
    Task<MailTemplateView[]> TemplatesAsync(CancellationToken ct);
    Task<Result<MailContent>> PreviewAsync(MailDraft draft, CancellationToken ct);
    Task<Result<MailVersionInfo[]>> VersionsAsync(string kind, CancellationToken ct);
    Task<Result<MailDraft>> VersionAsync(string kind, int number, CancellationToken ct);
    Task<Result<MailTemplateView>> SaveTemplateAsync(MailDraft draft, string actor, CancellationToken ct);
    Task<Result<MailTemplateView>> RestoreTemplateAsync(string kind, int number, Guid currentRevision, string actor, CancellationToken ct);
    Task<Result> SendTestAsync(Guid revision, string recipient, CancellationToken ct, MailDraft? draft = null);
}

internal sealed partial class AccessMailSettings(OpenIdentityStackDbContext db, IOptions<AccessMailOptions> defaults,
    IDataProtectionProvider protection, IAccessMailSender sender) : IAccessMailSettings
{
    private static DomainError Conflict() => DomainError.Conflict("MailSettingsChanged", "Email settings changed. Reload before continuing.");

    private MailConfiguration Describe(AccessMailOptions row) =>
        new(row.Revision, row.Enabled, row.Host, row.Port, row.Username, row.From, row.Administrators, row.ReviewUrl,
            row.AccountUrl, row.ProtectedPassword is not null || (row.SameAccount(defaults.Value) && !string.IsNullOrWhiteSpace(defaults.Value.Password)));

    public async Task<MailConfiguration> ReadAsync(CancellationToken ct) =>
        this.Describe(await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? defaults.Value);

    public async Task<Result<MailConfiguration>> SaveAsync(MailConfiguration input, string? password, CancellationToken ct)
    {
        AccessMailOptions? existing = await db.AccessMailSettings.SingleOrDefaultAsync(ct);
        AccessMailOptions current = existing ?? defaults.Value;
        if (input.Revision != current.Revision) { return Conflict(); }

        var next = new AccessMailOptions
        {
            Revision = Guid.NewGuid(), Enabled = input.Enabled, Host = input.Host?.Trim() ?? "",
            Port = input.Port, Username = string.IsNullOrWhiteSpace(input.Username) ? null : input.Username.Trim(),
            From = input.From?.Trim() ?? "", ReviewUrl = input.ReviewUrl?.Trim() ?? "", AccountUrl = input.AccountUrl?.Trim() ?? "",
            Administrators = (input.Administrators ?? []).Select(address => address?.Trim() ?? "")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };
        if (next.Username is not null && string.IsNullOrEmpty(password))
        {
            if (!next.SameAccount(current) || !this.Describe(current).HasPassword)
            {
                return DomainError.Validation("MailPasswordRequired", "Enter a new password for this SMTP account.");
            }
            next.ProtectedPassword = current.ProtectedPassword;
            next.Password = next.ProtectedPassword is null ? defaults.Value.Password : null;
        }
        else
        {
            next.Password = password;
        }

        if (!next.IsValid() || next.Administrators.Length > 100 || password?.Length > 4096 ||
            next.Username?.Any(char.IsControl) == true)
        {
            return DomainError.Validation("InvalidMailSettings",
                "Check the SMTP host and port, credentials, sender, 1–100 recipient addresses and HTTPS links.");
        }

        if (next.ReviewUrl != current.ReviewUrl || next.AccountUrl != current.AccountUrl)
        {
            foreach (MailTemplateView template in await this.TemplatesAsync(ct))
            {
                if (MailTemplates.Sample(template.Draft, next).IsFailure)
                {
                    return DomainError.Validation("InvalidTemplateLinks",
                        $"The {template.Draft.Kind} template cannot render with these links. Shorten the links or edit the template.");
                }
            }
        }

        if (!string.IsNullOrEmpty(password) && next.Username is not null)
        {
            next.ProtectedPassword = next.Protector(protection).Protect(password);
        }
        next.Password = null;
        if (existing is null) { db.AccessMailSettings.Add(next); }
        else { db.Entry(existing).CurrentValues.SetValues(next); }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        catch (DbUpdateException) when (existing is null)
        {
            if (!await db.AccessMailSettings.AsNoTracking().AnyAsync(ct)) { throw; }
            return Conflict();
        }

        return this.Describe(next);
    }

    public async Task<Result> SendTestAsync(Guid revision, string recipient, CancellationToken ct, MailDraft? draft = null)
    {
        AccessMailOptions current = await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? defaults.Value;
        if (current.Revision != revision) { return Conflict(); }
        string? address = current.Administrators.FirstOrDefault(item => string.Equals(item, recipient, StringComparison.OrdinalIgnoreCase));
        if (address is null || !this.Describe(current).HasPassword && !string.IsNullOrEmpty(current.Username) ||
            current.Revision == Guid.Empty && !current.IsValid())
        {
            return DomainError.Validation("InvalidMailRecipient", "Choose a saved recipient and check your SMTP settings.");
        }

        MailContent? sample = null;
        if (draft is not null)
        {
            Result<MailContent> rendered = MailTemplates.Sample(draft, current);
            if (rendered.IsFailure) { return rendered.Error; }
            sample = rendered.Value with { Subject = "[Test] " + rendered.Value.Subject };
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var delivery = new AccessRequestEmail
        {
            TemplateTestKind = draft?.Kind,
            Administrator = address, LastAttemptAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), AvailableAt = long.MaxValue
        };
        try
        {
            if (sample is null) { await SendProbeAsync(sender, current, address, timeout.Token); }
            else { await sender.SendAsync(current, address, sample.Subject, sample.Body, timeout.Token); }
            delivery.Status = "sent";
            delivery.SentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        catch (Exception error)
        {
            delivery.Status = "failed";
            delivery.Failures = 1;
            delivery.LastError = MailFailure.Describe(error);
            if (sample is not null)
            {
                delivery.ProtectedTestMessage = TestProtector(protection, delivery).Protect(JsonSerializer.Serialize(sample));
            }
        }
        db.AccessRequestEmails.Add(delivery);
        await db.SaveChangesAsync(CancellationToken.None);
        if (delivery.LastError is not null) { return DomainError.Validation("MailDeliveryFailed", delivery.LastError); }
        return Result.Success();
    }

    internal static IDataProtector TestProtector(IDataProtectionProvider provider, AccessRequestEmail email) =>
        provider.CreateProtector("OpenIdentityStack.MailTemplateTest.v1", email.Id.ToString(), email.Administrator);

    internal static Task SendProbeAsync(IAccessMailSender transport, AccessMailOptions options, string recipient, CancellationToken ct) =>
        transport.SendAsync(options, recipient, "Open Identity Stack test email",
            "Your access request notification settings were tested. No access request or role was changed.", ct);
}
