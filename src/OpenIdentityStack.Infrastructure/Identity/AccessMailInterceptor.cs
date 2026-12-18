using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Identity;

// Queue each recipient in the same commit as the request or decision, including the grant.
internal sealed class AccessMailInterceptor(IOptions<AccessMailOptions> settings) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is OpenIdentityStackDbContext db && HasChanges(db))
        {
            Enqueue(db, await db.AccessMailSettings.AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? settings.Value);
        }
        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is OpenIdentityStackDbContext db && HasChanges(db))
        {
            Enqueue(db, db.AccessMailSettings.AsNoTracking().SingleOrDefault() ?? settings.Value);
        }
        return result;
    }

    private static bool HasChanges(OpenIdentityStackDbContext db) =>
        db.ChangeTracker.Entries<RoleAccessRequest>().Any(entry => entry.State is EntityState.Added or EntityState.Modified);

    private static void Enqueue(OpenIdentityStackDbContext db, AccessMailOptions options)
    {
        if (!options.Enabled) { return; }
        foreach (EntityEntry<RoleAccessRequest> entry in db.ChangeTracker.Entries<RoleAccessRequest>().ToArray())
        {
            if (entry.State == EntityState.Added && entry.Entity.Approved is null)
            {
                foreach (string recipient in options.Administrators.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    Add(db, entry.Entity.Id, recipient);
                }
            }
            else if (entry.State == EntityState.Modified && entry.Property(item => item.Approved).IsModified &&
                entry.Property(item => item.Approved).OriginalValue is null && entry.Entity.Approved.HasValue)
            {
                Add(db, entry.Entity.Id, string.Empty);
            }
        }
    }

    private static void Add(OpenIdentityStackDbContext db, Guid id, string recipient)
    {
        if (!db.AccessRequestEmails.Local.Any(item => item.RequestId == id && item.Administrator == recipient))
        {
            db.AccessRequestEmails.Add(new AccessRequestEmail { RequestId = id, Administrator = recipient });
        }
    }
}
