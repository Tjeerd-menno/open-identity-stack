using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Roles.Commands;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Infrastructure.Persistence;
using SharedKernel;

namespace OpenIdentityStack.Api.Admin;

public sealed record PendingAccessRequest(Guid Id, Guid UserId, string Email, Guid RoleId, string Role,
    int DurationMinutes, string Justification, DateTimeOffset RequestedAt, bool IsOwn);

internal static class AccessRequestsApi
{
    public static void MapAccessRequestsApi(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/access-requests")
            .WithTags("Access requests")
            .RequireAuthorization(Permissions.Users.Read, Permissions.Roles.Read, Permissions.Roles.Assign);
        group.MapGet("", ListAsync).WithName("ListAccessRequests").Produces<PendingAccessRequest[]>();
        group.MapPost("/{id:guid}/{decision}", ReviewAsync).WithName("ReviewAccessRequest")
            .Produces(204).Produces(404).Produces(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
    }

    private static async Task<IResult> ListAsync(OpenIdentityStackDbContext db, HttpResponse response,
        IAdministrativeActorContext actor, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        var rows = await (from item in db.RoleAccessRequests.AsNoTracking()
                          join user in db.Users on item.UserId equals user.Id
                          join role in db.Roles on item.RoleId equals role.Id
                          where item.Approved == null
                          select new { Item = item, user.Email, role.DisplayName }).ToListAsync(ct);
        return TypedResults.Ok(rows.OrderBy(row => row.Item.RequestedAt).Select(row =>
            new PendingAccessRequest(row.Item.Id, row.Item.UserId.Value, row.Email, row.Item.RoleId.Value,
                row.DisplayName, row.Item.DurationMinutes, row.Item.Justification, row.Item.RequestedAt,
                row.Item.UserId == actor.Current?.UserId)).ToArray());
    }

    private static async Task<IResult> ReviewAsync(Guid id, string decision, OpenIdentityStackDbContext db,
        [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
        [FromServices] IAdministrativeActorContext actor, [FromServices] IAdministrativeApproval approval,
        [FromServices] IAssignRoleUseCase assign, [FromServices] IGetUserEffectiveRolesQueryHandler roles,
        [FromServices] IAuditLog audit, CancellationToken ct)
    {
        if (decision is not ("approve" or "deny")) { return TypedResults.BadRequest(); }
        await approval.CaptureAuthorityAsync(ct);
        RoleAccessRequest? item = await db.RoleAccessRequests.SingleOrDefaultAsync(row => row.Id == id, ct);
        if (item is null) { return TypedResults.NotFound(); }
        if (item.Approved.HasValue) { return TypedResults.Conflict(); }
        string reviewer = actor.AuditActorId;
        if (actor.Current?.UserId == item.UserId)
        {
            await audit.LogAsync(reviewer, "AccessRequest.ReviewBlocked", "AccessRequest", id.ToString(),
                "Self-review is prohibited.", CancellationToken.None);
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Another administrator must review this request.");
        }

        try
        {
            if (decision == "approve")
            {
                Result<IReadOnlyList<RoleDto>> effective = await roles.HandleAsync(item.UserId, ct);
                if (effective.IsFailure) { return ErrorResultMapper.ToErrorResult(effective.Error); }
                if (effective.Value.Any(role => role.Id == item.RoleId.Value))
                {
                    return TypedResults.Problem(statusCode: 409, title: "The requester already holds this role.");
                }

                var command = new AssignRoleCommand(item.UserId, item.RoleId, reviewer, item.DurationMinutes, item.Justification)
                {
                    Request = item
                };
                Result result = await assign.ExecuteAsync(command, ct);
                if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
            }
            else
            {
                Result result = await approval.RequireAsync("AccessRequest.Deny", id.ToString(), cancellationToken: ct);
                if (result.IsFailure)
                {
                    await audit.LogAsync(reviewer, "AccessRequest.ReviewBlocked", "AccessRequest", id.ToString(),
                        result.Error.Code, CancellationToken.None);
                    return ErrorResultMapper.ToErrorResult(result.Error);
                }

                item.Review(reviewer, DateTimeOffset.UtcNow, null);
                await db.SaveChangesAsync(ct);
                await approval.RecordOutcomeAsync(true, ct);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Conflict();
        }

        await audit.LogAsync(reviewer, decision == "approve" ? "AccessRequest.Approved" : "AccessRequest.Denied",
            "AccessRequest", id.ToString(), $"User: {item.UserId.Value}, Role: {item.RoleId.Value}", CancellationToken.None);
        return TypedResults.NoContent();
    }
}
