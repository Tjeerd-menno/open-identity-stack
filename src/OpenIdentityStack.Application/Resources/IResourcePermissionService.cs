using SharedKernel;

namespace OpenIdentityStack.Application.Resources;

public sealed record ResourceTokenRequest(
    string ClientId,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<string> RequestedResources,
    UserId? UserId,
    IReadOnlyList<string>? OriginalPermissions = null,
    IReadOnlyList<string>? OriginalAudiences = null,
    IReadOnlyList<string>? UserPermissions = null,
    long? AuthorityRevision = null)
{
    internal bool AdministrativeResourceVerified { get; init; }
}

public sealed record ResourceTokenProjection(
    IReadOnlyList<string> Audiences,
    IReadOnlyList<string> Permissions,
    IReadOnlyDictionary<Guid, long> GrantRevisions);

public sealed record PermissionExplanation(string Permission, bool AllowedByClient, IReadOnlyList<string> MatchingRoles, bool Included);

public sealed record AccessExplanation(string? Blocker, IReadOnlyList<PermissionExplanation> Permissions,
    IReadOnlyList<Users.Queries.RoleSource> RoleSources);

public interface IAccessExplorer
{
    Task<AccessExplanation> ExplainAsync(Guid applicationId, Guid resourceId, UserId userId, CancellationToken cancellationToken = default);
    Task<AccessExplanation> GetCeilingAsync(Guid applicationId, Guid resourceId, UserId userId, CancellationToken cancellationToken);
}

public interface IResourcePermissionService
{
    Task<Result<ResourceTokenProjection>> ProjectAsync(ResourceTokenRequest request, CancellationToken cancellationToken = default);
}
