using Microsoft.EntityFrameworkCore;

namespace OpenIdentityStack.Infrastructure.Persistence;

public sealed class HealthFinding
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Category { get; init; }
    public required string Target { get; init; }
    public required string Severity { get; set; }
    public required string Threshold { get; set; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public string? AcknowledgedBy { get; set; }
    public string? AcknowledgedThreshold { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public bool Unknown { get; set; }
    public long Revision { get; set; }
}

public sealed class HealthObservation
{
    public required string Category { get; init; }
    public DateTimeOffset? LastSuccess { get; set; }
    public DateTimeOffset AttemptedAt { get; set; }
    public bool Unknown { get; set; }
}

public sealed class HealthSubscription
{
    public int Id { get; init; } = 1;
    public Guid Revision { get; set; }
    public string[] Categories { get; set; } = [];
    public string[] Severities { get; set; } = [];
    public string[] Recipients { get; set; } = [];
    public bool Recovery { get; set; }
}

public partial class OpenIdentityStackDbContext
{
    public DbSet<HealthFinding> HealthFindings => this.Set<HealthFinding>();
    public DbSet<HealthObservation> HealthObservations => this.Set<HealthObservation>();
    public DbSet<HealthSubscription> HealthSubscriptions => this.Set<HealthSubscription>();

    private static void ConfigureHealth(ModelBuilder model)
    {
        model.Entity<HealthFinding>().HasIndex(f => new { f.Category, f.Target }).IsUnique().HasFilter("\"ResolvedAt\" IS NULL");
        model.Entity<HealthFinding>().Property(f => f.Revision).IsConcurrencyToken();
        model.Entity<HealthSubscription>().Property(s => s.Revision).IsConcurrencyToken();
        model.Entity<HealthObservation>().HasKey(s => s.Category);
        model.Entity<AccessRequestEmail>().HasIndex(e => new { e.FindingId, e.Administrator, e.HealthNotice }).IsUnique();
    }
}
