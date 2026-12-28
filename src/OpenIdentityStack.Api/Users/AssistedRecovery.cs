using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Users;

public sealed record AssistedRecoveryRequest(string Reason);
public sealed record AssistedRecoveryResponse(string RecoveryCode);

internal static class AssistedRecovery
{
    // Run before authorization so a missing permission or client entitlement is also durably audited.
    internal static async Task AuditDenialsAsync(HttpContext context, RequestDelegate next)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName != "ResetAuthenticator")
        {
            await next(context);
            return;
        }

        bool success = false;
        try
        {
            await next(context);
            success = context.Response.StatusCode == StatusCodes.Status200OK;
        }
        finally
        {
            if (!success)
            {
                string actor = AdministrativeActorContext.ResolveAuditActorId(context.User);
                await context.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>()
                    .LogAsync(actor, "Recovery.AssistedDenied", "User", context.Request.RouteValues["id"]?.ToString() ?? "unknown",
                        $"Status {context.Response.StatusCode}");
            }
        }
    }

    internal static async Task<IResult> ResetAsync(HttpContext context, Guid id, [FromBody] AssistedRecoveryRequest request,
        [FromServices] AdministrativeMfaPolicy policy, [FromServices] IAdministrativeActorContext actors,
        [FromServices] IAdministrativeApproval approval, [FromServices] OpenIdentityStackDbContext db,
        [FromServices] LocalFactors factors, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (id == policy.EmergencyUserId || actors.Current is not { IsHuman: true } actor || actor.UserId.Value == id ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 250 || request.Reason.Any(char.IsControl))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        await approval.CaptureAuthorityAsync(ct);
        Result approved = await approval.RequireAsync("User.ResetAuthenticator", id.ToString(), cancellationToken: ct);
        if (approved.IsFailure) { return Common.ErrorResultMapper.ToErrorResult(approved.Error); }

        User? target = await db.Users.SingleOrDefaultAsync(user => user.Id == new UserId(id), ct);
        if (target is null || !target.CanAuthenticate() || !target.HasPassword() || !target.MfaEnabled)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        string[]? codes = await factors.IssueCodesAsync(target, actor.UserId.Value.ToString(), request.Reason.Trim(), ct);
        return codes is null
            ? Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Account credentials changed during approval.")
            : Results.Ok(new AssistedRecoveryResponse(codes[0]));
    }
}
