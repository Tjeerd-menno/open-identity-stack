using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups.Commands;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Application.Roles.Commands;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Resources;

namespace OpenIdentityStack.Api.Admin;

public sealed record ReviewPreview(ReviewEvidence Snapshot, ReviewEvidence? Current, bool Stale);

internal sealed partial class AccessReviewsApi
{
    private async Task<ReviewPreview> InspectAsync(AccessReviewItem item, CancellationToken ct)
    {
        ReviewEvidence snapshot = AccessReviewService.Evidence(item);
        List<ReviewEvidence> inventory = await ReviewInventory.ReadAsync(db, clock.UtcNow, ct);
        ReviewEvidence? current = inventory.SingleOrDefault(snapshot.SameAssignment);
        return new(snapshot, current, JsonSerializer.Serialize(current) != item.Snapshot);
    }

    private async Task<IResult> PreviewAsync(Guid id, Guid itemId, CancellationToken ct)
    {
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.State == "open", ct);
        AccessReviewItem? item = await db.AccessReviewItems.AsNoTracking().SingleOrDefaultAsync(i =>
            i.ReviewId == id && i.Id == itemId && i.ReviewerId == this.User, ct);
        if (review is null || item is null || !await service.EligibleAsync(review, this.User, ct)) { return Denied(); }
        ReviewPreview preview = await this.InspectAsync(item, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(preview.Current?.InScope(review) == false ? preview with { Current = null } : preview);
    }

    private async Task<IResult> DecideAsync(Guid id, Guid itemId, ReviewDecision body, CancellationToken ct)
    {
        if (body.Decision is not ("retain" or "revoke") || string.IsNullOrWhiteSpace(body.Reason) ||
            body.Reason.Length > 500 || body.Reason.Any(char.IsControl))
        { return Invalid("Select retain or revoke and enter a single-line reason of up to 500 characters."); }

        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.SingleOrDefaultAsync(r => r.Id == id && r.State == "open", ct);
        AccessReviewItem? item = await db.AccessReviewItems.SingleOrDefaultAsync(i =>
            i.ReviewId == id && i.Id == itemId && i.ReviewerId == this.User, ct);
        if (review is null || item is null || !await service.EligibleAsync(review, this.User, ct)) { return Denied(); }
        if (item.DecidedBy == this.User && item.Decision == body.Decision && item.Reason == body.Reason.Trim()) { return TypedResults.NoContent(); }
        if (item.Status != "undecided" || item.Revision != body.Revision) { return Changed(); }
        ReviewPreview preview = await this.InspectAsync(item, ct);
        if (preview.Stale) { return Changed(); }

        item.DecidedBy = this.User;
        item.DecidedAt = clock.UtcNow.ToUnixTimeSeconds();
        item.Decision = body.Decision;
        item.Reason = body.Reason.Trim();
        item.Status = body.Decision == "retain" ? "retained" :
            preview.Snapshot.Protected || preview.Snapshot.Source is "scim" or "oidc" ? "external" : "pending";
        item.Revision++;
        review.Revision++;
        service.Record(review, actor.AuditActorId, "Decided", $"Item {itemId} {item.Decision}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private async Task<bool> StillAssignedAsync(ReviewEvidence evidence, CancellationToken ct)
    {
        var user = new UserId(evidence.PrincipalId);
        Guid target = evidence.AssignmentId;
        return evidence.Source switch
        {
            "scim" or "oidc" => await db.DirectoryGroups.AnyAsync(g => g.Id == target &&
                (g.Members.Any(m => m.UserId == user) || g.Contributions.Any(m => m.UserId == user)), ct),
            "manual" => await db.Set<GroupMembership>().AnyAsync(m => m.GroupId == new GroupId(target) && m.UserId == user, ct),
            "application" => await db.ClientResourceGrants.AnyAsync(g => g.Id == target, ct),
            "direct" => await db.RoleAssignments.IgnoreQueryFilters().AnyAsync(a => a.UserId == user && a.RoleId == new RoleId(target), ct),
            _ => true
        };
    }

    private async Task<IResult> ApplyAsync(Guid id, Guid itemId, ReviewVersion body, HttpContext context, CancellationToken ct)
    {
        await approval.CaptureAuthorityAsync(ct);
        AccessReviewItem? request = await db.AccessReviewItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == itemId && i.ReviewId == id, ct);
        if (request?.Decision != "revoke") { return Changed(); }
        if (request.Status == "resolved") { return TypedResults.NoContent(); }
        if (request.Revision != body.Revision) { return Changed(); }
        ReviewEvidence evidence = AccessReviewService.Evidence(request);
        bool external = request.Status == "external";
        IServiceProvider services = context.RequestServices;
        if (!external)
        {
            string permission = evidence.Source switch
            {
                "manual" => Permissions.Groups.ManageMembers,
                "application" => Permissions.Applications.Write,
                _ => Permissions.Roles.Assign
            };
            if (!(await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User, null, permission)).Succeeded)
            { return Denied(); }
            Result granted = await approval.RequireAsync("AccessReview.Remove", itemId.ToString(), cancellationToken: ct);
            if (granted.IsFailure) { return ErrorResultMapper.ToErrorResult(granted.Error); }
        }

        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        AccessReview? review = await db.AccessReviews.SingleOrDefaultAsync(r => r.Id == id && r.State == "open", ct);
        AccessReviewItem? item = await db.AccessReviewItems.SingleOrDefaultAsync(i => i.Id == itemId && i.ReviewId == id, ct);
        if (review is null || item is null || item.Revision != body.Revision) { return Changed(); }
        if (external)
        {
            if (await this.StillAssignedAsync(evidence, ct)) { return Changed(); }
        }
        else
        {
            if ((await this.InspectAsync(item, ct)).Stale)
            {
                item.Status = "failed";
                item.Outcome = "Assignment or impact changed. Reassess in a new review.";
                item.Revision++;
                review.Revision++;
                service.Record(review, actor.AuditActorId, "Failed", $"Item {itemId} changed");
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Changed();
            }
            var user = new UserId(evidence.PrincipalId);
            Result removed = evidence.Source switch
            {
                "direct" => await services.GetRequiredService<IUnassignRoleUseCase>().ExecuteAsync(
                    new(user, new RoleId(evidence.AssignmentId), actor.AuditActorId), ct),
                "manual" => await services.GetRequiredService<IRemoveUserFromGroupUseCase>().ExecuteAsync(
                    new(new GroupId(evidence.AssignmentId), user), ct),
                "application" => await services.GetRequiredService<ResourceAccessWorkflow>().RevokeGrantAsync(
                    evidence.PrincipalId, evidence.Effects[0].ResourceId, evidence.Stamp, actor.AuditActorId, ct),
                _ => throw new InvalidOperationException("Unsupported assignment source.")
            };
            if (removed.IsFailure) { return ErrorResultMapper.ToErrorResult(removed.Error); }
            if (await this.StillAssignedAsync(evidence, ct)) { return Changed(); }
        }

        List<ReviewEvidence> current = await ReviewInventory.ReadAsync(db, clock.UtcNow, ct);
        string[] retained = current.Where(e => e.PrincipalId == evidence.PrincipalId && (e.Source == "application") == (evidence.Source == "application"))
            .SelectMany(e => e.Permissions).Intersect(evidence.Permissions).Order(StringComparer.Ordinal).ToArray();
        item.Outcome = (external ? "Verified at source." : "Removed.") + " Remaining permissions: " +
            (retained.Length == 0 ? "none" : string.Join(", ", retained));
        item.Status = "resolved";
        item.Revision++;
        review.Revision++;
        service.Record(review, actor.AuditActorId, "Resolved", $"Item {itemId}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
