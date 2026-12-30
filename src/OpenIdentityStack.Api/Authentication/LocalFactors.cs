using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

internal sealed class LocalFactors(OpenIdentityStackDbContext db, IDataProtectionProvider protection,
    TimeProvider clock, UserManager<User> manager, PasskeyStore store, IAuditLog audit,
    AdministrativeMfaPolicy policy, IConfiguration configuration)
{
    internal const string Cookie = "__Host-ois-factor";
    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();
    private static string Digest(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    private static string NewCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    private IDataProtector Seed(UserId owner) => protection.CreateProtector("ois.totp.v1", owner.Value.ToString());
    internal string GenerateKey() => manager.GenerateNewAuthenticatorKey();
    internal string ProtectSeed(UserId owner, string key) => this.Seed(owner).Protect(key);

    internal async Task<long> BeginAsync(HttpContext context, UserId owner, long version, string purpose, string state, CancellationToken ct)
    {
        long now = this.Now;
        await db.LocalChallenges.Where(item => item.Expires <= now).ExecuteDeleteAsync(ct);
        string handle = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string id = Digest(handle);
        long expires = now + 180;
        db.LocalChallenges.Add(new LocalChallenge
        {
            Id = id, UserId = owner, SecurityVersion = version, Purpose = purpose, Created = now, Expires = expires,
            ProtectedState = protection.CreateProtector("ois.challenge.v1", id, purpose, owner.Value.ToString()).Protect(state)
        });
        await db.SaveChangesAsync(ct);
        context.Response.Cookies.Append(Cookie, handle, new CookieOptions
        {
            Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromMinutes(3)
        });
        return expires;
    }

    internal const string Invitation = "invitation";

    internal async Task<(User Account, LocalChallenge Pending, string State)?> ConsumeAsync(HttpContext context, CancellationToken ct,
        bool invitation = false)
    {
        if (context.Request.Cookies[Cookie] is not { Length: 64 } handle) { return null; }
        context.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/", Secure = true });
        string id = Digest(handle);
        long now = this.Now;
        LocalChallenge? item = await db.LocalChallenges.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (item?.ProtectedState is null || item.Created > now || item.Expires <= now ||
            (item.Purpose == Invitation) != invitation || item.UserId.Value == policy.EmergencyUserId ||
            await db.LocalChallenges.Where(row => row.Id == id).ExecuteDeleteAsync(ct) != 1) { return null; }
        User? account = await db.Users.SingleOrDefaultAsync(user => user.Id == item.UserId &&
            user.SecurityVersion == item.SecurityVersion && (invitation
                ? user.Status == UserStatus.PendingVerification && user.PasswordHash == null
                : user.Status == UserStatus.Active && !user.RequiresPasswordChange && user.PasswordHash != null), ct);
        if (account is null) { return null; }
        try
        {
            string state = protection.CreateProtector("ois.challenge.v1", id, item.Purpose, item.UserId.Value.ToString())
                .Unprotect(item.ProtectedState);
            return (account, item, state);
        }
        catch (CryptographicException) { return null; }
    }

    internal async Task<bool> VerifyAsync(User user, string protectedSeed, string? code, CancellationToken ct,
        bool invitation = false)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit)) { return false; }
        string seed;
        try { seed = this.Seed(user.Id).Unprotect(protectedSeed); }
        catch (CryptographicException) { return false; }
        store.AuthenticatorKey = seed;
        try
        {
            if (!await new AuthenticatorTokenProvider<User>().ValidateAsync("TwoFactor", code, manager, user)) { return false; }
        }
        finally { store.AuthenticatorKey = null; }

        // Retain a keyed marker beyond the complete validation window. A unique insert arbitrates replicas.
        string marker = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(seed), Encoding.UTF8.GetBytes(code)));
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await this.LockOwnerAsync(user, ct, invitation ? UserStatus.PendingVerification : UserStatus.Active) ||
            await db.LocalChallenges.AnyAsync(row => row.Id == marker, ct)) { return false; }
        db.LocalChallenges.Add(new LocalChallenge
        {
            Id = marker, UserId = user.Id, SecurityVersion = user.SecurityVersion, Purpose = "used",
            Created = this.Now, Expires = this.Now + 210
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    // Serialize all credential-set decisions for this owner, including when several replicas remove different keys.
    private async Task<bool> LockOwnerAsync(User user, CancellationToken ct, UserStatus status = UserStatus.Active) =>
        await db.Users.Where(row => row.Id == user.Id && row.Status == status &&
            row.SecurityVersion == user.SecurityVersion && row.CredentialRevision == user.CredentialRevision)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.SecurityVersion, row => row.SecurityVersion), ct) == 1;

    internal IQueryable<PasskeyRecord> ActiveKeys(User user)
    {
        string? rp = AccountPasskeys.Origin(configuration)?.IdnHost;
        return db.Passkeys.Where(key => key.UserId == user.Id && key.SecurityVersion == user.SecurityVersion &&
            rp != null && key.RelyingParty == rp);
    }

    internal int MinimumPasskeys(User user)
    {
        if (user.IsPasswordless) { return 2; }
        return policy.Local.RequiresPasskey || (policy.Local.RequiresFactor && !user.MfaEnabled) ? 1 : 0;
    }

    internal async Task<bool> RenameKeyAsync(User user, string id, string name, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await this.LockOwnerAsync(user, ct)) { return false; }
        IQueryable<PasskeyRecord> keys = this.ActiveKeys(user).Where(key => key.Id == id);
        PasskeyRecord? record = await keys.AsNoTracking().SingleOrDefaultAsync(ct);
        if (record is null) { return false; }
        UserPasskeyInfo info = PasskeyStore.Decode(record);
        info.Name = name;
        string credential = JsonSerializer.Serialize(info);
        // A concurrent sign-in may have advanced the counter in the same JSON record.
        if (await keys.Where(key => key.Revision == record.Revision)
            .ExecuteUpdateAsync(set => set.SetProperty(key => key.Credential, credential)
                .SetProperty(key => key.Revision, Guid.NewGuid()), ct) != 1) { return false; }
        await audit.LogAsync(user.Id.Value.ToString(), "Passkey.Renamed", "User", user.Id.Value.ToString(), cancellationToken: ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    internal async Task<bool> RemoveKeyAsync(User user, string id, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await this.LockOwnerAsync(user, ct)) { return false; }
        int remaining = await this.ActiveKeys(user).CountAsync(key => key.Id != id, ct);
        if (remaining < this.MinimumPasskeys(user) ||
            await db.Passkeys.Where(key => key.Id == id && key.UserId == user.Id).ExecuteDeleteAsync(ct) != 1) { return false; }
        await audit.LogAsync(user.Id.Value.ToString(), "Passkey.Removed", "User", user.Id.Value.ToString(), cancellationToken: ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    internal async Task<bool> RotateAsync(User user, string? protectedSeed, bool removePassword, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await this.LockOwnerAsync(user, ct)) { return false; }
        int active = await this.ActiveKeys(user).CountAsync(ct);
        if (removePassword ? active < 2 : protectedSeed is null && policy.Local.RequiresFactor && active == 0) { return false; }

        long oldVersion = user.SecurityVersion;
        if (removePassword) { user.RemovePassword(); }
        else { user.ChangeAuthenticator(protectedSeed); }
        await db.Passkeys.Where(key => key.UserId == user.Id && key.SecurityVersion == oldVersion)
            .ExecuteUpdateAsync(set => set.SetProperty(key => key.SecurityVersion, user.SecurityVersion)
                .SetProperty(key => key.Revision, Guid.NewGuid()), ct);
        await db.FactorRecoveryCodes.Where(row => row.UserId == user.Id).ExecuteDeleteAsync(ct);
        await db.LocalChallenges.Where(row => row.UserId == user.Id && row.Purpose != "used").ExecuteDeleteAsync(ct);
        string action = removePassword ? "Password.Removed" : protectedSeed is null ? "Totp.Removed" : "Totp.Activated";
        audit.Stage(user.Id.Value.ToString(), action, "User", user.Id.Value.ToString(), null);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    internal async Task<string[]?> IssueCodesAsync(User user, string actor, string? reason, CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!user.MfaEnabled || !user.HasPassword() || user.Id.Value == policy.EmergencyUserId ||
            !await this.LockOwnerAsync(user, ct)) { return null; }
        await db.FactorRecoveryCodes.Where(row => row.UserId == user.Id).ExecuteDeleteAsync(ct);
        await db.LocalChallenges.Where(row => row.UserId == user.Id && (row.Purpose == "replace" || row.Purpose == "assisted"))
            .ExecuteDeleteAsync(ct);
        string[] codes = Enumerable.Range(0, reason is null ? 8 : 1).Select(_ => NewCode()).ToArray();
        foreach (string code in codes)
        {
            if (reason is null)
            {
                db.FactorRecoveryCodes.Add(new FactorRecoveryCode
                {
                    Id = Digest(code), UserId = user.Id, SecurityVersion = user.SecurityVersion
                });
            }
            else
            {
                db.LocalChallenges.Add(new LocalChallenge
                {
                    Id = Digest(code), UserId = user.Id, SecurityVersion = user.SecurityVersion,
                    Purpose = "assisted", Created = this.Now, Expires = this.Now + 300
                });
            }
        }
        audit.Stage(actor, reason is null ? "Recovery.Generated" : "Recovery.Assisted", "User", user.Id.Value.ToString(), reason);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return codes;
    }

    internal async Task<bool> RedeemAsync(HttpContext context, User user, string? code, string seed, CancellationToken ct)
    {
        if (code is not { Length: 32 } || !user.MfaEnabled) { return false; }
        string id = Digest(code.ToUpperInvariant());
        long now = this.Now;
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await this.LockOwnerAsync(user, ct)) { return false; }
        if (await db.FactorRecoveryCodes.Where(row => row.Id == id && row.UserId == user.Id &&
                row.SecurityVersion == user.SecurityVersion).ExecuteDeleteAsync(ct) != 1 &&
            await db.LocalChallenges.Where(row => row.Id == id && row.Purpose == "assisted" && row.UserId == user.Id &&
                row.SecurityVersion == user.SecurityVersion && row.Expires > now).ExecuteDeleteAsync(ct) != 1) { return false; }
        await this.BeginAsync(context, user.Id, user.SecurityVersion, "replace", seed, ct);
        await audit.LogAsync(user.Id.Value.ToString(), "Recovery.Redeemed", "User", user.Id.Value.ToString(), cancellationToken: ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
