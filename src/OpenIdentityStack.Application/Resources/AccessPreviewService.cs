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
        AccessExplanation current = await this.explorer.ExplainAsync(applicationId, resourceId, userId, cancellationToken);
        // An administrative request with no matching permissions can become eligible after an addition.
        if (current.Permissions.Count == 0)
        {
            return new(current.Blocker ?? "No active permissions are registered for this resource.", []);
        }

        IReadOnlyList<Role> direct = await this.roles.GetUserRolesAsync(userId, activeOnly: true, cancellationToken);
        IReadOnlyList<Group> memberOf = await this.memberships.GetGroupsForUserAsync(userId, cancellationToken);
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
                direct = direct.Where(item => item.Id.Value != targetId).ToArray();
                break;
            case "add-group":
                if (memberOf.Any(item => item.Id.Value == targetId)) { return new("The user already belongs to this group.", []); }
                Group? group = await this.groups.GetByIdAsync(new GroupId(targetId), cancellationToken);
                if (group is null) { return new("Group no longer exists.", []); }
                memberOf = [.. memberOf, group];
                break;
            case "remove-group":
                if (!memberOf.Any(item => item.Id.Value == targetId)) { return new("The user is not a member of this group.", []); }
                memberOf = memberOf.Where(item => item.Id.Value != targetId).ToArray();
                break;
            default:
                return new("Unknown assignment change.", []);
        }

        List<RoleDto> proposed = await GetUserEffectiveRolesQueryHandler.ResolveAssignmentsAsync(
            this.roles, direct, memberOf, null, cancellationToken);
        var grants = PermissionGrantIndex.Create(proposed.Where(static item => item.IsActive).SelectMany(static item => item.Permissions));
        return new(null, current.Permissions.Select(item => new PermissionComparison(
            item.Permission, item.MatchingRoles.Count > 0, grants.Covers(item.Permission), item.AllowedByClient)).ToArray());
    }
}
