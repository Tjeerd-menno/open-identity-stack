using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using SharedKernel;

namespace OpenIdentityStack.Infrastructure.Persistence.Roles;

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

        // Compare the single changed grant against everything that survives in both states.
        // For mapping edits, keep duplicate paths through other mappings, groups and direct assignments.
        var mapped = groups.ToDictionary(group => group.Id, group => group.Mappings
            .Where(item => item.Type == MappingType.Role && !ReferenceEquals(item, removed))
            .Select(item => Resolve(item.Target)).OfType<Role>().Where(role => role.IsActive).DistinctBy(role => role.Id).ToArray());
        var changed = PermissionGrantIndex.Create(mappingChange ? selected.Permissions : [target]);
        List<string> registered = await (from permission in db.ApplicationPermissions
            join application in db.RegisteredApplications on permission.RegisteredApplicationId equals application.Id
            where permission.RemovedAt == null && application.Status == ApplicationLifecycleStatus.Active
            select permission.FullPermissionKey).ToListAsync(cancellationToken);
        string[] candidates = Permissions.GetAllPermissions().Concat(registered).Where(changed.Covers)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0) { return new("No active catalog permissions match this grant.", 0, []); }

        GroupId[] affectedGroups = mappingChange ? [groupId] :
            mapped.Where(pair => pair.Value.Any(role => role.Id == selected.Id)).Select(pair => pair.Key).ToArray();
        IQueryable<GroupMembership> memberships = db.Set<GroupMembership>().AsNoTracking();
        IQueryable<UserId> affected = memberships.Where(item => affectedGroups.Contains(item.GroupId)).Select(item => item.UserId);
        if (!mappingChange)
        {
            affected = affected.Union(db.RoleAssignments.Where(item => item.RoleId == selected.Id).Select(item => item.UserId));
        }

        var users = await db.Users.AsNoTracking().Where(user => user.Status == UserStatus.Active && affected.Contains(user.Id))
            .OrderBy(user => user.DisplayName).ThenBy(user => user.Id)
            .Select(user => new { user.Id, user.DisplayName, user.Email }).ToListAsync(cancellationToken);
        var results = new List<ImpactedUser>();
        int count = 0;
        foreach (var batch in users.Chunk(400))
        {
            UserId[] ids = batch.Select(user => user.Id).ToArray();
            ILookup<UserId, RoleId> direct = (await db.RoleAssignments.Where(item => ids.Contains(item.UserId))
                .Select(item => new { item.UserId, item.RoleId }).ToListAsync(cancellationToken))
                .ToLookup(item => item.UserId, item => item.RoleId);
            ILookup<UserId, GroupId> memberOf = (await memberships.Where(item => ids.Contains(item.UserId))
                .Select(item => new { item.UserId, item.GroupId }).ToListAsync(cancellationToken))
                .ToLookup(item => item.UserId, item => item.GroupId);
            foreach (var user in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IEnumerable<Role> assigned = direct[user.Id].Select(id => byId.GetValueOrDefault(id)).OfType<Role>()
                    .Where(role => role.IsActive).Concat(memberOf[user.Id].SelectMany(id => mapped.GetValueOrDefault(id) ?? []));
                var retained = PermissionGrantIndex.Create(assigned.DistinctBy(role => role.Id)
                    .SelectMany(role => role.Permissions.Where(key => mappingChange || role.Id != selected.Id ||
                        !string.Equals(key, target, StringComparison.OrdinalIgnoreCase))));
                string[] delta = candidates.Where(key => !retained.Covers(key)).ToArray();
                if (delta.Length == 0) { continue; }
                if (count / pageSize == page - 1) { results.Add(new(user.Id.Value, user.DisplayName, user.Email, delta)); }
                count++;
            }
        }

        return new(null, count, results);
    }
}
