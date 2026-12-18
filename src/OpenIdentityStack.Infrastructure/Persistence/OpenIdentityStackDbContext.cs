using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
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

using SharedKernel;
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

    /// <summary>
    /// Gets or sets the Users DbSet.
    /// </summary>
    public DbSet<User> Users => this.Set<User>();
    public DbSet<RoleAccessRequest> RoleAccessRequests => this.Set<RoleAccessRequest>();
    internal DbSet<OpenIdentityStack.Infrastructure.Identity.AccessMailOptions> AccessMailSettings =>
        this.Set<OpenIdentityStack.Infrastructure.Identity.AccessMailOptions>();
    internal DbSet<AccessMailTemplate> AccessMailTemplates => this.Set<AccessMailTemplate>();
    internal DbSet<AccessMailTemplateVersion> AccessMailTemplateVersions => this.Set<AccessMailTemplateVersion>();
    internal DbSet<AccessRequestEmail> AccessRequestEmails => this.Set<AccessRequestEmail>();

    public DbSet<PasskeyRecord> Passkeys => this.Set<PasskeyRecord>();
    public DbSet<PasskeyChallenge> PasskeyChallenges => this.Set<PasskeyChallenge>();

    /// <summary>
    /// Gets or sets the UpstreamProviders DbSet.
    /// </summary>
    public DbSet<UpstreamProvider> UpstreamProviders => this.Set<UpstreamProvider>();

    /// <summary>
    /// Gets or sets the Roles DbSet.
    /// </summary>
    public DbSet<Role> Roles => this.Set<Role>();

    /// <summary>
    /// Gets or sets the RoleAssignments DbSet.
    /// </summary>
    public DbSet<RoleAssignment> RoleAssignments => this.Set<RoleAssignment>();

    internal TimeProvider AssignmentClock { get; set; } = TimeProvider.System;
    internal long CurrentUnixSeconds => this.AssignmentClock.GetUtcNow().ToUnixTimeSeconds();

    /// <summary>
    /// Gets or sets the Groups DbSet.
    /// </summary>
    public DbSet<Group> Groups => this.Set<Group>();

    /// <summary>
    /// Gets or sets the UserSessions DbSet.
    /// </summary>
    public DbSet<UserSession> UserSessions => this.Set<UserSession>();

    /// <summary>
    /// Gets or sets the Applications DbSet.
    /// </summary>
    public DbSet<DomainApplication> Applications => this.Set<DomainApplication>();

    /// <summary>
    /// Gets or sets the ApplicationCredentials DbSet.
    /// </summary>
    public DbSet<DomainApplicationCredential> ApplicationCredentials => this.Set<DomainApplicationCredential>();

    /// <summary>
    /// Gets or sets the AuthenticationSettings DbSet.
    /// </summary>
    public DbSet<AuthenticationSettings> AuthenticationSettings => this.Set<AuthenticationSettings>();

    /// Gets or sets the persisted audit log entries DbSet.
    /// </summary>
    public DbSet<AuditLogEntry> AuditLogEntries => this.Set<AuditLogEntry>();
    /// <summary>
    /// Gets or sets the RegisteredApplications DbSet.
    /// </summary>
    public DbSet<RegisteredApplication> RegisteredApplications => this.Set<RegisteredApplication>();

    /// <summary>
    /// Gets or sets the ApplicationPermissions DbSet.
    /// </summary>
    public DbSet<ApplicationPermission> ApplicationPermissions => this.Set<ApplicationPermission>();

    /// <summary>
    /// Gets or sets the DelegatedMaintainers DbSet.
    /// </summary>
    public DbSet<DelegatedMaintainer> DelegatedMaintainers => this.Set<DelegatedMaintainer>();

    /// <inheritdoc />
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        foreach (UpstreamProviderId providerId in this.GetAddedIdentityProviderIds())
        {
            this.UpstreamProviders.Find(providerId)?.LockIdentityConfiguration();
        }
        return this.SaveWithAuthorityFence(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc />
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await this.LockLinkedProvidersAsync(cancellationToken);
        return await this.SaveWithAuthorityFenceAsync(acceptAllChangesOnSuccess, cancellationToken);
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
            .Properties<ProviderId>()
            .HaveConversion<ProviderIdConverter>();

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
