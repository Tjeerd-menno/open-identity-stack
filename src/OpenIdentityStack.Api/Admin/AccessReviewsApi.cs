using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Resources;

namespace OpenIdentityStack.Api.Admin;

public sealed record CreateReview(string Scope, Guid TargetId, DateTimeOffset DueAt, Guid? ReviewerId, int IntervalDays = 0);
public sealed record ReviewVersion(long Revision);
public sealed record ReviewAssignment(long Revision, Guid? ReviewerId);
public sealed record ReviewDecision(long Revision, string Decision, string Reason);
public sealed record ReviewSummary(Guid Id, string Scope, Guid TargetId, string Target, string State, long Revision,
    long DueAt, long? OpenedAt, bool Overdue, Guid? ReviewerId, long? NextRun, bool Paused, int IntervalDays,
    Guid? ScheduleId, int Total, int Unassigned, Dictionary<string, int> Counts);
public sealed record ReviewRow(Guid Id, long Revision, Guid? ReviewerId, bool Eligible, string Status, string? Decision,
    string? Reason, Guid? DecidedBy, long? DecidedAt, string? Outcome, ReviewEvidence Snapshot);
public sealed record ReviewPage(ReviewSummary Review, int Total, ReviewRow[] Items);
public sealed record ReviewEvent(Guid Id, DateTimeOffset Timestamp, string Actor, string Action, string? Details);
public sealed record ReviewReport(ReviewSummary Review, ReviewRow[] Items, ReviewEvent[] Events);

internal sealed partial class AccessReviewsApi(OpenIdentityStackDbContext db, AccessReviewService service,
    IAdministrativeActorContext actor, IAdministrativeApproval approval, IDateTimeProvider clock)
{
    private Guid User => actor.Current!.UserId.Value;
    private static ProblemHttpResult Denied() => TypedResults.Problem(statusCode: 403, title: "Access review unavailable for this account.");
    private static ProblemHttpResult Changed() => TypedResults.Problem(statusCode: 409, title: "Review or access changed. Refresh and reassess.");
    private static ProblemHttpResult Invalid(string message) => TypedResults.Problem(statusCode: 400, title: message);

    internal static async Task AuditDenialsAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/api/admin/access-reviews")) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        await next(context);
        if (context.Response.StatusCode is not (401 or 403 or 409)) { return; }
        // Persist independently, including authorization failures before endpoint execution.
        await context.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>().LogAsync(
            AdministrativeActorContext.ResolveAuditActorId(context.User), "AccessReview.Denied", "AccessReview",
            context.Request.RouteValues["id"]?.ToString() ?? "new",
            $"{context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName} {context.Response.StatusCode} item {context.Request.RouteValues["itemId"]}",
            CancellationToken.None);
    }

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/access-reviews").WithTags("Access reviews")
            .RequireAuthorization(AccessReviewService.Reads);
        group.AddEndpointFilter(async (context, next) =>
        {
            if (context.HttpContext.RequestServices.GetRequiredService<IAdministrativeActorContext>().Current is not { IsHuman: true }) { return Denied(); }
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Changed(); }
            catch (ResourceAccessConflictException) { return Changed(); }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == "40001") { return Changed(); }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "40001" or "23505" }) { return Changed(); }
        });

        group.MapGet("/inbox", (AccessReviewsApi api, CancellationToken ct) => api.ListAsync(true, ct))
            .WithName("ListAssignedReviews").Produces<ReviewSummary[]>();
        group.MapGet("/inbox/{id:guid}", (Guid id, int? page, string? status, AccessReviewsApi api, CancellationToken ct) =>
            api.PageAsync(id, page ?? 1, status, true, ct)).WithName("GetAssignedReview").Produces<ReviewPage>();
        group.MapGet("/inbox/{id:guid}/items/{itemId:guid}", (Guid id, Guid itemId, AccessReviewsApi api, CancellationToken ct) =>
            api.PreviewAsync(id, itemId, ct)).WithName("PreviewReviewDecision").Produces<ReviewPreview>();
        group.MapPost("/inbox/{id:guid}/items/{itemId:guid}/decision", (Guid id, Guid itemId, ReviewDecision body, AccessReviewsApi api, CancellationToken ct) =>
            api.DecideAsync(id, itemId, body, ct)).WithName("DecideReviewItem").Produces(204).Produces(409);

        RouteGroupBuilder manage = group.MapGroup("").RequireAuthorization(Permissions.Roles.Assign, Permissions.AuditLogs.Read);
        manage.MapGet("", (AccessReviewsApi api, CancellationToken ct) => api.ListAsync(false, ct))
            .WithName("ListAccessReviews").Produces<ReviewSummary[]>();
        manage.MapGet("/{id:guid}", (Guid id, int? page, string? status, AccessReviewsApi api, CancellationToken ct) =>
            api.PageAsync(id, page ?? 1, status, false, ct)).WithName("GetAccessReview").Produces<ReviewPage>();
        manage.MapPost("", (CreateReview body, AccessReviewsApi api, CancellationToken ct) => api.CreateAsync(body, ct))
            .WithName("CreateAccessReview").Produces<ReviewSummary>().ProducesProblem(400);
        manage.MapPost("/{id:guid}/{action}", (Guid id, string action, ReviewVersion body, AccessReviewsApi api, CancellationToken ct) =>
            api.TransitionAsync(id, action, body, ct)).WithName("TransitionAccessReview").Produces(204).Produces(409);
        manage.MapPost("/{id:guid}/items/{itemId:guid}/assign", (Guid id, Guid itemId, ReviewAssignment body, AccessReviewsApi api, CancellationToken ct) =>
            api.AssignAsync(id, itemId, body, ct)).WithName("AssignReviewItem").Produces(204);
        manage.MapPost("/{id:guid}/items/{itemId:guid}/apply", (Guid id, Guid itemId, ReviewVersion body,
            [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
            AccessReviewsApi api, HttpContext context, CancellationToken ct) => api.ApplyAsync(id, itemId, body, context, ct))
            .WithName("ApplyReviewRemoval").Produces(204).Produces(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        manage.MapGet("/{id:guid}/evidence", (Guid id, AccessReviewsApi api, CancellationToken ct) =>
            api.ExportAsync(id, ct)).WithName("ExportAccessReview").Produces<ReviewReport>();
    }

    private sealed record ItemCount(Guid ReviewId, Guid? ReviewerId, string Status, int Total);

    private IQueryable<AccessReviewItem> VisibleItems(bool inbox) => inbox
        ? db.AccessReviewItems.AsNoTracking().Where(i => i.ReviewerId == this.User)
        : db.AccessReviewItems.AsNoTracking();

    private static Task<List<ItemCount>> CountsAsync(IQueryable<AccessReviewItem> items, CancellationToken ct) =>
        items.GroupBy(i => new { i.ReviewId, i.ReviewerId, i.Status })
            .Select(g => new ItemCount(g.Key.ReviewId, g.Key.ReviewerId, g.Key.Status, g.Count())).ToListAsync(ct);

    private async Task<(ReviewSummary Summary, HashSet<Guid> Eligible)> ProgressAsync(
        AccessReview review, IEnumerable<ItemCount> counts, bool inbox, CancellationToken ct)
    {
        var eligible = new HashSet<Guid>();
        var checkedIds = new HashSet<Guid>();
        var totals = new Dictionary<string, int>();
        int unassigned = 0;
        foreach (ItemCount row in counts)
        {
            if (row.ReviewerId is Guid id && checkedIds.Add(id) &&
                (review.State != "open" || await service.EligibleAsync(review, id, ct))) { eligible.Add(id); }
            bool valid = row.ReviewerId is Guid reviewer && eligible.Contains(reviewer);
            if (!valid && inbox) { continue; }
            if (!valid && row.Status == "undecided") { unassigned += row.Total; }
            totals[row.Status] = totals.GetValueOrDefault(row.Status) + row.Total;
        }
        var summary = new ReviewSummary(review.Id, review.Scope, review.TargetId, review.Target, review.State,
            review.Revision, review.DueAt, review.OpenedAt, review.State == "open" && review.DueAt <= clock.UtcNow.ToUnixTimeSeconds(),
            inbox ? this.User : review.ReviewerId, review.NextRun, review.Paused, review.IntervalDays, review.ScheduleId,
            totals.Values.Sum(), unassigned, totals);
        return (summary, eligible);
    }

    private static ReviewRow Row(AccessReviewItem item, HashSet<Guid> eligible) =>
        new(item.Id, item.Revision, item.ReviewerId, item.ReviewerId is Guid id && eligible.Contains(id),
            item.Status, item.Decision, item.Reason, item.DecidedBy, item.DecidedAt, item.Outcome, AccessReviewService.Evidence(item));

    private async Task<IResult> ListAsync(bool inbox, CancellationToken ct)
    {
        IQueryable<AccessReview> query = db.AccessReviews.AsNoTracking();
        if (inbox) { query = query.Where(r => r.State == "open" && r.Items.Any(i => i.ReviewerId == this.User)); }
        ILookup<Guid, ItemCount> counts = (await CountsAsync(this.VisibleItems(inbox), ct)).ToLookup(i => i.ReviewId);
        List<ReviewSummary> list = [];
        foreach (AccessReview review in await query.OrderByDescending(r => r.DueAt).ThenBy(r => r.Id).ToListAsync(ct))
        {
            (ReviewSummary summary, _) = await this.ProgressAsync(review, counts[review.Id], inbox, ct);
            if (!inbox || summary.Total > 0) { list.Add(summary); }
        }
        return TypedResults.Ok(list.ToArray());
    }

    private async Task<IResult> PageAsync(Guid id, int page, string? status, bool inbox, CancellationToken ct)
    {
        if (page is < 1 or > 1000000) { return Invalid("Select a valid page."); }
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (review is null || (inbox && review.State != "open")) { return Denied(); }
        IQueryable<AccessReviewItem> items = this.VisibleItems(inbox).Where(i => i.ReviewId == id);
        (ReviewSummary summary, HashSet<Guid> eligible) = await this.ProgressAsync(review, await CountsAsync(items, ct), inbox, ct);
        if (inbox && summary.Total == 0) { return Denied(); }
        if (!string.IsNullOrEmpty(status)) { items = items.Where(i => i.Status == status); }
        int total = string.IsNullOrEmpty(status) ? summary.Total : summary.Counts.GetValueOrDefault(status);
        List<AccessReviewItem> rows = await items.OrderBy(i => i.Id).Skip((page - 1) * 25).Take(25).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new ReviewPage(summary, total, rows.Select(i => Row(i, eligible)).ToArray()));
    }

    private async Task<IResult> CreateAsync(CreateReview body, CancellationToken ct)
    {
        if (body.DueAt.ToUnixTimeSeconds() <= clock.UtcNow.ToUnixTimeSeconds() || body.IntervalDays is < 0 or > 3650)
        { return Invalid("Choose a future due date and a recurrence between 0 and 3650 days."); }
        string? target = await ReviewInventory.TargetAsync(db, body.Scope, body.TargetId, ct);
        if (target is null) { return Invalid("Select an active application, role or group."); }
        var review = new AccessReview
        {
            Scope = body.Scope, TargetId = body.TargetId, Target = target, ReviewerId = body.ReviewerId,
            IntervalDays = body.IntervalDays, DueAt = body.DueAt.ToUnixTimeSeconds()
        };
        if (body.ReviewerId.HasValue && !await service.EligibleAsync(review, body.ReviewerId, ct))
        { return Invalid("Select an eligible reviewer or leave the review unassigned."); }
        db.AccessReviews.Add(review);
        service.Record(review, actor.AuditActorId, "Created", $"Reviewer {body.ReviewerId}");
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await this.ProgressAsync(review, [], false, ct)).Summary);
    }

    private async Task<IResult> TransitionAsync(Guid id, string action, ReviewVersion body, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (review is null || review.Revision != body.Revision) { return Changed(); }
        switch (action)
        {
            case "launch" when review.State == "draft":
                if (review.DueAt <= clock.UtcNow.ToUnixTimeSeconds() ||
                    await ReviewInventory.TargetAsync(db, review.Scope, review.TargetId, ct) != review.Target ||
                    (review.ReviewerId.HasValue && !await service.EligibleAsync(review, review.ReviewerId, ct))) { return Changed(); }
                await service.OpenAsync(review, actor.AuditActorId, ct);
                break;
            case "complete" when review.State == "open":
                if (await db.AccessReviewItems.AnyAsync(i => i.ReviewId == id && i.Status != "retained" && i.Status != "resolved", ct))
                { return Invalid("Resolve all decisions and pending removals first."); }
                review.State = "completed";
                break;
            case "cancel" when review.State is "draft" or "open":
                review.State = "cancelled";
                review.Paused = true;
                break;
            case "pause" or "resume" when review.NextRun.HasValue && review.State != "cancelled":
                review.Paused = action == "pause";
                break;
            default: return Changed();
        }
        if (action != "launch")
        {
            review.Revision++;
            service.Record(review, actor.AuditActorId, action);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private async Task<IResult> AssignAsync(Guid id, Guid itemId, ReviewAssignment body, CancellationToken ct)
    {
        AccessReview? review = await db.AccessReviews.SingleOrDefaultAsync(r => r.Id == id, ct);
        AccessReviewItem? item = await db.AccessReviewItems.SingleOrDefaultAsync(i => i.ReviewId == id && i.Id == itemId, ct);
        if (review?.State != "open" || item?.Status != "undecided" || item.Revision != body.Revision) { return Changed(); }
        if (body.ReviewerId is Guid reviewer)
        {
            if (!await service.EligibleAsync(review, reviewer, ct)) { return Invalid("Reviewer no longer eligible."); }
            await service.NotifyAsync(review, reviewer, ct);
        }
        service.Record(review, actor.AuditActorId, "Assigned", $"Item {itemId} from {item.ReviewerId} to {body.ReviewerId}");
        item.ReviewerId = body.ReviewerId;
        item.Revision++;
        review.Revision++;
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private async Task<IResult> ExportAsync(Guid id, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.AsNoTracking().Include(r => r.Items).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (review is null) { return Denied(); }
        IEnumerable<ItemCount> counts = review.Items.GroupBy(i => new { i.ReviewerId, i.Status })
            .Select(g => new ItemCount(id, g.Key.ReviewerId, g.Key.Status, g.Count()));
        (ReviewSummary summary, HashSet<Guid> eligible) = await this.ProgressAsync(review, counts, false, ct);
        ReviewRow[] rows = review.Items.OrderBy(i => i.Id).Select(i => Row(i, eligible)).ToArray();
        string key = id.ToString();
        List<ReviewEvent> events = await db.AuditLogEntries.Where(e => e.EntityType == "AccessReview" && e.EntityId == key)
            .Select(e => new ReviewEvent(e.Id, e.Timestamp, e.UserId, e.Action, e.Details)).ToListAsync(ct);
        service.Record(review, actor.AuditActorId, "Exported");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new ReviewReport(summary, rows, events.OrderBy(e => e.Timestamp).ToArray()));
    }
}
