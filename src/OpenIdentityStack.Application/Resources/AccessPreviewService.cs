using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;

namespace OpenIdentityStack.Application.Resources;

public sealed record PermissionComparison(string Permission, bool GrantedBefore, bool GrantedAfter, bool AllowedByClient);
public sealed record AccessPreview(string? Notice, IReadOnlyList<PermissionComparison> Permissions);

public sealed class AccessPreviewService
{
    private readonly IAccessExplorer explorer;
    private readonly IRoleRepository roles;
    private readonly IGroupRepository groups;
    private readonly IUserGroupsProvider memberships;

    internal AccessPreviewService(IAccessExplorer explorer, IRoleRepository roles, IGroupRepository groups, IUserGroupsProvider memberships)
    {
        this.explorer = explorer;
        this.roles = roles;
        this.groups = groups;
        this.memberships = memberships;
    }

    public async Task<AccessPreview> PreviewAsync(Guid applicationId, Guid resourceId, UserId userId,
        string change, Guid targetId, CancellationToken cancellationToken)
    {
        AccessExplanation current = await this.explorer.GetCeilingAsync(applicationId, resourceId, userId, cancellationToken);
        // An administrative request with no matching permissions can become eligible after an addition.
        if (current.Permissions.Count == 0)
        {
            return new(current.Blocker ?? "No active permissions are registered for this resource.", []);
        }

        IReadOnlyList<Role> direct = await this.roles.GetUserRolesAsync(userId, activeOnly: true, cancellationToken);
        IReadOnlyList<Group> memberOf = await this.memberships.GetGroupsForUserAsync(userId, cancellationToken);
        // Resolve the union of both scenarios once, then exclude only the selected path.
        string? changedGroup = null;
        switch (change)
        {
            case "add-role":
                if (direct.Any(role => role.Id.Value == targetId)) { return new("This role is already assigned directly.", []); }
                Role? role = await this.roles.GetByIdAsync(new RoleId(targetId), cancellationToken);
                if (role is null || !role.IsActive) { return new("Role is missing or inactive.", []); }
                direct = [.. direct, role];
                break;
            case "remove-role":
                if (!direct.Any(item => item.Id.Value == targetId)) { return new("This role is not assigned directly.", []); }
                break;
            case "add-group":
                if (memberOf.Any(item => item.Id.Value == targetId)) { return new("The user already belongs to this group.", []); }
                Group? group = await this.groups.GetByIdAsync(new GroupId(targetId), cancellationToken);
                if (group is null) { return new("Group no longer exists.", []); }
                changedGroup = group.Name;
                memberOf = [.. memberOf, group];
                break;
            case "remove-group":
                changedGroup = memberOf.FirstOrDefault(item => item.Id.Value == targetId)?.Name;
                if (changedGroup is null) { return new("The user is not a member of this group.", []); }
                break;
            default:
                return new("Unknown assignment change.", []);
        }

        var sources = new List<RoleSource>();
        List<RoleDto> resolved = await GetUserEffectiveRolesQueryHandler.ResolveAssignmentsAsync(
            this.roles, direct, memberOf, sources, cancellationToken);
        var paths = sources.ToDictionary(source => source.Role, StringComparer.OrdinalIgnoreCase);
        bool HasOtherPath(RoleDto role)
        {
            RoleSource source = paths[role.Name];
            return (source.Direct && (changedGroup is not null || role.Id != targetId)) ||
                source.Groups.Any(name => name != changedGroup);
        }

        var all = PermissionGrantIndex.Create(resolved.SelectMany(role => role.Permissions));
        var remaining = PermissionGrantIndex.Create(resolved.Where(HasOtherPath).SelectMany(role => role.Permissions));
        bool adding = change is "add-role" or "add-group";
        PermissionGrantIndex before = adding ? remaining : all;
        PermissionGrantIndex after = adding ? all : remaining;
        return new(null, current.Permissions.Select(item => new PermissionComparison(
            item.Permission, before.Covers(item.Permission), after.Covers(item.Permission), item.AllowedByClient)).ToArray());
    }
}
