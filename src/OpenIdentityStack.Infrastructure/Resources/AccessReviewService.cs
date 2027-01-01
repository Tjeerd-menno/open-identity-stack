using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.Resources;

public sealed class AccessReviewService(OpenIdentityStackDbContext db, IGetUserEffectiveRolesQueryHandler roles, IDateTimeProvider clock)
{
    public static readonly string[] Reads = [Permissions.Users.Read, Permissions.Groups.Read, Permissions.Roles.Read,
        Permissions.Applications.Read, Permissions.ApplicationPermissions.Read];

    public static ReviewEvidence Evidence(AccessReviewItem item) => JsonSerializer.Deserialize<ReviewEvidence>(item.Snapshot)!;

    public async Task<bool> EligibleAsync(AccessReview review, Guid? reviewer, CancellationToken ct)
    {
        if (reviewer is not Guid id) { return false; }
        var user = new UserId(id);
        if (!await db.Users.AnyAsync(u => u.Id == user && u.Status == UserStatus.Active && !u.RequiresPasswordChange, ct)) { return false; }
        Result<IReadOnlyList<Application.Roles.Queries.RoleDto>> result = await roles.HandleAsync(user, ct);
        if (result.IsFailure) { return false; }
        var index = PermissionGrantIndex.Create(result.Value.Where(r => r.IsActive).SelectMany(r => r.Permissions));
        if (!Reads.All(index.Covers)) { return false; }
        if (index.Covers(Permissions.Roles.Assign)) { return true; }
        if (review.Scope != "application") { return false; }

        // OAuth clients have no owner field. Require ownership of every registry backing this client.
        var appId = new Domain.Applications.ApplicationId(review.TargetId);
        if (await ReviewInventory.TargetAsync(db, review.Scope, review.TargetId, ct) is null) { return false; }
        List<Domain.Resources.ProtectedResource> resources = await db.ProtectedResources.AsNoTracking().Where(r => r.Enabled &&
            db.ClientResourceGrants.Any(g => g.ClientApplicationId == appId && g.ResourceId == r.Id)).ToListAsync(ct);
        if (resources.Any(r => r.IsAdministrative)) { return false; }
        string[] names = resources.SelectMany(r => r.PermissionNamespaces).Distinct().ToArray();
        if (names.Length == 0) { return false; }
        if (review.OpenedAt.HasValue)
        {
            // A reconfigured client must not expose old assignments to the owners of its new registries.
            List<AccessReviewItem> items = await db.AccessReviewItems.AsNoTracking()
                .Where(i => i.ReviewId == review.Id).ToListAsync(ct);
            if (items.SelectMany(i => Evidence(i).Effects).Any(e => e.ApplicationId == review.TargetId &&
                (e.Permission.Count(c => c == ':') < 2 || !names.Contains(e.Permission.Split(':')[0])))) { return false; }
        }
        var owners = await db.RegisteredApplications.Where(a => names.Contains(a.ApplicationIdentifier) &&
            a.Status == ApplicationLifecycleStatus.Active).Select(a => new { a.OwnerType, a.OwnerId }).ToListAsync(ct);
        if (owners.Count != names.Length) { return false; }
        foreach (var owner in owners)
        {
            if (!Guid.TryParse(owner.OwnerId, out Guid principal)) { return false; }
            if (owner.OwnerType == OwnerType.User && principal == id) { continue; }
            if (owner.OwnerType != OwnerType.Group || !await db.Set<GroupMembership>().AnyAsync(m =>
                m.UserId == user && m.GroupId == new GroupId(principal), ct)) { return false; }
        }
        return true;
    }

    public void Record(AccessReview review, string actor, string action, string? details = null)
    {
        db.AuditLogEntries.Add(new AuditLogEntry
        {
            Action = "AccessReview." + action, EntityType = "AccessReview", EntityId = review.Id.ToString(),
            UserId = actor, Timestamp = clock.UtcNow, Details = details
        });
    }

    public async Task OpenAsync(AccessReview review, string actor, CancellationToken ct)
    {
        DateTimeOffset now = clock.UtcNow;
        List<ReviewEvidence> inventory = await ReviewInventory.ReadAsync(db, now, ct);
        foreach (ReviewEvidence evidence in inventory.Where(e => e.InScope(review)))
        {
            var item = new AccessReviewItem
            {
                ReviewId = review.Id, ReviewerId = review.ReviewerId, Snapshot = JsonSerializer.Serialize(evidence)
            };
            db.AccessReviewItems.Add(item);
        }
        review.State = "open";
        review.OpenedAt = now.ToUnixTimeSeconds();
        review.Revision++;
        if (review.IntervalDays > 0) { review.NextRun = now.AddDays(review.IntervalDays).ToUnixTimeSeconds(); }
        this.Record(review, actor, "Opened", $"Reviewer {review.ReviewerId}, scope {review.Scope} {review.TargetId}");
        if (review.Items.Count > 0 && review.ReviewerId is Guid recipient) { this.Queue(review.Id, recipient, "assigned"); }
    }

    internal void Queue(Guid reviewId, Guid reviewer, string notice)
    {
        db.AccessRequestEmails.Add(new AccessRequestEmail
        {
            ReviewId = reviewId, ReviewerId = reviewer, ReviewNotice = notice, Administrator = "",
            AvailableAt = clock.UtcNow.ToUnixTimeSeconds(), QueuedAt = clock.UtcNow.ToUnixTimeMilliseconds()
        });
    }

    public async Task NotifyAsync(AccessReview review, Guid reviewer, CancellationToken ct)
    {
        if (!await db.AccessRequestEmails.AnyAsync(m => m.ReviewId == review.Id && m.ReviewerId == reviewer &&
            m.ReviewNotice == "assigned", ct)) { this.Queue(review.Id, reviewer, "assigned"); }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        long now = clock.UtcNow.ToUnixTimeSeconds();
        Guid[] due = await db.AccessReviews.Where(r => !r.Paused && r.NextRun <= now).Select(r => r.Id).ToArrayAsync(ct);
        foreach (Guid id in due)
        {
            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            AccessReview schedule = await db.AccessReviews.SingleAsync(r => r.Id == id, ct);
            if (schedule.Paused || schedule.NextRun is not long start || start > now) { continue; }
            // Coalesce missed periods into the latest occurrence, retaining the original UTC cadence.
            long period = schedule.IntervalDays * 86400L;
            long occurrence = start + (now - start) / period * period;
            schedule.NextRun = occurrence + period;
            schedule.Revision++;
            string? target = await ReviewInventory.TargetAsync(db, schedule.Scope, schedule.TargetId, ct);
            if (target is null)
            {
                schedule.Paused = true;
                this.Record(schedule, "system", "ScheduleBlocked", "Scope unavailable");
            }
            else
            {
                var cycle = new AccessReview
                {
                    ScheduleId = id, Occurrence = occurrence, Scope = schedule.Scope, TargetId = schedule.TargetId,
                    Target = target, DueAt = now + (schedule.DueAt - schedule.OpenedAt!.Value),
                    ReviewerId = await this.EligibleAsync(schedule, schedule.ReviewerId, ct) ? schedule.ReviewerId : null
                };
                db.AccessReviews.Add(cycle);
                await this.OpenAsync(cycle, "system", ct);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        var pending = await (from review in db.AccessReviews
                             from item in review.Items
                             where review.State == "open" && review.DueAt <= now + 86400 && item.Status == "undecided" && item.ReviewerId != null
                             select new { review.Id, item.ReviewerId, Notice = review.DueAt <= now ? "overdue" : "due" })
            .Distinct().Where(row => !db.AccessRequestEmails.Any(m =>
                m.ReviewId == row.Id && m.ReviewerId == row.ReviewerId && m.ReviewNotice == row.Notice)).ToListAsync(ct);
        foreach (var entry in pending) { this.Queue(entry.Id, entry.ReviewerId!.Value, entry.Notice); }
        if (pending.Count > 0) { await db.SaveChangesAsync(ct); }
    }

    internal async Task<string?> RecipientAsync(AccessRequestEmail email, CancellationToken ct)
    {
        AccessReview? review = await db.AccessReviews.AsNoTracking().SingleOrDefaultAsync(r =>
            r.Id == email.ReviewId && r.State == "open" && r.Items.Any(i =>
                i.ReviewerId == email.ReviewerId && i.Status == "undecided"), ct);
        if (review is null || (email.ReviewNotice == "due" && review.DueAt <= clock.UtcNow.ToUnixTimeSeconds()) ||
            !await this.EligibleAsync(review, email.ReviewerId, ct)) { return null; }
        var user = new UserId(email.ReviewerId!.Value);
        User? recipient = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == user && u.Status == UserStatus.Active, ct);
        return recipient is { EmailVerified: true } ? recipient.Email : null;
    }
}
