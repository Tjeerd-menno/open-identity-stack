using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Users;

namespace OpenIdentityStack.Infrastructure.Persistence;

public sealed class DirectoryUser
{
    public UserId UserId { get; init; }
    public User Account { get; init; } = null!;
    public required string Source { get; init; }
    public required string ExternalId { get; init; }
    public required string UserName { get; set; }
    public string NormalizedName { get; set; } = "";
    public bool Deleted { get; set; }
}

public sealed class DirectoryGroup
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Source { get; init; }
    public required string ExternalId { get; init; }
    public required string DisplayName { get; set; }
    public string NormalizedName { get; set; } = "";
    public bool FromLogin { get; init; }
    public Guid? LoginProviderId { get; init; }
    public GroupId? LocalId { get; set; }
    public string? ApprovedAccess { get; set; }
    public long Revision { get; set; }
    public List<DirectoryMember> Members { get; } = [];
    public List<DirectoryContribution> Contributions { get; } = [];
}

// Observed source facts and the local access derived from them have independent lifetimes.
// Neither is a manual GroupMembership.
public sealed class DirectoryMember
{
    public Guid ExternalGroupId { get; init; }
    public UserId UserId { get; init; }
}

public sealed class DirectoryContribution
{
    public Guid ExternalGroupId { get; init; }
    public UserId UserId { get; init; }
    public GroupId GroupId { get; set; }
}

public sealed class ProvisioningEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Source { get; init; }
    public required string Operation { get; init; }
    public required string CorrelationId { get; init; }
    public required string Reason { get; init; }
    public int Status { get; init; }
    public DateTimeOffset Timestamp { get; init; }
}

public partial class OpenIdentityStackDbContext
{
    public DbSet<DirectoryUser> DirectoryUsers => this.Set<DirectoryUser>();
    public DbSet<DirectoryGroup> DirectoryGroups => this.Set<DirectoryGroup>();
    public DbSet<DirectoryContribution> DirectoryContributions => this.Set<DirectoryContribution>();
    public DbSet<ProvisioningEvent> ProvisioningEvents => this.Set<ProvisioningEvent>();

    public Task LockProvisioningAsync(CancellationToken ct) => this.LockCredentialBoundaryAsync(ct);

    // Resolve removals under the authority fence. A simultaneous sign-in must either
    // complete before the unlink or see the missing association and refuse to sync.
    private IEnumerable<(UserId User, IQueryable<DirectoryGroup> Groups)> DisconnectedGroups()
    {
        foreach (EntityEntry<UpstreamIdentity> entry in this.ChangeTracker.Entries<UpstreamIdentity>().Where(e => e.State == EntityState.Deleted).ToArray())
        {
            UserId user = entry.Property<UserId>("UserId").OriginalValue;
            Guid provider = entry.Entity.ProviderId.Value;
            yield return (user, this.DirectoryGroups.Include(g => g.Members).Include(g => g.Contributions).AsSplitQuery()
                .Where(g => g.FromLogin && g.LoginProviderId == provider && g.Members.Any(m => m.UserId == user)));
        }
    }

    private static void WithdrawLoginAccess(UserId user, DirectoryGroup[] groups)
    {
        foreach (DirectoryGroup group in groups)
        {
            group.Members.RemoveAll(m => m.UserId == user);
            group.Contributions.RemoveAll(c => c.UserId == user);
            group.Revision++;
        }
    }

    private static void ConfigureProvisioning(ModelBuilder model)
    {
        model.Entity<DirectoryUser>(entity =>
        {
            entity.HasKey(x => x.UserId);
            entity.HasOne(x => x.Account).WithOne().HasForeignKey<DirectoryUser>(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique();
            entity.HasIndex(x => new { x.Source, x.NormalizedName }).IsUnique();
        });
        model.Entity<DirectoryGroup>(entity =>
        {
            entity.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasMany(x => x.Members).WithOne().HasForeignKey(x => x.ExternalGroupId);
            entity.HasMany(x => x.Contributions).WithOne().HasForeignKey(x => x.ExternalGroupId);
            entity.HasOne<Group>().WithMany().HasForeignKey(x => x.LocalId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<DirectoryMember>(entity =>
        {
            entity.HasKey(x => new { x.ExternalGroupId, x.UserId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        });
        model.Entity<DirectoryContribution>(entity =>
        {
            entity.HasKey(x => new { x.ExternalGroupId, x.UserId });
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            entity.HasOne<Group>().WithMany().HasForeignKey(x => x.GroupId);
        });
        model.Entity<ProvisioningEvent>().HasIndex(x => new { x.Source, x.Timestamp });
        model.Entity<ProvisioningEvent>().HasIndex(x => x.CorrelationId);
    }
}
