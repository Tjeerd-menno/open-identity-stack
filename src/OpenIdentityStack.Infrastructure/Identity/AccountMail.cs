using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

public sealed class AccountMail(OpenIdentityStackDbContext db, IDataProtectionProvider keys,
    IConfiguration config, IDateTimeProvider clock)
{
    public async Task<bool> IssueAsync(User user, AccountPurpose purpose, string address, CancellationToken ct)
    {
        if (!MailAddress.TryCreate(address, out MailAddress? parsed) || parsed.Address != address ||
            !Uri.TryCreate(config["OpenIddict:Issuer"], UriKind.Absolute, out Uri? issuer) ||
            issuer.Scheme != Uri.UriSchemeHttps || issuer.UserInfo.Length != 0 ||
            issuer.Query.Length != 0 || issuer.Fragment.Length != 0) { return false; }
        long now = clock.UtcNow.ToUnixTimeSeconds();
        AccountAction? action = await db.AccountActions.SingleOrDefaultAsync(
            a => a.UserId == user.Id && a.Purpose == purpose, ct);
        if (action is null)
        {
            action = new AccountAction { UserId = user.Id, Purpose = purpose, Destination = address };
            db.AccountActions.Add(action);
        }
        else if (action.RequestedAt + 60 > now) { return false; }

        (string path, string title, int minutes) = purpose switch
        {
            AccountPurpose.Email => ("ConfirmEmail", "Verify your new email address", 15),
            AccountPurpose.Recovery => ("Reset", "Reset your password", 15),
            AccountPurpose.Invitation => ("Activate", "Activate your account", 1440),
            _ => throw new ArgumentOutOfRangeException(nameof(purpose))
        };
        action.Destination = address;
        action.Revision = Guid.NewGuid();
        action.SecurityVersion = user.SecurityVersion;
        action.RequestedAt = now;
        action.ExpiresAt = now + (minutes * 60L);
        string code = this.LinkProtector(purpose).Protect(action.Revision.ToString("N"));
        // The fragment never reaches HTTP request logs or the Referer header.
        string link = $"{issuer.AbsoluteUri.TrimEnd('/')}/Account/{path}#{code}";
        Queue(db, keys, address, title, $"{title} within {minutes} minutes. Open the link and submit the form.\n\n{link}\n\nIf you did not request this, ignore this message.", action.Revision);
        return true;
    }

    public async Task<AccountAction?> FindAsync(AccountPurpose purpose, string? code, CancellationToken ct)
    {
        if (code is not { Length: > 0 and <= 1024 }) { return null; }
        Guid revision;
        try
        {
            if (!Guid.TryParseExact(this.LinkProtector(purpose).Unprotect(code), "N", out revision)) { return null; }
        }
        catch (CryptographicException) { return null; }
        long now = clock.UtcNow.ToUnixTimeSeconds();
        return await db.AccountActions.SingleOrDefaultAsync(a => a.Purpose == purpose &&
            a.Revision == revision && a.ExpiresAt > now, ct);
    }

    private IDataProtector LinkProtector(AccountPurpose purpose) =>
        keys.CreateProtector("OpenIdentityStack.AccountLink.v1", purpose.ToString());

    public void Notify(string address, string change) =>
        Queue(db, keys, address, "Account security update", $"{change} If this was unexpected, contact your support team immediately.", null);

    internal static void Queue(OpenIdentityStackDbContext db, IDataProtectionProvider keys, string address, string title, string body, Guid? revision)
    {
        var email = new AccessRequestEmail
        {
            Administrator = "", AccountMail = true, Recipient = address, ActionRevision = revision
        };
        email.ProtectedAccountMessage = Protector(keys, email).Protect(JsonSerializer.Serialize(new MailContent(title, body)));
        db.AccessRequestEmails.Add(email);
    }

    internal static IDataProtector Protector(IDataProtectionProvider provider, AccessRequestEmail email) =>
        provider.CreateProtector("OpenIdentityStack.AccountMail.v1", email.Id.ToString(), email.Recipient!);
}
