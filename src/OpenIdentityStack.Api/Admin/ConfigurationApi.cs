using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;

namespace OpenIdentityStack.Api.Admin;

public sealed record GroupConfigurationRow(Guid Id, string Name, string Description, long Revision, bool Protected);
public sealed record ProviderConfigurationRow(Guid Id, string Name, string DisplayName, long Revision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GroupDescriptionChange(string Name, string Description, [property: JsonRequired] long ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProviderLabelChange(string Name, string DisplayName, [property: JsonRequired] long ExpectedRevision);

internal static class ConfigurationApi
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder api = endpoints.MapGroup("/api/admin").WithTags("Portable configuration");
        api.MapGet("groups/configuration", ListGroupsAsync).RequireAuthorization(Permissions.Groups.Read)
            .WithName("ListGroupConfiguration");
        api.MapGet("providers/configuration", ListProvidersAsync).RequireAuthorization(Permissions.Providers.Read)
            .WithName("ListProviderConfiguration");
        api.MapPut("groups/{id:guid}/configuration", UpdateGroupAsync).RequireAuthorization(Permissions.Groups.Write)
            .Produces(204).Produces(400).Produces(403).Produces(409).WithName("UpdateGroupConfiguration");
        api.MapPut("providers/{id:guid}/configuration", UpdateProviderAsync).RequireAuthorization(Permissions.Providers.Write)
            .Produces(204).Produces(400).Produces(403).Produces(409).WithName("UpdateProviderConfiguration");
    }

    private static async Task<HashSet<GroupId>> ProtectedGroupsAsync(OpenIdentityStackDbContext db, CancellationToken ct)
    {
        HashSet<GroupId> groups = await DirectoryAccess.ManagementGroupsAsync(db, ct);
        groups.UnionWith(await db.DirectoryGroups.Where(g => g.LocalId != null).Select(g => g.LocalId!.Value).ToListAsync(ct));
        return groups;
    }

    private static async Task<GroupConfigurationRow[]> ListGroupsAsync(OpenIdentityStackDbContext db, CancellationToken ct)
    {
        HashSet<GroupId> excluded = await ProtectedGroupsAsync(db, ct);
        var groups = await db.Groups.Select(g => new { g.Id, g.Name, g.Description, g.Revision }).ToListAsync(ct);
        return groups.Select(g => new GroupConfigurationRow(g.Id.Value, g.Name, g.Description ?? "", g.Revision, excluded.Contains(g.Id))).ToArray();
    }

    private static async Task<ProviderConfigurationRow[]> ListProvidersAsync(OpenIdentityStackDbContext db, CancellationToken ct) =>
        await db.UpstreamProviders.Select(p => new ProviderConfigurationRow(p.Id.Value, p.Name, p.DisplayName, p.Revision)).ToArrayAsync(ct);

    private static async Task<IResult> UpdateGroupAsync(Guid id, GroupDescriptionChange change, OpenIdentityStackDbContext db,
        IAdministrativeAuthoritySnapshot authority, IDateTimeProvider clock, CancellationToken ct)
    {
        if (change.Description is null || change.Description.Any(char.IsControl)) { return TypedResults.BadRequest(); }
        await authority.CaptureAsync(ct);
        var groupId = new GroupId(id);
        if ((await ProtectedGroupsAsync(db, ct)).Contains(groupId)) { return TypedResults.StatusCode(403); }
        Group? group = await db.Groups.SingleOrDefaultAsync(g => g.Id == groupId, ct);
        if (group is null || group.Name != change.Name || group.Revision != change.ExpectedRevision) { return TypedResults.Conflict(); }
        Result result = group.Update(group.Name, change.Description, clock);
        if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> UpdateProviderAsync(Guid id, ProviderLabelChange change, OpenIdentityStackDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(change.DisplayName) || change.DisplayName.Length > 256 || change.DisplayName.Any(char.IsControl))
        { return TypedResults.BadRequest(); }
        var providerId = UpstreamProviderId.From(id);
        UpstreamProvider? provider = await db.UpstreamProviders.SingleOrDefaultAsync(p => p.Id == providerId, ct);
        if (provider is null || provider.Name != change.Name || provider.Revision != change.ExpectedRevision) { return TypedResults.Conflict(); }
        Result result = provider.UpdateDisplayName(change.DisplayName);
        if (result.IsFailure) { return ErrorResultMapper.ToErrorResult(result.Error); }
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    internal static async Task AuditDenialsAsync(HttpContext context, RequestDelegate next)
    {
        string? operation = context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
        if (operation is not ("UpdateApplicationConfiguration" or "UpdateRoleConfiguration" or
            "UpdateGroupConfiguration" or "UpdateProviderConfiguration"))
        {
            await next(context);
            return;
        }

        try { await next(context); }
        catch (DbUpdateConcurrencyException) when (!context.Response.HasStarted)
        {
            await TypedResults.Problem(statusCode: 409, title: "Configuration changed. Reload and review the current revision.").ExecuteAsync(context);
        }
        bool denied = context.Response.StatusCode is 401 or 403 or 409;
        if (!denied && (context.Response.StatusCode is not (200 or 204) || operation == "UpdateApplicationConfiguration")) { return; }
        await context.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>().LogAsync(
            AdministrativeActorContext.ResolveAuditActorId(context.User), denied ? "Configuration.Denied" : "Configuration.Updated", operation,
            context.Request.RouteValues["id"]!.ToString()!, $"HTTP {context.Response.StatusCode}", CancellationToken.None);
    }
}
