using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Resources;

namespace OpenIdentityStack.Api.Applications;

internal static class ResourceAccessApi
{
    public static void MapResourceAccessApi(this RouteGroupBuilder group)
    {
        group = group.MapGroup(string.Empty);
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ResourceAccessConflictException)
            {
                return TypedResults.Problem(statusCode: 409, title: "Resource access changed", detail: "Reload before saving.",
                    extensions: new Dictionary<string, object?> { ["code"] = "Conflict.ResourceAccess.Conflict" });
            }
        });
        RouteGroupBuilder access = group.MapGroup(string.Empty)
            .RequireAuthorization(Permissions.Applications.Read, Permissions.Users.Read, Permissions.Roles.Read,
                Permissions.Groups.Read, Permissions.ApplicationPermissions.Read);
        RouteGroupBuilder inventory = access.MapGroup("resources/{resourceId:guid}/effective-access");
        inventory.MapGet("", EffectiveAccessApi.ListAsync)
            .Produces<EffectiveAccessReport>().ProducesProblem(400).ProducesProblem(409).WithName("ListEffectiveAccess");
        inventory.MapPost("export", EffectiveAccessApi.ExportAsync)
            .Produces<EffectiveAccessReport>().ProducesProblem(400).ProducesProblem(409).WithName("ExportEffectiveAccess");
        RouteGroupBuilder explorer = access.MapGroup("{id:guid}/resources/{resourceId:guid}");
        explorer.MapGet("access-preview", async (Guid id, Guid resourceId, [FromQuery] Guid userId,
            [FromQuery] string change, [FromQuery] Guid targetId, AccessPreviewService service, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await service.PreviewAsync(id, resourceId, new UserId(userId), change, targetId, ct));
        }).Produces<AccessPreview>().WithName("PreviewDelegatedAccess");
        explorer.MapGet("access-explanation", async (Guid id, Guid resourceId, [FromQuery] Guid userId,
            IAccessExplorer service, HttpResponse response, CancellationToken ct) =>
        {
            response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await service.ExplainAsync(id, resourceId, new UserId(userId), ct));
        })
            .Produces<AccessExplanation>().WithName("ExplainDelegatedAccess");
        group.MapGet("resources", async (ResourceAccessWorkflow workflow, CancellationToken ct) => TypedResults.Ok(await workflow.ListResourcesAsync(ct)))
            .RequireAuthorization(Permissions.Applications.Read).Produces<IReadOnlyList<ProtectedResourceDto>>().WithName("ListProtectedResources");
        group.MapPost("resources", async (ResourceConfiguration request, ResourceAccessWorkflow workflow, ClaimsPrincipal user, CancellationToken ct) =>
            ToResult(await workflow.SaveResourceAsync(null, request, Actor(user), ct)))
            .RequireAuthorization(Permissions.Applications.Write).Produces<ProtectedResourceDto>().Produces<ProblemDetails>(400).Produces<ProblemDetails>(403).Produces<ProblemDetails>(409).WithName("CreateProtectedResource");
        group.MapPut("resources/{resourceId:guid}", async (Guid resourceId, ResourceConfiguration request, ResourceAccessWorkflow workflow, ClaimsPrincipal user, CancellationToken ct) =>
            ToResult(await workflow.SaveResourceAsync(resourceId, request, Actor(user), ct)))
            .RequireAuthorization(Permissions.Applications.Write).Produces<ProtectedResourceDto>().Produces<ProblemDetails>(400).Produces<ProblemDetails>(403).Produces<ProblemDetails>(409).WithName("ConfigureProtectedResource");
        group.MapGet("{id:guid}/resource-grants", async (Guid id, ResourceAccessWorkflow workflow, CancellationToken ct) => TypedResults.Ok(await workflow.ListGrantsAsync(id, ct)))
            .RequireAuthorization(Permissions.Applications.Read).Produces<IReadOnlyList<ClientResourceGrantDto>>().WithName("ListClientResourceGrants");
        group.MapPut("{id:guid}/resource-grants/{resourceId:guid}", async (Guid id, Guid resourceId, ClientResourceGrantConfiguration request, ResourceAccessWorkflow workflow, ClaimsPrincipal user, CancellationToken ct) =>
            ToResult(await workflow.SaveGrantAsync(id, resourceId, request, Actor(user), ct)))
            .RequireAuthorization(Permissions.Applications.Write).Produces<ClientResourceGrantDto>().Produces<ProblemDetails>(400).Produces<ProblemDetails>(403).Produces<ProblemDetails>(409).WithName("ConfigureClientResourceGrant");
        group.MapDelete("{id:guid}/resource-grants/{resourceId:guid}", async (Guid id, Guid resourceId, [FromQuery] long expectedRevision, ResourceAccessWorkflow workflow, ClaimsPrincipal user, CancellationToken ct) =>
            ToResult(await workflow.RevokeGrantAsync(id, resourceId, expectedRevision, Actor(user), ct)))
            .RequireAuthorization(Permissions.Applications.Write).Produces(204).Produces<ProblemDetails>(400).Produces<ProblemDetails>(403).Produces<ProblemDetails>(409).WithName("RevokeClientResourceGrant");
    }

    private static string Actor(ClaimsPrincipal principal) => Authorization.AdministrativeActorContext.ResolveAuditActorId(principal);
    private static IResult ToResult<T>(Result<T> result)
    {
        if (result.IsSuccess) { return TypedResults.Ok(result.Value); }
        int status = result.Error.Code.StartsWith("Forbidden.", StringComparison.Ordinal) ? 403
            : result.Error.Code.StartsWith("Conflict.", StringComparison.Ordinal) ? 409 : 400;
        return TypedResults.Problem(statusCode: status, title: "Resource access request rejected", detail: result.Error.Description,
            extensions: new Dictionary<string, object?> { ["code"] = result.Error.Code });
    }
    private static IResult ToResult(Result result)
    {
        if (result.IsSuccess) { return TypedResults.NoContent(); }
        int status = result.Error.Code.StartsWith("Forbidden.", StringComparison.Ordinal) ? 403
            : result.Error.Code.StartsWith("Conflict.", StringComparison.Ordinal) ? 409 : 400;
        return TypedResults.Problem(statusCode: status, title: "Resource access request rejected", detail: result.Error.Description,
            extensions: new Dictionary<string, object?> { ["code"] = result.Error.Code });
    }
}
