using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using SharedKernel;

namespace OpenIdentityStack.Application.Authentication;

public sealed class TemporaryAccessDeadline
{
    public DateTimeOffset? ExpiresAt { get; internal set; }
}

internal sealed class TokenPermissionSnapshot : ITokenPermissionSnapshot
{
    private readonly IGetUserEffectiveRolesQueryHandler roles;
    private readonly TemporaryAccessDeadline deadline;

    public TokenPermissionSnapshot(IGetUserEffectiveRolesQueryHandler roles, TemporaryAccessDeadline deadline)
    {
        this.roles = roles;
        this.deadline = deadline;
    }

    public async Task<Result<TokenPermissionSnapshotResult>> GetAsync(UserId userId, CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<RoleDto>> result = await this.roles.HandleAsync(userId, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error;
        }

        this.deadline.ExpiresAt = result.Value.Where(static role => role.IsActive).Min(static role => role.AssignedUntil);
        IReadOnlyList<string> permissions = result.Value
            .Where(static role => role.IsActive)
            .SelectMany(static role => role.Permissions)
            .ToArray();
        return new TokenPermissionSnapshotResult(result.Value, permissions);
    }
}
