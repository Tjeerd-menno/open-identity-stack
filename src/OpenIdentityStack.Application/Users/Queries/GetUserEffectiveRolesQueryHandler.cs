using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;

using SharedKernel;
namespace OpenIdentityStack.Application.Users.Queries;

/// <summary>
/// Implementation of the handler for getting effective roles.
/// </summary>
public sealed class GetUserEffectiveRolesQueryHandler : IGetUserEffectiveRolesQueryHandler
{
    private readonly IRoleRepository roleRepository;
    private readonly IUserGroupsProvider userGroups;

    internal GetUserEffectiveRolesQueryHandler(
        IRoleRepository roleRepository,
        IUserGroupsProvider userGroups)
    {
        this.roleRepository = roleRepository;
        this.userGroups = userGroups;
    }

    public Task<Result<IReadOnlyList<RoleDto>>> HandleAsync(
        UserId userId,
        CancellationToken cancellationToken = default)
        => this.ResolveAsync(userId, null, cancellationToken);

    public Task<Result<IReadOnlyList<RoleDto>>> HandleWithSourcesAsync(
        UserId userId, ICollection<RoleSource> sources, CancellationToken cancellationToken = default)
        => this.ResolveAsync(userId, sources, cancellationToken);

    private async Task<Result<IReadOnlyList<RoleDto>>> ResolveAsync(
        UserId userId, ICollection<RoleSource>? sources, CancellationToken cancellationToken)
    {
        // 1. Get Direct Roles
        IReadOnlyList<AssignedRole> grants = await this.roleRepository.GetUserRoleGrantsAsync(userId, activeOnly: true, cancellationToken);
        Role[] directRoles = grants.Select(grant => grant.Role).ToArray();
        var expirations = grants.ToDictionary(grant => grant.Role.Id.Value, grant => grant.AssignedUntil);
        // 2. Get Groups
        IReadOnlyList<Group> groups = await this.userGroups.GetGroupsForUserAsync(userId, cancellationToken);
        List<RoleDto> resolved = await ResolveAssignmentsAsync(this.roleRepository, directRoles, groups, sources, cancellationToken);
        for (int index = 0; index < resolved.Count; index++)
        {
            if (expirations.TryGetValue(resolved[index].Id, out DateTimeOffset? end))
            {
                resolved[index] = resolved[index] with { AssignedUntil = end };
            }
        }

        return resolved;
    }

    internal static async Task<List<RoleDto>> ResolveAssignmentsAsync(
        IRoleRepository roleRepository, IReadOnlyList<Role> directRoles, IReadOnlyList<Group> groups,
        ICollection<RoleSource>? sources, CancellationToken cancellationToken)
    {
        var effectiveRolesMap = directRoles.ToDictionary(r => r.Id, r => r);
        var directRoleNames = new HashSet<string>(directRoles.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);

        // 3. Collect group-mapped role names not already granted directly
        var roleNamesToResolve = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? resolvedNames = null;
        foreach (Group group in groups)
        {
            foreach (GroupMapping mapping in group.Mappings)
            {
                if (mapping.Type != MappingType.Role)
                {
                    continue;
                }

                string target = mapping.Target.Trim();
                if (target.Length > 0 && !directRoleNames.Contains(target))
                {
                    roleNamesToResolve.Add(target);
                }
            }
        }

        // 4. Resolve indirect roles in batched queries. A role whose name matches the mapping target
        //    always takes precedence; only unmatched GUID-shaped targets fall back to lookup by id.
        if (roleNamesToResolve.Count > 0)
        {
            IReadOnlyList<Role> rolesByName = await roleRepository.GetByNamesAsync(roleNamesToResolve, cancellationToken);
            resolvedNames = new HashSet<string>(rolesByName.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
            AddActiveRoles(effectiveRolesMap, rolesByName);

            var fallbackIds = new List<RoleId>();
            foreach (string roleName in roleNamesToResolve)
            {
                if (!resolvedNames.Contains(roleName) && Guid.TryParse(roleName, out Guid roleId))
                {
                    fallbackIds.Add(new RoleId(roleId));
                }
            }

            if (fallbackIds.Count > 0)
            {
                IReadOnlyList<Role> rolesById = await roleRepository.GetByIdsAsync(fallbackIds, cancellationToken);
                AddActiveRoles(effectiveRolesMap, rolesById);
            }
        }

        if (sources is not null)
        {
            var groupsByRole = effectiveRolesMap.Values.Where(static role => role.IsActive)
                .ToDictionary(role => role.Name, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
            foreach (Group group in groups)
            {
                foreach (GroupMapping mapping in group.Mappings.Where(static mapping => mapping.Type == MappingType.Role))
                {
                    string target = mapping.Target.Trim();
                    // Even an inactive named role prevents fallback to a different role by ID.
                    if (!directRoleNames.Contains(target) && resolvedNames?.Contains(target) != true
                        && Guid.TryParse(target, out Guid id) && effectiveRolesMap.TryGetValue(new RoleId(id), out Role? role))
                    {
                        target = role.Name;
                    }

                    groupsByRole.GetValueOrDefault(target)?.Add(group.Name);
                }
            }

            foreach ((string name, SortedSet<string> names) in groupsByRole)
            {
                sources.Add(new(name, directRoleNames.Contains(name), names.ToArray()));
            }
        }

        // 5. Convert to DTOs
        var dtos = effectiveRolesMap.Values.Select(role => new RoleDto(
            role.Id.Value,
            role.Name,
            role.DisplayName,
            role.Description,
            role.IsSystemRole,
            role.IsActive,
            role.Permissions
        )).ToList();

        return dtos;
    }

    private static void AddActiveRoles(Dictionary<RoleId, Role> effectiveRolesMap, IReadOnlyList<Role> roles)
    {
        foreach (Role role in roles)
        {
            if (role.IsActive)
            {
                effectiveRolesMap.TryAdd(role.Id, role);
            }
        }
    }
}
