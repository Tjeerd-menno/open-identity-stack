using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using OpenIdentityStack.Infrastructure.Persistence.Roles;

namespace OpenIdentityStack.Api.Provisioning;

public sealed record DirectoryMappingRequest(Guid? LocalGroupId, string? Revision = null);
public sealed record DirectoryMembershipChange(Guid UserId, Guid? AddGroup, Guid? RemoveGroup, string[] Added, string[] Removed, string[] Retained);
public sealed record DirectoryPreview(string Revision, string? Conflict, string[] Permissions, DirectoryMembershipChange[] Changes);
public sealed record DirectoryItem(Guid Id, string Source, string ExternalId, string DisplayName, Guid? LocalGroupId, long Revision);
public sealed record DirectoryTarget(Guid Id, string Name);
public sealed record DirectoryInventory(DirectoryItem[] Groups, DirectoryTarget[] Targets, string[] Sources);
public sealed record DirectoryHistory(DateTimeOffset? LastSuccess, ProvisioningEvent[] Events);

internal sealed partial class ProvisioningApi
{
    internal static async Task AuditManagementDenialAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/api/admin/provisioning")) { await next(context); return; }
        context.Response.Headers.CacheControl = "no-store";
        string correlation = Guid.NewGuid().ToString("N");
        context.Response.Headers["X-Correlation-ID"] = correlation;
        await next(context);
        if (context.Response.StatusCode is not (401 or 403) || context.Items.ContainsKey(typeof(ProvisioningApi))) { return; }
        // Authorization middleware may have denied the request before the mapping handler ran.
        using IServiceScope scope = context.RequestServices.CreateScope();
        ProvisioningApi api = scope.ServiceProvider.GetRequiredService<ProvisioningApi>();
        OpenIdentityStackDbContext store = scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>();
        _ = Guid.TryParse(context.Request.RouteValues["id"]?.ToString(), out Guid id);
        DirectoryGroup? group = await store.DirectoryGroups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, CancellationToken.None);
        api.Record(group?.Source ?? "unknown", AdministrativeActorContext.ResolveAuditActorId(context.User),
            $"Admin {context.Request.Method} {id} revision {group?.Revision}", context.Response.StatusCode,
            "Check administrative access and the required permission set.", correlation);
        await store.SaveChangesAsync(CancellationToken.None);
    }

    internal static void MapManagement(WebApplication app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/admin/provisioning").WithTags("Provisioning")
            .RequireAuthorization(Permissions.Users.Read, Permissions.Groups.Read, Permissions.Roles.Read, Permissions.AuditLogs.Read);
        group.MapGet("", (ProvisioningApi api, CancellationToken ct) => api.InventoryAsync(ct))
            .WithName("GetDirectoryInventory").Produces<DirectoryInventory>();
        group.MapGet("/history", (string source, string? correlation, ProvisioningApi api, CancellationToken ct) =>
            api.HistoryAsync(source, correlation, ct)).WithName("GetDirectoryHistory").Produces<DirectoryHistory>();
        group.MapPost("/{id:guid}/preview", (Guid id, DirectoryMappingRequest request, ProvisioningApi api,
            CancellationToken ct) => api.MappingAsync(id, request, null, null, ct))
            .RequireAuthorization(Permissions.ApplicationPermissions.Read)
            .WithName("PreviewDirectoryMapping").Produces<DirectoryPreview>().Produces(404);
        group.MapPost("/{id:guid}/apply", (Guid id, DirectoryMappingRequest request, ProvisioningApi api,
            [FromHeader(Name = AdministrativeActorContext.ApprovalHeader)] string? administrativeApproval,
            IAdministrativeApproval approval, IAdministrativeActorContext actor, HttpContext http, CancellationToken ct) =>
        {
            http.Items[typeof(ProvisioningApi)] = true;
            return api.MappingAsync(id, request, approval, actor, ct, http.Response.Headers["X-Correlation-ID"].ToString());
        })
            .RequireAuthorization(Permissions.ApplicationPermissions.Read, Permissions.Groups.ManageMembers, Permissions.Groups.Write, Permissions.Roles.Assign)
            .WithName("ApplyDirectoryMapping").Produces<DirectoryPreview>().Produces(404).Produces(409)
            .Produces<AdministrativeApprovalProblemDetails>(403, "application/problem+json");
    }

    private async Task<DirectoryInventory> InventoryAsync(CancellationToken ct)
    {
        DirectoryGroup[] groups = await db.DirectoryGroups.AsNoTracking().OrderBy(x => x.Source).ThenBy(x => x.ExternalId).ToArrayAsync(ct);
        DirectoryTarget[] targets = await db.Groups.AsNoTracking().OrderBy(x => x.Name).Select(x => new DirectoryTarget(x.Id.Value, x.Name)).ToArrayAsync(ct);
        return new(groups.Select(x => new DirectoryItem(x.Id, x.Source, x.ExternalId, x.DisplayName, x.LocalId?.Value, x.Revision)).ToArray(),
            targets, DirectorySource.Read(configuration).Select(x => x.Id).Concat(groups.Select(g => g.Source)).Append("unknown").Distinct(StringComparer.Ordinal).ToArray());
    }

    private async Task<DirectoryHistory> HistoryAsync(string source, string? correlation, CancellationToken ct)
    {
        IQueryable<ProvisioningEvent> events = db.ProvisioningEvents.AsNoTracking().Where(x => x.Source == source);
        DateTimeOffset? last = await events.Where(x => x.Status < 300 && !x.Operation.StartsWith("Apply ")).OrderByDescending(x => x.Timestamp)
            .Select(x => (DateTimeOffset?)x.Timestamp).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(correlation)) { events = events.Where(x => x.CorrelationId == correlation); }
        return new(last, await events.OrderByDescending(x => x.Timestamp).Take(100).ToArrayAsync(ct));
    }

    private async Task<IResult> MappingAsync(Guid id, DirectoryMappingRequest request,
        IAdministrativeApproval? approval, IAdministrativeActorContext? actor, CancellationToken ct, string correlation = "")
    {
        string source = "unknown";
        string operation = $"Apply {id}";
        string? reason = null;
        DomainError? approvalError = null;
        try
        {
            if (approval is not null)
            {
                await approval.CaptureAuthorityAsync(ct);
                DirectoryGroup? original = await db.DirectoryGroups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
                if (original is null) { return TypedResults.NotFound(); }
                source = original.Source;
                operation = $"Apply {id} revision {original.Revision}";
                Result check = await approval.RequireAsync("Directory.ApplyMapping", id.ToString(), cancellationToken: ct);
                if (check.IsFailure)
                {
                    approvalError = check.Error;
                    throw new ProvisioningFailure(403, check.Error.Description);
                }
            }
            await using IDbContextTransaction? tx = approval is null ? null : await db.Database.BeginTransactionAsync(ct);
            if (tx is not null) { await db.LockProvisioningAsync(ct); }
            DirectoryGroup? mapping = await db.DirectoryGroups.Include(x => x.Members).Include(x => x.Contributions)
                .AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (mapping is null) { return TypedResults.NotFound(); }
            Group? target = request.LocalGroupId is { } key
                ? await db.Groups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == new GroupId(key), ct) : null;
            DirectoryAccess access = target is null
                ? new(null, [], request.LocalGroupId is null ? null : "Choose an existing group.")
                : await DirectoryAccess.ResolveAsync(db, target, ct);
            if (target is not null && !DirectorySource.Read(configuration).Any(x => x.Id == mapping.Source && (x.ApplicationId is null) == mapping.FromLogin))
            {
                access = new(null, [], "Restore the configured source or disable the mapping.");
            }
            DirectoryMembershipChange[] changes = await ChangesAsync(mapping, target, access, ct);
            string revision = DirectoryAccess.RevisionOf(new { id, mapping.Revision, mapping.LocalId, request.LocalGroupId, access, changes });
            var preview = new DirectoryPreview(revision, access.Conflict, access.Permissions, changes);
            if (tx is null) { return TypedResults.Ok(preview); }
            if (revision != request.Revision || access.Conflict is not null)
            {
                throw new ProvisioningFailure(409, access.Conflict ?? "Directory or access changed. Preview again.");
            }
            mapping.LocalId = target?.Id;
            mapping.ApprovedAccess = access.Fingerprint;
            mapping.Revision++;
            DirectoryAccess.Reconcile(mapping);
            Record(source, actor!.AuditActorId, operation, 200, $"Committed revision {mapping.Revision} target {request.LocalGroupId}", correlation);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(preview);
        }
        catch (ProvisioningFailure error) { reason = error.Message; }
        catch (DbUpdateConcurrencyException) { reason = "Concurrent change. Preview again."; }
        if (actor is null) { return TypedResults.Problem(statusCode: 409, detail: reason); }
        db.ChangeTracker.Clear();
        Record(source, actor.AuditActorId, operation, approvalError is null ? 409 : 403, reason, correlation);
        await db.SaveChangesAsync(CancellationToken.None);
        return approvalError is null ? TypedResults.Problem(statusCode: 409, detail: reason) : ErrorResultMapper.ToErrorResult(approvalError);
    }

    private async Task<DirectoryMembershipChange[]> ChangesAsync(DirectoryGroup mapping, Group? target, DirectoryAccess access,
        CancellationToken ct)
    {
        List<DirectoryMembershipChange> changes = [];
        string[] catalog = await PermissionImpactCatalog.ReadAsync(db, ct);
        var desired = mapping.Members.Select(x => x.UserId).ToHashSet();
        var actual = mapping.Contributions.ToDictionary(x => x.UserId, x => x.GroupId);
        // A different mapping may have been reapproved after a role changed.
        // Match effective role lookup against the current access of each previous group.
        var previousGroups = new Dictionary<GroupId, (string Name, string? Fingerprint)>();
        foreach (GroupId id in actual.Values.Distinct())
        {
            Group? group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id, ct);
            if (group is null) { continue; }
            DirectoryAccess resolved = await DirectoryAccess.ResolveAsync(db, group, ct);
            previousGroups.Add(id, (group.Name, resolved.Fingerprint));
        }
        foreach (UserId user in desired.Union(actual.Keys).OrderBy(x => x.Value))
        {
            GroupId? old = actual.TryGetValue(user, out GroupId previous) ? previous : null;
            GroupId? next = desired.Contains(user) ? target?.Id : null;
            List<RoleSource> sources = [];
            Result<IReadOnlyList<RoleDto>> current = await effectiveRoles.HandleWithSourcesAsync(user, sources, ct);
            if (current.IsFailure) { throw new ProvisioningFailure(409, "Check current role assignments."); }
            string? withdrawn = null;
            if (old is { } local && previousGroups.TryGetValue(local, out (string Name, string? Fingerprint) group)
                && !await db.Set<GroupMembership>().AnyAsync(x => x.GroupId == local && x.UserId == user, ct)
                && !(group.Fingerprint is { } fingerprint && await db.DirectoryGroups.AnyAsync(x =>
                    x.Id != mapping.Id && x.LocalId == local && x.ApprovedAccess == fingerprint &&
                    x.Members.Any(m => m.UserId == user) && x.Contributions.Any(m => m.UserId == user && m.GroupId == local), ct)))
            {
                withdrawn = group.Name;
            }
            var before = PermissionGrantIndex.Create(current.Value.SelectMany(r => r.Permissions));
            var retained = sources.Where(x => x.Direct || x.Groups.Any(name => name != withdrawn)).Select(x => x.Role).ToHashSet(StringComparer.Ordinal);
            var after = PermissionGrantIndex.Create(current.Value.Where(r => retained.Contains(r.Name)).SelectMany(r => r.Permissions)
                .Concat(next.HasValue ? access.Permissions : []));
            List<string> added = [], removed = [], kept = [];
            foreach (string key in catalog)
            {
                bool had = before.Covers(key);
                bool has = after.Covers(key);
                if (had && has) { kept.Add(key); }
                else if (had) { removed.Add(key); }
                else if (has) { added.Add(key); }
            }
            changes.Add(new(user.Value, old == next ? null : next?.Value, old == next ? null : old?.Value,
                added.ToArray(), removed.ToArray(), kept.ToArray()));
        }
        return changes.ToArray();
    }
}
