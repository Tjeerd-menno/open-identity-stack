using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

// Stage the same session and logout transitions as an administrative reset.
// A single SaveChanges includes the action consumption, credentials, notices and audit.
public static class AccountCredentialChanges
{
    public static async Task TerminateAsync(OpenIdentityStackDbContext db, User user, IDateTimeProvider clock, CancellationToken ct)
    {
        List<UserSession> sessions = await db.UserSessions.Include(s => s.ClientSessions)
            .Where(s => s.UserId == user.Id && s.Status == SessionStatus.Active).ToListAsync(ct);
        foreach (UserSession session in sessions)
        {
            if (session.Revoke(clock).IsFailure) { throw new InvalidOperationException("Could not revoke an active session."); }
        }

        await PreserveFactorsAsync(db, user, ct);
    }

    internal static async Task PreserveFactorsAsync(OpenIdentityStackDbContext db, User user, CancellationToken ct)
    {
        // Preserve only currently enrolled passkeys. Never resurrect a retired key.
        long previous = user.SecurityVersion - 1;
        foreach (PasskeyRecord key in await db.Passkeys.Where(k => k.UserId == user.Id && k.SecurityVersion == previous).ToListAsync(ct))
        {
            key.SecurityVersion = user.SecurityVersion;
            key.Revision = Guid.NewGuid();
        }

        // Password recovery is independent of authenticator recovery. Keep unused
        // offline codes, never a pending challenge or a short-lived assisted code.
        if (!user.MfaEnabled) { return; }
        foreach (FactorRecoveryCode code in await db.FactorRecoveryCodes
            .Where(c => c.UserId == user.Id && c.SecurityVersion == previous).ToListAsync(ct))
        {
            db.Entry(code).Property(c => c.SecurityVersion).CurrentValue = user.SecurityVersion;
        }
    }
}
