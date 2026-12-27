using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Infrastructure.ApplicationPermissions;

public sealed class RolePermissionDependencyReader : IRolePermissionDependencyReader
{
    private readonly OpenIdentityStackDbContext dbContext;

    public RolePermissionDependencyReader(OpenIdentityStackDbContext dbContext)
    {
        this.dbContext = dbContext;
    }

    public async Task<IReadOnlyList<RoleAssignmentDependency>> GetDependenciesAsync(
        string fullPermissionKey,
        CancellationToken cancellationToken = default)
    {
        string normalized = fullPermissionKey.Trim().ToLowerInvariant();
        int separator = normalized.LastIndexOf(':');
        string resourceWildcard = separator < 0 ? normalized : normalized[..separator] + ":*";
        bool matchesPlatformWildcard = PermissionSemantics.Matches(PermissionSemantics.PlatformWildcard, normalized);

        // Use PostgreSQL JSONB containment operator to filter in the database
        // The @> operator checks if the left JSONB value contains the right JSONB value
        List<RoleAssignmentDependency> dependencies = await this.dbContext.Roles
            .AsNoTracking()
            .Where(role =>
                EF.Functions.JsonContains(role.Permissions, $"[\"{normalized}\"]") ||
                EF.Functions.JsonContains(role.Permissions, $"[\"{resourceWildcard}\"]") ||
                (matchesPlatformWildcard && EF.Functions.JsonContains(role.Permissions, "[\"*\"]")))
            .Select(role => new RoleAssignmentDependency(
                normalized,
                DependencyType.Role,
                role.Id.Value.ToString(),
                role.DisplayName,
                role.IsActive,
                role.IsActive ? DependencyImpact.BlocksRetirement : DependencyImpact.WarningOnly))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return dependencies;
    }
}
