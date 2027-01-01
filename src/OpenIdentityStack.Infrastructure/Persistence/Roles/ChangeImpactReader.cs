using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence.Groups;

namespace OpenIdentityStack.Infrastructure.Persistence.Roles;

public static class PermissionImpactCatalog
{
    public static async Task<string[]> ReadAsync(OpenIdentityStackDbContext db, CancellationToken cancellationToken)
    {
        List<string> registered = await (from permission in db.ApplicationPermissions
            join application in db.RegisteredApplications on permission.RegisteredApplicationId equals application.Id
            where permission.RemovedAt == null && application.Status == ApplicationLifecycleStatus.Active
            select permission.FullPermissionKey).ToListAsync(cancellationToken);
        return Permissions.GetAllPermissions().Concat(registered)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}

internal sealed class ChangeImpactReader(OpenIdentityStackDbContext db) : IChangeImpactReader
{
    private const int pageSize = 50;

    public async Task<ChangeImpact> ReadAsync(Guid subjectId, string change, string target, int page, CancellationToken cancellationToken)
    {
        bool mappingChange = change is "add-mapping" or "remove-mapping";
        bool adding = change is "add-permission" or "add-mapping";
        List<Role> roles = await db.Roles.AsNoTracking().ToListAsync(cancellationToken);
        var byName = roles.ToDictionary(role => role.Name, StringComparer.OrdinalIgnoreCase);
        var byId = roles.ToDictionary(role => role.Id);
        Role? Resolve(string value)
        {
            string key = value.Trim();
            return byName.GetValueOrDefault(key) ??
                (Guid.TryParse(key, out Guid id) ? byId.GetValueOrDefault(new RoleId(id)) : null);
        }

        List<Group> groups = await db.Groups.AsNoTracking().Include(group => group.Mappings).ToListAsync(cancellationToken);
        var groupId = new GroupId(subjectId);
        GroupMapping? removed = null;
        Role? selected;
        if (mappingChange)
        {
            Group? group = groups.Find(item => item.Id == groupId);
            if (group is null || !Guid.TryParse(target, out Guid id)) { return new("Group or mapping unavailable.", 0, []); }
            if (!adding)
            {
                removed = group.Mappings.FirstOrDefault(item => item.Type == MappingType.Role && item.GetDeterministicId() == id);
                if (removed is null) { return new("This role mapping no longer exists.", 0, []); }
            }

            selected = Resolve(removed?.Target ?? target);
        }
        else
        {
            selected = byId.GetValueOrDefault(new RoleId(subjectId));
        }

        if (selected is null || !selected.IsActive) { return new("The role is missing or inactive.", 0, []); }
        if (!mappingChange && selected.Permissions.Contains(target, StringComparer.OrdinalIgnoreCase) == adding)
        {
            return new("The role already reflects this change. Reload the role.", 0, []);
        }

        IEnumerable<string> Grants(Role role, bool after)
        {
            if (!after || mappingChange || role.Id != selected.Id) { return role.Permissions; }
            return adding ? role.Permissions.Append(target) :
                role.Permissions.Where(key => !string.Equals(key, target, StringComparison.OrdinalIgnoreCase));
        }

        HashSet<GroupId> management = await DirectoryAccess.ManagementGroupsAsync(db, cancellationToken);
        // Any role edit can invalidate (or restore) the approval for the entire group.
        // Manual membership remains effective even if directory access is suspended.
        (Role[] Roles, string? Approval) Evaluate(Group group, bool after)
        {
            IEnumerable<string> targets = group.Mappings.Where(item => item.Type == MappingType.Role &&
                !(after && ReferenceEquals(item, removed))).Select(item => item.Target);
            if (after && mappingChange && adding && group.Id == groupId) { targets = targets.Append(target); }
            Role?[] ordered = targets.Order(StringComparer.Ordinal).Select(Resolve).ToArray();
            string? approval = management.Contains(group.Id) || group.Mappings.Any(m => m.Type != MappingType.Role)
                ? null : DirectoryAccess.FromRoles(ordered, role => Grants(role, after)).Fingerprint;
            return (ordered.OfType<Role>().Where(role => role.IsActive).ToArray(), approval);
        }

        var original = groups.ToDictionary(group => group.Id, group => Evaluate(group, false));
        GroupId[] affectedGroups = mappingChange ? [groupId] :
            original.Where(pair => pair.Value.Roles.Any(role => role.Id == selected.Id)).Select(pair => pair.Key).ToArray();
        var proposed = new Dictionary<GroupId, (Role[] Roles, string? Approval)>(original);
        foreach (Group group in groups.Where(group => affectedGroups.Contains(group.Id)))
        {
            proposed[group.Id] = Evaluate(group, true);
        }
        var approvals = from directory in db.DirectoryGroups
                        from contribution in directory.Contributions
                        where contribution.GroupId == directory.LocalId && directory.Members.Any(m => m.UserId == contribution.UserId)
                        select new { contribution.UserId, contribution.GroupId, directory.ApprovedAccess };
        var affectedApprovals = approvals.Where(item => affectedGroups.Contains(item.GroupId));
        bool directoryChange = await affectedApprovals.AnyAsync(cancellationToken);
        var changed = PermissionGrantIndex.Create(mappingChange ? selected.Permissions : [target]);
        string[] catalog = await PermissionImpactCatalog.ReadAsync(db, cancellationToken);
        string[] candidates = directoryChange ? catalog : catalog.Where(changed.Covers).ToArray();
        if (candidates.Length == 0) { return new("No active catalog permissions match this grant.", 0, []); }

        IQueryable<GroupMembership> memberships = db.Set<GroupMembership>().AsNoTracking();
        IQueryable<UserId> affected = memberships.Where(item => affectedGroups.Contains(item.GroupId)).Select(item => item.UserId)
            .Union(affectedApprovals.Select(item => item.UserId));
        if (!mappingChange)
        {
            affected = affected.Union(db.RoleAssignments.Where(item => item.RoleId == selected.Id).Select(item => item.UserId));
        }

        var users = await db.Users.AsNoTracking().Where(user => user.Status == UserStatus.Active && affected.Contains(user.Id))
            .OrderBy(user => user.DisplayName).ThenBy(user => user.Id)
            .Select(user => new { user.Id, user.DisplayName, user.Email }).ToListAsync(cancellationToken);
        var results = new List<ImpactedUser>();
        int count = 0;
        int retained = 0;
        foreach (var batch in users.Chunk(400))
        {
            UserId[] ids = batch.Select(user => user.Id).ToArray();
            ILookup<UserId, RoleId> direct = (await db.RoleAssignments.Where(item => ids.Contains(item.UserId))
                .Select(item => new { item.UserId, item.RoleId }).ToListAsync(cancellationToken))
                .ToLookup(item => item.UserId, item => item.RoleId);
            ILookup<UserId, GroupId> memberOf = (await memberships.Where(item => ids.Contains(item.UserId))
                .Select(item => new { item.UserId, item.GroupId }).ToListAsync(cancellationToken))
                .ToLookup(item => item.UserId, item => item.GroupId);
            var contributions = (await approvals.Where(item => ids.Contains(item.UserId)).ToListAsync(cancellationToken))
                .ToLookup(item => item.UserId);
            PermissionGrantIndex Effective(UserId user, bool after)
            {
                Dictionary<GroupId, (Role[] Roles, string? Approval)> mapped = after ? proposed : original;
                IEnumerable<GroupId> directoryGroups = contributions[user].Where(item =>
                    mapped.TryGetValue(item.GroupId, out (Role[] Roles, string? Approval) state) && state.Approval is not null &&
                    state.Approval == item.ApprovedAccess).Select(item => item.GroupId);
                IEnumerable<Role> assigned = direct[user].Select(id => byId.GetValueOrDefault(id)).OfType<Role>()
                    .Where(role => role.IsActive).Concat(memberOf[user].Union(directoryGroups).SelectMany(id => mapped.GetValueOrDefault(id).Roles ?? []));
                return PermissionGrantIndex.Create(assigned.DistinctBy(role => role.Id).SelectMany(role => Grants(role, after)));
            }

            foreach (var user in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PermissionGrantIndex before = Effective(user.Id, false);
                PermissionGrantIndex after = Effective(user.Id, true);
                if (!mappingChange && !adding && before.Covers(target) && after.Covers(target)) { retained++; }
                string[] delta = candidates.Where(key => before.Covers(key) != after.Covers(key)).ToArray();
                if (delta.Length == 0) { continue; }
                if (count / pageSize == page - 1) { results.Add(new(user.Id.Value, user.DisplayName, user.Email, delta)); }
                count++;
            }
        }

        return new(null, count, results) { RetainedCount = mappingChange || adding ? null : retained };
    }
}
