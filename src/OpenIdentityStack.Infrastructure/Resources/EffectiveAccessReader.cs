using IsolationLevel = System.Data.IsolationLevel;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;

namespace OpenIdentityStack.Infrastructure.Resources;

internal sealed class EffectiveAccessReader(OpenIdentityStackDbContext db) : IEffectiveAccessReader
{
    private sealed record Client(Guid Id, string ClientId, string Name, Guid GrantId, long Revision, bool Delegated, bool Machine);
    private sealed record Subject(Guid Id, string Name, EffectiveAccessPath[] Paths);

    public async Task<EffectiveAccessReport> ReadAsync(EffectiveAccessFilter filter, int? page, int pageSize, CancellationToken ct)
    {
        // Read grants, directory approvals and memberships from the same database snapshot.
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Serializable;
        await using IDbContextTransaction snapshot = await db.Database.BeginTransactionAsync(isolation, ct);
        DateTimeOffset now = db.AssignmentClock.GetUtcNow();
        EffectiveAccessReport Blocked(string reason) => new(filter.ResourceId, filter.Permission, now, "", reason, 0, []);
        ProtectedResource? resource = await db.ProtectedResources.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == filter.ResourceId, ct);
        if (resource is null || !resource.Enabled) { return Blocked("Resource is missing or disabled."); }
        if (!await this.RegisteredAsync(resource, filter.Permission, ct))
        {
            return Blocked("Permission is not active on this resource.");
        }

        IQueryable<ClientResourceGrant> selectedGrants = db.ClientResourceGrants.AsNoTracking().Where(g => g.ResourceId == resource.Id);
        if (filter.ApplicationId is Guid selected)
        {
            var applicationId = new Domain.Applications.ApplicationId(selected);
            selectedGrants = selectedGrants.Where(g => g.ClientApplicationId == applicationId);
        }
        var grants = await (from grant in selectedGrants
                            join app in db.Applications on grant.ClientApplicationId equals app.Id
                            where app.Status == ApplicationStatus.Active
                            select new
                            {
                                grant, app.ClientId, app.DisplayName,
                                Scopes = EF.Property<List<string>>(app, "allowedScopes"),
                                Flows = EF.Property<List<string>>(app, "allowedGrantTypes")
                            }).ToListAsync(ct);
        List<Client> clients = [];
        foreach (var row in grants)
        {
            ClientResourceGrant grant = row.grant;
            Guid id = grant.ClientApplicationId.Value;
            if (!row.Scopes.Contains(resource.Scope, StringComparer.Ordinal))
            {
                if (filter.ApplicationId.HasValue) { return Blocked("Application does not allow this resource scope."); }
                continue;
            }

            bool delegated = filter.PrincipalType != "machine" && row.Flows.Contains("authorization_code") &&
                PermissionGrantIndex.Create(grant.DelegatedPermissions).Covers(filter.Permission);
            bool machine = filter.PrincipalType != "user" && row.Flows.Contains("client_credentials") &&
                PermissionGrantIndex.Create(grant.ApplicationPermissions).Covers(filter.Permission) &&
                Matches(filter, new("application"));
            clients.Add(new(id, row.ClientId, row.DisplayName, grant.Id, grant.Revision, delegated, machine));
        }

        if (clients.Count == 0) { return Blocked("No active application grant for this resource."); }
        clients.Sort((a, b) => a.Id.CompareTo(b.Id));
        List<Subject> users = clients.Any(c => c.Delegated) ? await this.UsersAsync(filter, now, ct) : [];
        // Fingerprint the inputs once, before paging or multiplying users by applications.
        string revision = DirectoryAccess.RevisionOf(new { filter, resource.Revision, clients, users });
        List<EffectivePrincipal> items = [];
        int total = 0;
        int offset = ((page ?? 1) - 1) * pageSize;
        foreach (Client client in clients)
        {
            ct.ThrowIfCancellationRequested();
            if (client.Delegated)
            {
                int start = Math.Max(0, offset - total);
                int end = page is null ? users.Count : Math.Min(users.Count, offset + pageSize - total);
                for (int i = start; i < end; i++)
                {
                    Subject user = users[i];
                    items.Add(new(client.Id, client.ClientId, client.GrantId, "user", user.Id, user.Name, user.Paths));
                }
                total += users.Count;
            }
            if (client.Machine)
            {
                if (page is null || (total >= offset && total < offset + pageSize))
                {
                    items.Add(new(client.Id, client.ClientId, client.GrantId, "machine", client.Id, client.Name, [new("application")]));
                }
                total++;
            }
        }
        return new(resource.Id, filter.Permission, now, revision, null, total, items);
    }

    private async Task<bool> RegisteredAsync(ProtectedResource resource, string key, CancellationToken ct)
    {
        if (resource.IsAdministrative) { return Permissions.GetAllPermissions().Contains(key, StringComparer.Ordinal); }
        string[] namespaces = resource.PermissionNamespaces.ToArray();
        return await (from permission in db.ApplicationPermissions
                      join app in db.RegisteredApplications on permission.RegisteredApplicationId equals app.Id
                      where namespaces.Contains(app.ApplicationIdentifier) && app.Status == ApplicationLifecycleStatus.Active &&
                          permission.RemovedAt == null && permission.FullPermissionKey == key
                      select permission).AnyAsync(ct);
    }

    private static bool Matches(EffectiveAccessFilter filter, EffectiveAccessPath path) =>
        (filter.Source is null || filter.Source == path.Source) &&
        (filter.Expiry is null || (filter.Expiry == "temporary") == path.ExpiresAt.HasValue);

    internal sealed record Assignment(EffectiveAccessPath Path, long Stamp);

    internal static async Task<Dictionary<UserId, List<Assignment>>> AssignmentsAsync(OpenIdentityStackDbContext db,
        List<Role> roles, string? permission, DateTimeOffset now, CancellationToken ct)
    {
        var byName = roles.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var byId = roles.ToDictionary(r => r.Id);
        Role? Resolve(GroupMapping mapping)
        {
            string key = mapping.Target.Trim();
            return byName.GetValueOrDefault(key) ??
                (Guid.TryParse(key, out Guid id) ? byId.GetValueOrDefault(new RoleId(id)) : null);
        }

        RoleId[] matching = roles.Where(r => r.IsActive && (permission is null || PermissionGrantIndex.Create(r.Permissions).Covers(permission)))
            .Select(r => r.Id).ToArray();
        if (matching.Length == 0) { return []; }
        var paths = new Dictionary<UserId, List<Assignment>>();
        void Add(UserId user, EffectiveAccessPath path, long stamp)
        {
            if (!paths.TryGetValue(user, out List<Assignment>? list)) { paths[user] = list = []; }
            list.Add(new(path, stamp));
        }

        // Pin expiry to the report time instead of sampling the query filter's clock again.
        long at = now.ToUnixTimeSeconds();
        List<RoleAssignment> direct = await db.RoleAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => matching.Contains(a.RoleId) && (a.ExpiresAtUnixSeconds == null || a.ExpiresAtUnixSeconds > at))
            .ToListAsync(ct);
        foreach (RoleAssignment assignment in direct)
        {
            Add(assignment.UserId, new("direct", assignment.RoleId.Value, byId[assignment.RoleId].Name,
                ExpiresAt: assignment.ExpiresAtUnixSeconds is long end ? DateTimeOffset.FromUnixTimeSeconds(end) : null), assignment.AssignedAt.UtcTicks);
        }

        HashSet<GroupId> management = await DirectoryAccess.ManagementGroupsAsync(db, ct);
        var mapped = new Dictionary<GroupId, List<EffectiveAccessPath>>();
        var approvals = new Dictionary<GroupId, string>();
        foreach (Group group in await db.Groups.AsNoTracking().Include(g => g.Mappings).ToListAsync(ct))
        {
            (GroupMapping Mapping, Role? Role)[] mappings = group.Mappings.Where(m => m.Type == MappingType.Role).OrderBy(m => m.Target, StringComparer.Ordinal)
                .Select(m => (Mapping: m, Role: Resolve(m))).ToArray();
            foreach ((GroupMapping mapping, Role? role) in mappings)
            {
                if (role is null || !matching.Contains(role.Id)) { continue; }
                if (!mapped.TryGetValue(group.Id, out List<EffectiveAccessPath>? list)) { mapped[group.Id] = list = []; }
                list.Add(new("manual", role.Id.Value, role.Name, group.Id.Value, group.Name, mapping.GetDeterministicId()));
            }
            if (!mapped.ContainsKey(group.Id) || management.Contains(group.Id) || mappings.Length != group.Mappings.Count) { continue; }
            string? signature = DirectoryAccess.FromRoles(mappings.Select(m => m.Role), r => r.Permissions).Fingerprint;
            if (signature is not null) { approvals[group.Id] = signature; }
        }

        GroupId[] groups = mapped.Keys.ToArray();
        var manual = await db.Set<GroupMembership>().Where(m => groups.Contains(m.GroupId))
            .Select(m => new { m.UserId, m.GroupId, m.AssignedAt }).ToListAsync(ct);
        foreach (var m in manual)
        {
            foreach (EffectiveAccessPath path in mapped[m.GroupId]) { Add(m.UserId, path, m.AssignedAt.UtcTicks); }
        }
        var contributions = await (from directory in db.DirectoryGroups
                                   from c in directory.Contributions
                                   where groups.Contains(c.GroupId) && c.GroupId == directory.LocalId &&
                                       directory.Members.Any(m => m.UserId == c.UserId)
                                   select new { c.UserId, c.GroupId, directory.ApprovedAccess, directory.Id, directory.Source, directory.FromLogin, directory.Revision })
            .ToListAsync(ct);
        foreach (var c in contributions)
        {
            if (!approvals.TryGetValue(c.GroupId, out string? approved) || approved != c.ApprovedAccess) { continue; }
            foreach (EffectiveAccessPath path in mapped[c.GroupId])
            {
                Add(c.UserId, path with { Source = c.FromLogin ? "oidc" : "scim", Directory = c.Source, DirectoryGroupId = c.Id }, c.Revision);
            }
        }

        return paths;
    }

    private async Task<List<Subject>> UsersAsync(EffectiveAccessFilter filter, DateTimeOffset now, CancellationToken ct)
    {
        List<Role> roles = await db.Roles.AsNoTracking().ToListAsync(ct);
        Dictionary<UserId, List<Assignment>> paths = await AssignmentsAsync(db, roles, filter.Permission, now, ct);
        // A source filter selects principals. Retain every path so the removal preview remains accurate.
        UserId[] ids = paths.Where(pair => pair.Value.Any(p => Matches(filter, p.Path))).Select(pair => pair.Key).ToArray();
        List<Subject> users = [];
        foreach (UserId[] batch in ids.Chunk(400))
        {
            var active = await db.Users.Where(u => u.Status == UserStatus.Active && batch.Contains(u.Id))
                .Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
            users.AddRange(active.Select(u => new Subject(u.Id.Value, u.DisplayName, paths[u.Id].Select(a => a.Path)
                .OrderBy(p => p.Source, StringComparer.Ordinal).ThenBy(p => p.DirectoryGroupId).ThenBy(p => p.GroupId)
                .ThenBy(p => p.MappingId).ThenBy(p => p.RoleId).ToArray())));
        }
        users.Sort((a, b) => a.Id.CompareTo(b.Id));
        return users;
    }
}
