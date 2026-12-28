using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

// Identity validates WebAuthn proofs. Account lifecycle and session creation stay with OpenIdentityStack.
internal sealed class PasskeyStore(OpenIdentityStackDbContext db, IConfiguration configuration) : IUserPasskeyStore<User>, IUserAuthenticatorKeyStore<User>
{
    // Request-scoped transient adapter for ASP.NET Identity's RFC 6238 validator.
    internal string? AuthenticatorKey { get; set; }
    public Task<string?> GetAuthenticatorKeyAsync(User user, CancellationToken cancellationToken) =>
        Task.FromResult(this.AuthenticatorKey);
    public Task SetAuthenticatorKeyAsync(User user, string key, CancellationToken cancellationToken) => throw new NotSupportedException();

    public static string Key(byte[] credentialId) => Convert.ToHexString(SHA256.HashData(credentialId));
    public static UserPasskeyInfo Decode(PasskeyRecord record) => JsonSerializer.Deserialize<UserPasskeyInfo>(record.Credential)!;

    public Task<User?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParse(userId, out Guid id)
            ? db.Users.AsNoTracking().SingleOrDefaultAsync(user => user.Id == new UserId(id), cancellationToken)
            : Task.FromResult<User?>(null);

    public Task<User?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        string key = Key(credentialId);
        return db.Users.AsNoTracking().SingleOrDefaultAsync(user =>
            db.Passkeys.Any(item => item.Id == key && item.UserId == user.Id), cancellationToken);
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(User user, CancellationToken cancellationToken)
    {
        List<PasskeyRecord> records = await db.Passkeys.AsNoTracking()
            .Where(item => item.UserId == user.Id && item.SecurityVersion == user.SecurityVersion).ToListAsync(cancellationToken);
        return records.Select(Decode).ToList();
    }

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(User user, byte[] credentialId, CancellationToken cancellationToken)
    {
        string key = Key(credentialId);
        PasskeyRecord? record = await db.Passkeys.SingleOrDefaultAsync(item =>
            item.Id == key && item.UserId == user.Id && item.SecurityVersion == user.SecurityVersion, cancellationToken);
        return record is null ? null : Decode(record);
    }

    // Activation stages an insert in the same commit as the invitation and account.
    internal void StageRegistration(User user, UserPasskeyInfo passkey) =>
        db.Passkeys.Add(new PasskeyRecord { Id = Key(passkey.CredentialId), UserId = user.Id, SecurityVersion = user.SecurityVersion,
            Credential = JsonSerializer.Serialize(passkey), RelyingParty = AccountPasskeys.Origin(configuration)?.IdnHost });

    public async Task AddOrUpdatePasskeyAsync(User user, UserPasskeyInfo passkey, CancellationToken cancellationToken)
    {
        string key = Key(passkey.CredentialId);
        // Only a credential loaded during assertion may be updated. Registration is insert-only.
        PasskeyRecord? existing = db.Passkeys.Local.SingleOrDefault(item => item.Id == key && item.UserId == user.Id);
        if (existing is null)
        {
            this.StageRegistration(user, passkey);
        }
        else
        {
            existing.Credential = JsonSerializer.Serialize(passkey);
            existing.RelyingParty = AccountPasskeys.Origin(configuration)?.IdnHost;
            existing.Revision = Guid.NewGuid();
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public Task RemovePasskeyAsync(User user, byte[] credentialId, CancellationToken cancellationToken)
    {
        string key = Key(credentialId);
        return db.Passkeys.Where(item => item.UserId == user.Id && item.Id == key).ExecuteDeleteAsync(cancellationToken);
    }

    public Task<string> GetUserIdAsync(User user, CancellationToken cancellationToken) => Task.FromResult(user.Id.Value.ToString());
    public Task<string?> GetUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email);
    public Task<string?> GetNormalizedUserNameAsync(User user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email.ToUpperInvariant());
    public Task<User?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetUserNameAsync(User user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(User user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> CreateAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(User user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public void Dispose() { }
}
