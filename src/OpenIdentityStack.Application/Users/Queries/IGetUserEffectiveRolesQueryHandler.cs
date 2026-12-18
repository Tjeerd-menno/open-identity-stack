using OpenIdentityStack.Application.Roles.Queries;

using SharedKernel;
namespace OpenIdentityStack.Application.Users.Queries;

public sealed record RoleSource(string Role, bool Direct, IReadOnlyList<string> Groups);

/// <summary>
/// Handler interface for getting effective roles for a user.
/// </summary>
public interface IGetUserEffectiveRolesQueryHandler
{
    Task<Result<IReadOnlyList<RoleDto>>> HandleWithSourcesAsync(
        UserId userId, ICollection<RoleSource> sources, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all effective roles for a user (direct + group-mapped).
    /// </summary>
    /// <param name="userId">The user ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result containing the list of role DTOs.</returns>
    Task<Result<IReadOnlyList<RoleDto>>> HandleAsync(
        UserId userId,
        CancellationToken cancellationToken = default);
}
