using Microsoft.EntityFrameworkCore;

namespace OpenIdentityStack.Infrastructure.Persistence;

public sealed class AccessReview
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Scope { get; init; }
    public Guid TargetId { get; init; }
    public required string Target { get; init; }
    public Guid? ReviewerId { get; set; }
    public long DueAt { get; init; }
    public string State { get; set; } = "draft";
    public long Revision { get; set; }
    public long? OpenedAt { get; set; }
    public int IntervalDays { get; init; }
    public long? NextRun { get; set; }
    public bool Paused { get; set; }
    public Guid? ScheduleId { get; init; }
    public long? Occurrence { get; init; }
    public List<AccessReviewItem> Items { get; } = [];
}

public sealed class AccessReviewItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ReviewId { get; init; }
    public required string Snapshot { get; init; }
    public Guid? ReviewerId { get; set; }
    public long Revision { get; set; }
    public string Status { get; set; } = "undecided";
    public string? Decision { get; set; }
    public string? Reason { get; set; }
    public Guid? DecidedBy { get; set; }
    public long? DecidedAt { get; set; }
    public string? Outcome { get; set; }
}

public partial class OpenIdentityStackDbContext
{
    public DbSet<AccessReview> AccessReviews => this.Set<AccessReview>();
    public DbSet<AccessReviewItem> AccessReviewItems => this.Set<AccessReviewItem>();

    private static void ConfigureReviews(ModelBuilder model)
    {
        model.Entity<AccessReview>(review =>
        {
            review.Property(x => x.Revision).IsConcurrencyToken();
            review.HasIndex(x => new { x.ScheduleId, x.Occurrence }).IsUnique();
            review.HasIndex(x => x.NextRun);
            review.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AccessReviewItem>(item =>
        {
            item.Property(x => x.Revision).IsConcurrencyToken();
            item.HasIndex(x => new { x.ReviewerId, x.ReviewId });
        });
        model.Entity<AccessRequestEmail>().HasIndex(x => new { x.ReviewId, x.ReviewerId, x.ReviewNotice }).IsUnique();
    }
}
