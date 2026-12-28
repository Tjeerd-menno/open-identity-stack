using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using AuthenticationSettingsEntity = OpenIdentityStack.Domain.Settings.AuthenticationSettings;

namespace OpenIdentityStack.Infrastructure.Persistence;

public partial class OpenIdentityStackDbContext
{
    private sealed record AccessSnapshot(long Revision, bool ResourceVerified);

    private static readonly ConditionalWeakTable<IModel, Func<OpenIdentityStackDbContext, CancellationToken, Task<AccessSnapshot>>> accessQueries = new();
    private long? authoritySnapshot;

    internal async Task<(long Revision, bool ResourceVerified)> CaptureAuthoritySnapshotAsync(
        bool verifyResource, CancellationToken cancellationToken)
    {
        // Reusing a mutation fence is not evidence that the resource is still available.
        if (this.authoritySnapshot.HasValue) { return (this.authoritySnapshot.Value, false); }
        if (this.ChangeTracker.HasChanges()) { throw new InvalidOperationException("Capture administrative authority before modifying tracked entities."); }

        AccessSnapshot snapshot;
        if (verifyResource)
        {
            Func<OpenIdentityStackDbContext, CancellationToken, Task<AccessSnapshot>> query = accessQueries.GetValue(
                this.Model, static _ => EF.CompileAsyncQuery((OpenIdentityStackDbContext db, CancellationToken _) =>
                    db.Set<AdministrativeAuthorityRevision>().Select(value => new AccessSnapshot(
                        value.Revision, db.ProtectedResources.Any(resource =>
                            resource.Id == ProtectedResource.AdministrativeResourceId && resource.Enabled &&
                            resource.Scope == ProtectedResource.AdministrativeScope &&
                            resource.Audience == ProtectedResource.AdministrativeAudience))).Single()));
            snapshot = await query(this, cancellationToken);
        }
        else
        {
            long revision = await this.Set<AdministrativeAuthorityRevision>().Select(value => value.Revision).SingleAsync(cancellationToken);
            snapshot = new AccessSnapshot(revision, false);
        }

        this.ChangeTracker.Clear();
        this.authoritySnapshot = snapshot.Revision;
        return (snapshot.Revision, snapshot.ResourceVerified);
    }

    private bool NeedsAuthorityFence() => this.ChangeTracker.Entries().Any(entry =>
        entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
        (entry.Entity is Role or RoleAssignment or Group or GroupMapping or GroupMembership or DirectoryGroup or DirectoryMember or DirectoryContribution or AuthenticationSettingsEntity
            || entry.Entity is DelegatedMaintainer { PrincipalType: OwnerType.Group }
            || entry.Entity is RegisteredApplication application && (application.OwnerType == OwnerType.Group
                && entry.State != EntityState.Modified || Changed(entry, nameof(application.OwnerType), nameof(application.OwnerId)))
            || entry.Entity is UpstreamIdentity && entry.State == EntityState.Deleted
            // Issuing an assisted credential must commit against the approver's captured revision.
            || entry.State == EntityState.Added && entry.Entity is LocalChallenge { Purpose: "assisted" }
            || entry.Entity is User && (entry.State != EntityState.Modified || Changed(entry, nameof(User.Status), nameof(User.PasswordHash), "CredentialRevision"))
            // These later feature slices use the same save boundary; matching model names
            // keeps the fence independent of resource-domain contracts.
            || entry.Metadata.ClrType.Name is "Application" or "ApplicationCredential" or "ClientResourceGrant" or "ProtectedResource"));

    private static bool Changed(EntityEntry entry, params string[] fields) => fields.Any(field =>
        entry.Metadata.FindProperty(field) is not null && entry.Property(field).IsModified);

    private IQueryable<AdministrativeAuthorityRevision> ExpectedAuthority() => this.Set<AdministrativeAuthorityRevision>()
        .Where(value => value.Id == 1 && (!this.authoritySnapshot.HasValue || value.Revision == this.authoritySnapshot.Value));

    private int SaveWithAuthorityFence(bool acceptAllChangesOnSuccess)
    {
        if (!this.NeedsAuthorityFence()) { return base.SaveChanges(acceptAllChangesOnSuccess); }
        if (!this.Database.IsRelational())
        {
            this.PrepareNonRelationalFence();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        using IDbContextTransaction? owned = this.Database.CurrentTransaction is null ? this.Database.BeginTransaction() : null;
        IDbContextTransaction transaction = owned ?? this.Database.CurrentTransaction!;
        string? savepoint = owned is null ? $"authority_{Guid.NewGuid():N}" : null;
        if (savepoint is not null) { transaction.CreateSavepoint(savepoint); }
        try
        {
            if (this.ExpectedAuthority().ExecuteUpdate(update => update.SetProperty(value => value.Revision, value => value.Revision + 1)) != 1)
            { throw new AdministrativeAuthorityConcurrencyException("Administrative authority changed; repeat the operation against current authority."); }
            foreach ((UserId user, IQueryable<DirectoryGroup> groups) in this.DisconnectedGroups())
            {
                WithdrawLoginAccess(user, groups.ToArray());
            }
            int result = base.SaveChanges(acceptAllChangesOnSuccess);
            if (savepoint is not null) { transaction.ReleaseSavepoint(savepoint); }
            owned?.Commit();
            this.authoritySnapshot = null;
            return result;
        }
        catch
        {
            if (owned is not null) { owned.Rollback(); }
            else if (savepoint is not null) { transaction.RollbackToSavepoint(savepoint); }
            this.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<int> SaveWithAuthorityFenceAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        if (!this.NeedsAuthorityFence()) { return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
        if (!this.Database.IsRelational())
        {
            this.PrepareNonRelationalFence();
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        await using IDbContextTransaction? owned = this.Database.CurrentTransaction is null ? await this.Database.BeginTransactionAsync(cancellationToken) : null;
        IDbContextTransaction transaction = owned ?? this.Database.CurrentTransaction!;
        string? savepoint = owned is null ? $"authority_{Guid.NewGuid():N}" : null;
        if (savepoint is not null) { await transaction.CreateSavepointAsync(savepoint, cancellationToken); }
        try
        {
            if (await this.ExpectedAuthority().ExecuteUpdateAsync(update => update.SetProperty(value => value.Revision, value => value.Revision + 1), cancellationToken) != 1)
            { throw new AdministrativeAuthorityConcurrencyException("Administrative authority changed; repeat the operation against current authority."); }
            foreach ((UserId user, IQueryable<DirectoryGroup> groups) in this.DisconnectedGroups())
            {
                WithdrawLoginAccess(user, await groups.ToArrayAsync(cancellationToken));
            }
            int result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (savepoint is not null) { await transaction.ReleaseSavepointAsync(savepoint, cancellationToken); }
            if (owned is not null) { await owned.CommitAsync(cancellationToken); }
            this.authoritySnapshot = null;
            return result;
        }
        catch
        {
            if (owned is not null) { await owned.RollbackAsync(CancellationToken.None); }
            else if (savepoint is not null) { await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None); }
            this.ChangeTracker.Clear();
            throw;
        }
    }

    private void PrepareNonRelationalFence()
    {
        AdministrativeAuthorityRevision current = this.Set<AdministrativeAuthorityRevision>().Single();
        if (this.authoritySnapshot is { } expected && current.Revision != expected)
        { throw new AdministrativeAuthorityConcurrencyException("Administrative authority changed."); }
        current.Revision++;
        this.authoritySnapshot = null;
    }
}
