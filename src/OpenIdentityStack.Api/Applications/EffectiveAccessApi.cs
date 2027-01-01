using Microsoft.AspNetCore.Mvc;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Resources;

namespace OpenIdentityStack.Api.Applications;

internal static class EffectiveAccessApi
{
    internal static async Task<IResult> ListAsync([AsParameters] EffectiveAccessFilter filter, int? page,
        int? pageSize, string? revision, [FromServices] IEffectiveAccessReader reader, HttpResponse response, CancellationToken ct)
    {
        response.Headers.CacheControl = "no-store";
        if (!filter.IsValid || page is < 1 or > 10000000 || pageSize is < 1 or > 100)
        {
            return TypedResults.Problem(statusCode: 400, title: "Choose a concrete permission and valid filters and page.");
        }
        EffectiveAccessReport result = await reader.ReadAsync(filter, page ?? 1, pageSize ?? 25, ct);
        if (revision is not null && revision != result.Revision) { return TypedResults.Problem(statusCode: 409, title: "Access changed. Refresh the inventory."); }
        return TypedResults.Ok(result);
    }

    internal static async Task<IResult> ExportAsync([AsParameters] EffectiveAccessFilter filter, string revision,
        [FromServices] IEffectiveAccessReader reader, [FromServices] IAuditLog audit, HttpContext context, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!filter.IsValid || string.IsNullOrWhiteSpace(revision))
        {
            return TypedResults.Problem(statusCode: 400, title: "Select a valid inventory before exporting.");
        }
        EffectiveAccessReport result = await reader.ReadAsync(filter, null, 0, ct);
        if (result.Blocker is not null || revision != result.Revision) { return TypedResults.Problem(statusCode: 409, title: "Access changed. Refresh the inventory."); }
        await audit.LogAsync(Authorization.AdministrativeActorContext.ResolveAuditActorId(context.User),
            "EffectiveAccess.Exported", "ProtectedResource", filter.ResourceId.ToString(),
            $"Revision {revision}, {result.TotalCount} principals", CancellationToken.None);
        return TypedResults.Ok(result);
    }

    internal static async Task AuditExportDenialAsync(HttpContext context, RequestDelegate next)
    {
        await next(context);
        if (context.Response.StatusCode is not (401 or 403) ||
            context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName != "ExportEffectiveAccess") { return; }
        using IServiceScope scope = context.RequestServices.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLog>().LogAsync(
            Authorization.AdministrativeActorContext.ResolveAuditActorId(context.User), "EffectiveAccess.ExportDenied",
            "ProtectedResource", context.Request.RouteValues["resourceId"]!.ToString()!, cancellationToken: CancellationToken.None);
    }
}
