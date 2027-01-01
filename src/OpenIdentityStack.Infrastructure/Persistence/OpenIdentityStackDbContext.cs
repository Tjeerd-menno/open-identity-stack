using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System;
using System.Globalization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Groups; // Added
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Persistence.Converters;

using DomainApplication = OpenIdentityStack.Domain.Applications.Application;
using DomainApplicationCredential = OpenIdentityStack.Domain.Applications.ApplicationCredential;
using DomainApplicationId = OpenIdentityStack.Domain.Applications.ApplicationId;
namespace OpenIdentityStack.Infrastructure.Persistence;

/// <summary>
/// Main database context for the OpenIdentityStack.
/// Configured to use OpenIddict entity stores for OIDC/OAuth2 entities.
/// </summary>
public partial class OpenIdentityStackDbContext : DbContext, IDataProtectionKeyContext
{
    public DbSet<Domain.Resources.ProtectedResource> ProtectedResources => this.Set<Domain.Resources.ProtectedResource>();
    public DbSet<Domain.Resources.ClientResourceGrant> ClientResourceGrants => this.Set<Domain.Resources.ClientResourceGrant>();
    public OpenIdentityStackDbContext(DbContextOptions<OpenIdentityStackDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Gets or sets the ASP.NET Core Data Protection keys.
    /// </summary>
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    public DbSet<AccountAction> AccountActions => this.Set<AccountAction>();
    public DbSet<User> Users => this.Set<User>();
    public DbSet<RoleAccessRequest> RoleAccessRequests => this.Set<RoleAccessRequest>();
    internal DbSet<OpenIdentityStack.Infrastructure.Identity.AccessMailOptions> AccessMailSettings =>
        this.Set<OpenIdentityStack.Infrastructure.Identity.AccessMailOptions>();
    internal DbSet<AccessMailTemplate> AccessMailTemplates => this.Set<AccessMailTemplate>();
    internal DbSet<AccessMailTemplateVersion> AccessMailTemplateVersions => this.Set<AccessMailTemplateVersion>();
    internal DbSet<AccessRequestEmail> AccessRequestEmails => this.Set<AccessRequestEmail>();

    public DbSet<LocalChallenge> LocalChallenges => this.Set<LocalChallenge>();
    public DbSet<FactorRecoveryCode> FactorRecoveryCodes => this.Set<FactorRecoveryCode>();
    public DbSet<PasskeyRecord> Passkeys => this.Set<PasskeyRecord>();
    public DbSet<PasskeyChallenge> PasskeyChallenges => this.Set<PasskeyChallenge>();

    public DbSet<UpstreamProvider> UpstreamProviders => this.Set<UpstreamProvider>();
    public DbSet<Role> Roles => this.Set<Role>();
    public DbSet<RoleAssignment> RoleAssignments => this.Set<RoleAssignment>();

    internal TimeProvider AssignmentClock { get; set; } = TimeProvider.System;
    internal long CurrentUnixSeconds => this.AssignmentClock.GetUtcNow().ToUnixTimeSeconds();

    public DbSet<Group> Groups => this.Set<Group>();
    public DbSet<UserSession> UserSessions => this.Set<UserSession>();
    public DbSet<DomainApplication> Applications => this.Set<DomainApplication>();
    public DbSet<DomainApplicationCredential> ApplicationCredentials => this.Set<DomainApplicationCredential>();
    public DbSet<AuthenticationSettings> AuthenticationSettings => this.Set<AuthenticationSettings>();
    public DbSet<AuditLogEntry> AuditLogEntries => this.Set<AuditLogEntry>();
    public DbSet<RegisteredApplication> RegisteredApplications => this.Set<RegisteredApplication>();
    public DbSet<ApplicationPermission> ApplicationPermissions => this.Set<ApplicationPermission>();
    public DbSet<DelegatedMaintainer> DelegatedMaintainers => this.Set<DelegatedMaintainer>();

    /// <inheritdoc />
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        foreach (UpstreamProviderId providerId in this.GetAddedIdentityProviderIds())
        {
            this.UpstreamProviders.Find(providerId)?.LockIdentityConfiguration();
        }
        this.AdvanceConfigurationRevisions();
        return this.SaveWithAuthorityFence(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc />
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await this.LockLinkedProvidersAsync(cancellationToken);
        this.AdvanceConfigurationRevisions();
        return await this.SaveWithAuthorityFenceAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // Include legacy writers as well as conditional configuration requests.
    private void AdvanceConfigurationRevisions()
    {
        foreach (EntityEntry entry in this.ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Modified || entry.Entity is not (DomainApplication or Role or Group or UpstreamProvider)) { continue; }
            PropertyEntry revision = entry.Property(nameof(DomainApplication.Revision));
            revision.CurrentValue = checked((long)revision.OriginalValue! + 1);
        }
    }

    public async Task<bool> HasIdentityConflictAsync(
        UpstreamProviderId providerId, string issuer, string subject, CancellationToken cancellationToken)
    {
        if (this.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Identity confirmation requires a transaction through commit.");
        }

        // SQLite already serializes writers at BeginTransaction. On PostgreSQL, lock the
        // shared identity before reading, even if neither registration has a link yet.
        // Hash collisions only serialize unrelated checks. Compare the full values below.
        if (this.Database.IsNpgsql())
        {
            await this.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({issuer}), hashtext({subject}))", cancellationToken);
        }
        return await this.Users.AnyAsync(account => account.UpstreamIdentities.Any(identity =>
            identity.SubjectId == subject && (identity.ProviderId == providerId || identity.Issuer == issuer)), cancellationToken);
    }

    private async Task LockLinkedProvidersAsync(CancellationToken cancellationToken)
    {
        // Every insertion, including legacy/raw domain links, locks the provider in the same save.
        // Updating the concurrency token prevents a stale authority edit from racing the first link.
        foreach (UpstreamProviderId providerId in this.GetAddedIdentityProviderIds())
        {
            UpstreamProvider? provider = await this.UpstreamProviders.FindAsync([providerId], cancellationToken);
            provider?.LockIdentityConfiguration();
        }
    }

    private UpstreamProviderId[] GetAddedIdentityProviderIds() => this.ChangeTracker.Entries<UpstreamIdentity>()
        .Where(entry => entry.State == EntityState.Added)
        .Select(entry => entry.Entity.ProviderId).Distinct().ToArray();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ConfigureHealth(modelBuilder);
        modelBuilder.Entity<DomainApplication>().Property(a => a.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Role>().Property(r => r.Revision).IsConcurrencyToken();
        modelBuilder.Entity<Group>().Property(g => g.Revision).IsConcurrencyToken();
        modelBuilder.Entity<UpstreamProvider>().Property(p => p.Revision).IsConcurrencyToken();
        modelBuilder.Entity<AccountAction>(action =>
        {
            action.HasKey(a => new { a.UserId, a.Purpose });
            action.HasIndex(a => a.Revision).IsUnique();
            action.Property(a => a.Revision).IsConcurrencyToken();
            action.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        ConfigureProvisioning(modelBuilder);
        ConfigureReviews(modelBuilder);
        modelBuilder.Entity<RoleAssignment>().HasQueryFilter(assignment =>
            assignment.ExpiresAtUnixSeconds == null || assignment.ExpiresAtUnixSeconds > this.CurrentUnixSeconds);
        modelBuilder.Entity<RoleAssignment>().Property(assignment => assignment.ExpiresAtUnixSeconds).IsConcurrencyToken();
        modelBuilder.Entity<RoleAssignment>().HasIndex(assignment => assignment.ExpiresAtUnixSeconds);
        modelBuilder.Entity<OpenIdentityStack.Infrastructure.Identity.AccessMailOptions>(settings =>
        {
            settings.Property(item => item.Id).ValueGeneratedNever();
            settings.Property(item => item.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<AccessMailTemplateVersion>().HasKey(item => new { item.Kind, item.Number });
        modelBuilder.Entity<AccessMailTemplate>(template =>
        {
            template.HasKey(item => item.Kind);
            template.Property(item => item.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<AccessRequestEmail>(email =>
        {
            email.HasIndex(item => new { item.RequestId, item.Administrator }).IsUnique();
            email.HasIndex(item => new { item.Status, item.QueuedAt });
            email.HasIndex(item => item.QueuedAt);
            email.HasOne<RoleAccessRequest>().WithMany().HasForeignKey(item => item.RequestId).OnDelete(DeleteBehavior.Cascade);
            email.HasIndex(item => item.AvailableAt);
        });
        modelBuilder.Entity<RoleAccessRequest>(request =>
        {
            request.HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
            request.HasOne<Role>().WithMany().HasForeignKey(item => item.RoleId).OnDelete(DeleteBehavior.Cascade);
            request.Property(item => item.Approved).IsConcurrencyToken();
            request.HasIndex(item => new { item.UserId, item.RoleId }).IsUnique().HasFilter("\"Approved\" IS NULL");
            request.Property(item => item.Justification).HasMaxLength(250);
        });
        modelBuilder.Entity<PasskeyRecord>().Property(key => key.Revision).IsConcurrencyToken();
        modelBuilder.Entity<PasskeyRecord>().HasOne<User>().WithMany().HasForeignKey(key => key.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<LocalChallenge>().HasIndex(item => item.Expires);
        modelBuilder.Entity<LocalChallenge>().HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FactorRecoveryCode>().HasOne<User>().WithMany().HasForeignKey(item => item.UserId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<PasskeyChallenge>().HasIndex(challenge => challenge.ExpiresAt);

        // Ignore domain event types - they are not persisted entities
        modelBuilder.Ignore<DomainEvent>();

        if (string.Equals(Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            var dateTimeOffsetConverter = new ValueConverter<DateTimeOffset, string>(
                v => v.ToString("o"),
                v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture));
            var nullableDateTimeOffsetConverter = new ValueConverter<DateTimeOffset?, string?>(
                v => v.HasValue ? v.Value.ToString("o") : null,
                v => v == null ? null : DateTimeOffset.Parse(v, CultureInfo.InvariantCulture));

            foreach (Microsoft.EntityFrameworkCore.Metadata.IMutableEntityType entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (Microsoft.EntityFrameworkCore.Metadata.IMutableProperty property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(dateTimeOffsetConverter);
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(nullableDateTimeOffsetConverter);
                    }
                }
            }
        }

        // Apply all configurations from this assembly
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OpenIdentityStackDbContext).Assembly);

        // OpenIddict entity sets are configured via UseOpenIddict() in OnConfiguring or AddDbContext
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);

        // Configure strongly-typed ID conversions
        configurationBuilder
            .Properties<UserId>()
            .HaveConversion<UserIdConverter>();

        configurationBuilder
            .Properties<RoleId>()
            .HaveConversion<RoleIdConverter>();

        configurationBuilder
            .Properties<GroupId>()
            .HaveConversion<GroupIdConverter>();

        configurationBuilder
            .Properties<SessionId>()
            .HaveConversion<SessionIdConverter>();

        configurationBuilder
            .Properties<UpstreamProviderId>()
            .HaveConversion<UpstreamProviderIdConverter>();

        configurationBuilder
            .Properties<DomainApplicationId>()
            .HaveConversion<ApplicationIdConverter>();

        configurationBuilder
            .Properties<AuthenticationSettingsId>()
            .HaveConversion<AuthenticationSettingsIdConverter>();

        configurationBuilder
            .Properties<RegisteredApplicationId>()
            .HaveConversion<RegisteredApplicationIdConverter>();

        configurationBuilder
            .Properties<ApplicationPermissionId>()
            .HaveConversion<ApplicationPermissionIdConverter>();

        configurationBuilder
            .Properties<DelegatedMaintainerId>()
            .HaveConversion<DelegatedMaintainerIdConverter>();
    }
}
