using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Users;

public sealed record InvitationRequest(string Email, string DisplayName);
public sealed record OnboardingStatus(Guid Id, string DisplayName, string State, DateTimeOffset? ExpiresAt);

internal static class OnboardingEndpoints
{
    private sealed record OnboardingOperation(string Name);

    internal static void MapOnboarding(this RouteGroupBuilder group)
    {
        group.MapPost("invitations", InviteAsync).WithName("InviteUser")
            .WithMetadata(new OnboardingOperation("Invite"))
            .RequireAuthorization(Permissions.Users.Read, Permissions.Users.Write)
            .Produces<OnboardingStatus>().Produces(400).Produces(409);
        group.MapGet("{id:guid}/onboarding", ReadAsync).WithName("GetOnboarding")
            .RequireAuthorization(Permissions.Users.Read).Produces<OnboardingStatus>().Produces(404);
        group.MapPost("{id:guid}/invitations/{operation}", UpdateAsync).WithName("UpdateInvitation")
            .WithMetadata(new OnboardingOperation("Invitation"))
            .RequireAuthorization(Permissions.Users.Read, Permissions.Users.Write)
            .Produces(204).Produces(400).ProducesProblem(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
        group.MapPost("{id:guid}/require-password-change", RequireAsync).WithName("RequirePasswordChange")
            .WithMetadata(new OnboardingOperation("RequirePasswordChange"))
            .RequireAuthorization(Permissions.Users.Read, Permissions.Users.ResetPassword)
            .Produces(204).ProducesProblem(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
    }

    // Authorization failures short-circuit before endpoint filters. Use a new
    // scope so even a failed or rolled-back save cannot discard the denial.
    internal static async Task AuditDeniedAsync(HttpContext context, RequestDelegate next)
    {
        OnboardingOperation? operation = context.GetEndpoint()?.Metadata.GetMetadata<OnboardingOperation>();
        await next(context);
        if (operation is not null && context.Response.StatusCode >= 400)
        {
            await context.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>().LogAsync(
                AdministrativeActorContext.ResolveAuditActorId(context.User), $"Account.{operation.Name}Denied",
                "User", context.Request.RouteValues["id"]?.ToString() ?? "new", null, CancellationToken.None);
        }
    }

    private static async Task<IResult> InviteAsync(InvitationRequest request, [FromServices] OpenIdentityStackDbContext db,
        [FromServices] AccountMail mail, [FromServices] IDateTimeProvider clock, [FromServices] IAuditLog audit,
        [FromServices] IAdministrativeActorContext actor, CancellationToken ct)
    {
        Result<User> invited = User.Invite(request.Email, request.DisplayName, clock);
        if (invited.IsFailure) { return TypedResults.BadRequest(); }
        User user = invited.Value;
        if (await db.Users.AnyAsync(u => u.NormalizedEmail == user.NormalizedEmail, ct)) { return TypedResults.Conflict(); }
        if (!await mail.IssueAsync(user, AccountPurpose.Invitation, user.Email, ct)) { return TypedResults.Conflict(); }
        db.Users.Add(user);
        try { await audit.LogAsync(actor.AuditActorId, "Account.Invited", "User", user.Id.Value.ToString(), null, ct); }
        catch (DbUpdateException) { return TypedResults.Conflict(); }
        return await ReadAsync(user.Id.Value, db, clock, ct);
    }

    private static async Task<IResult> ReadAsync(Guid id, [FromServices] OpenIdentityStackDbContext db, [FromServices] IDateTimeProvider clock, CancellationToken ct)
    {
        var subject = new UserId(id);
        User? user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == subject, ct);
        if (user is null) { return TypedResults.NotFound(); }
        AccountAction? action = await db.AccountActions.AsNoTracking().SingleOrDefaultAsync(
            a => a.UserId == subject && a.Purpose == AccountPurpose.Invitation, ct);
        string state = action is null ? user.RequiresPasswordChange ? "Change required" :
            user.Status == UserStatus.PendingVerification && !user.HasPassword() ? "Cancelled" : "No pending invitation" :
            action.ExpiresAt > clock.UtcNow.ToUnixTimeSeconds() ? "Pending" : "Expired";
        return TypedResults.Ok(new OnboardingStatus(id, user.DisplayName, state,
            action is null ? null : DateTimeOffset.FromUnixTimeSeconds(action.ExpiresAt)));
    }

    private static async Task<IResult> UpdateAsync(Guid id, string operation, [FromServices] OpenIdentityStackDbContext db,
        [FromServices] AccountMail mail, [FromServices] IAdministrativeActorContext actor, [FromServices] IAdministrativeApproval approval, [FromServices] IAuditLog audit, CancellationToken ct)
    {
        if (operation is not ("resend" or "cancel")) { return TypedResults.BadRequest(); }
        await approval.CaptureAuthorityAsync(ct);
        var subject = new UserId(id);
        User? user = await db.Users.SingleOrDefaultAsync(u => u.Id == subject, ct);
        AccountAction? action = await db.AccountActions.SingleOrDefaultAsync(a => a.UserId == subject && a.Purpose == AccountPurpose.Invitation, ct);
        if (user is null || action is null || user.Status != UserStatus.PendingVerification || user.HasPassword() ||
            user.UpstreamIdentities.Count != 0 || user.Email != action.Destination) { return TypedResults.Conflict(); }
        Result allowed = await approval.RequireForUserAccessAsync(subject, "Account.UpdateInvitation", ct);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        if (operation == "cancel") { db.AccountActions.Remove(action); }
        else if (!await mail.IssueAsync(user, AccountPurpose.Invitation, user.Email, ct))
        {
            return TypedResults.Conflict();
        }
        try
        {
            await audit.LogAsync(actor.AuditActorId, operation == "resend" ? "Account.InvitationResent" : "Account.InvitationCancelled",
                "User", id.ToString(), null, ct);
        }
        catch (DbUpdateException) { return TypedResults.Conflict(); }
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RequireAsync(Guid id, [FromServices] OpenIdentityStackDbContext db, [FromServices] IDateTimeProvider clock,
        [FromServices] IAdministrativeActorContext actor, [FromServices] IAdministrativeApproval approval, [FromServices] IAuditLog audit, [FromServices] AdministrativeMfaPolicy policy,
        CancellationToken ct)
    {
        await approval.CaptureAuthorityAsync(ct);
        var subject = new UserId(id);
        User? user = await db.Users.SingleOrDefaultAsync(u => u.Id == subject, ct);
        if (user is null || policy.EmergencyUserId == id) { return TypedResults.Conflict(); }
        Result allowed = await approval.RequireForUserAccessAsync(subject, "Account.RequirePasswordChange", ct);
        if (allowed.IsFailure) { return ErrorResultMapper.ToErrorResult(allowed.Error); }
        if (user.RequirePasswordChange(clock).IsFailure) { return TypedResults.Conflict(); }
        try
        {
            await AccountCredentialChanges.TerminateAsync(db, user, clock, ct);
            await audit.LogAsync(actor.AuditActorId, "Account.PasswordChangeRequired", "User", id.ToString(), null, ct);
        }
        catch (DbUpdateException) { return TypedResults.Conflict(); }
        return TypedResults.NoContent();
    }
}
