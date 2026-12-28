using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

// Queue a notice in the same transaction as the audited credential change.
// The allowlist deliberately ignores all audit details, including recovery data.
internal sealed class AccountNoticeInterceptor(IDataProtectionProvider keys) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not OpenIdentityStackDbContext db) { return result; }
        foreach (AuditLogEntry entry in db.ChangeTracker.Entries<AuditLogEntry>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToArray())
        {
            string? change = entry.Action switch
            {
                "Account.PasswordChanged" or "Password.Removed" or "User.PasswordReset" => "Your password changed.",
                "Passkey.Registered" or "Passkey.Removed" or "Totp.Activated" or "Totp.Removed" or
                "Account.IdentityLinked" or "Account.IdentityRemoved" => "Your sign-in methods changed.",
                "Recovery.Assisted" or "Recovery.Redeemed" or "Recovery.Generated" or "Recovery.Replaced" => "Your recovery settings changed.",
                _ => null
            };
            if (change is null || entry.EntityType != "User" || !Guid.TryParse(entry.EntityId, out Guid subject)) { continue; }
            var id = new UserId(subject);
            User? user = db.Users.Local.FirstOrDefault(u => u.Id == id) ??
                await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user?.EmailVerified == true)
            {
                AccountMail.Queue(db, keys, user.Email, "Account security update",
                    $"{change} If this was unexpected, contact support immediately.", null);
            }
        }
        return result;
    }
}
