using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using OpenIdentityStack.Infrastructure.Persistence.Roles;
using Assignment = OpenIdentityStack.Infrastructure.Resources.EffectiveAccessReader.Assignment;
using Client = OpenIdentityStack.Domain.Applications.Application;

namespace OpenIdentityStack.Infrastructure.Resources;

public sealed record ReviewEffect(Guid ApplicationId, string ClientId, Guid ResourceId, string Permission, Guid GrantId, long Revision, long ResourceRevision);

public sealed record ReviewEvidence(Guid PrincipalId, string Principal, string Source, Guid AssignmentId,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)] long Stamp,
    EffectiveAccessPath[] Paths, string[] Permissions, ReviewEffect[] Effects, string[] Retained, bool Protected)
{
    public Dictionary<Guid, string[]> RolePermissions { get; init; } = [];

    public bool SameAssignment(ReviewEvidence other) =>
        PrincipalId == other.PrincipalId && Source == other.Source && AssignmentId == other.AssignmentId;

    public bool InScope(AccessReview review) => review.Scope switch
    {
        "application" => Effects.Any(e => e.ApplicationId == review.TargetId),
        "role" => Paths.Any(p => p.RoleId == review.TargetId),
        "group" => Paths.Any(p => p.GroupId == review.TargetId),
        _ => false
    };
}

public static class ReviewInventory
{
    public static async Task<string?> TargetAsync(OpenIdentityStackDbContext db, string scope, Guid target, CancellationToken ct) =>
        scope switch
        {
            "application" => await db.Applications.Where(a => a.Id == new Domain.Applications.ApplicationId(target) &&
                a.Status == ApplicationStatus.Active).Select(a => a.ClientId).SingleOrDefaultAsync(ct),
            "role" => await db.Roles.Where(r => r.Id == new RoleId(target) && r.IsActive).Select(r => r.Name).SingleOrDefaultAsync(ct),
            "group" => await db.Groups.Where(g => g.Id == new GroupId(target)).Select(g => g.Name).SingleOrDefaultAsync(ct),
            _ => null
        };

    public static async Task<List<ReviewEvidence>> ReadAsync(OpenIdentityStackDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        string[] catalog = await PermissionImpactCatalog.ReadAsync(db, ct);
        List<Role> roles = await db.Roles.AsNoTracking().ToListAsync(ct);
        var permissions = roles.Where(r => r.IsActive).ToDictionary(r => r.Id.Value,
            r => catalog.Where(PermissionGrantIndex.Create(r.Permissions).Covers).Order(StringComparer.Ordinal).ToArray());
        Dictionary<Domain.Applications.ApplicationId, Client> applications = await db.Applications.AsNoTracking().Where(a => a.Status == ApplicationStatus.Active)
            .ToDictionaryAsync(a => a.Id, ct);
        Dictionary<Guid, ProtectedResource> resources = await db.ProtectedResources.AsNoTracking().Where(r => r.Enabled).ToDictionaryAsync(r => r.Id, ct);
        List<ReviewEvidence> result = [];
        List<ReviewEffect> delegated = [];
        foreach (ClientResourceGrant grant in await db.ClientResourceGrants.AsNoTracking().OrderBy(g => g.Id).ToListAsync(ct))
        {
            if (!applications.TryGetValue(grant.ClientApplicationId, out Client? app) ||
                !resources.TryGetValue(grant.ResourceId, out ProtectedResource? resource) ||
                !app.AllowedScopes.Contains(resource.Scope, StringComparer.Ordinal)) { continue; }
            string[] keys = resource.IsAdministrative ? Permissions.GetAllPermissions().ToArray() :
                catalog.Where(key => key.Count(c => c == ':') >= 2 && resource.PermissionNamespaces.Contains(key.Split(':')[0])).ToArray();
            ReviewEffect[] Expand(IReadOnlyList<string> ceiling) => keys.Where(PermissionGrantIndex.Create(ceiling).Covers).Order(StringComparer.Ordinal)
                .Select(p => new ReviewEffect(app.Id.Value, app.ClientId, resource.Id, p, grant.Id, grant.Revision, resource.Revision)).ToArray();
            if (app.AllowedGrantTypes.Contains("authorization_code")) { delegated.AddRange(Expand(grant.DelegatedPermissions)); }
            if (!app.AllowedGrantTypes.Contains("client_credentials")) { continue; }
            ReviewEffect[] effects = Expand(grant.ApplicationPermissions);
            if (effects.Length == 0) { continue; }
            result.Add(new(app.Id.Value, app.DisplayName, "application", grant.Id, grant.Revision,
                [new("application")], effects.Select(e => e.Permission).ToArray(), effects, [],
                resource.IsAdministrative || grant.DelegatedPermissions.Count != 0));
        }

        Dictionary<UserId, List<Assignment>> assignments = await EffectiveAccessReader.AssignmentsAsync(db, roles, null, now, ct);
        HashSet<GroupId> protectedGroups = await DirectoryAccess.ManagementGroupsAsync(db, ct);
        protectedGroups.UnionWith(await db.Groups.Where(g => g.Mappings.Any(m => m.Type != MappingType.Role)).Select(g => g.Id).ToListAsync(ct));
        var users = await db.Users.Where(u => u.Status == UserStatus.Active).Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
        foreach (var user in users)
        {
            ct.ThrowIfCancellationRequested();
            if (!assignments.TryGetValue(user.Id, out List<Assignment>? paths)) { continue; }
            // One membership can supply several mapped roles. Decide on its source once.
            var grants = paths.GroupBy(a => (a.Path.Source, Target: a.Path.DirectoryGroupId ?? a.Path.GroupId ?? a.Path.RoleId!.Value))
                .Select(g => new
                {
                    g.Key, g.First().Stamp,
                    Paths = g.Select(a => a.Path).OrderBy(p => p.MappingId).ToArray(),
                    Keys = g.SelectMany(a => permissions[a.Path.RoleId!.Value]).Distinct().Order(StringComparer.Ordinal).ToArray()
                }).ToList();
            var counts = grants.SelectMany(g => g.Keys).CountBy(k => k).ToDictionary();
            foreach (var grant in grants)
            {
                result.Add(new(user.Id.Value, user.DisplayName, grant.Key.Source, grant.Key.Target, grant.Stamp,
                    grant.Paths, grant.Keys, delegated.Where(e => grant.Keys.Contains(e.Permission)).ToArray(),
                    grant.Keys.Where(k => counts[k] > 1).ToArray(),
                    grant.Paths[0].GroupId is Guid id && protectedGroups.Contains(new GroupId(id)))
                {
                    RolePermissions = grant.Paths.Select(p => p.RoleId!.Value).Distinct().ToDictionary(id => id, id => permissions[id])
                });
            }
        }
        return result;
    }
}
