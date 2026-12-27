using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;

namespace OpenIdentityStack.Application.Roles.Queries;
/// <summary>
/// Handler for getting user roles.
/// </summary>
public sealed class GetUserRolesQueryHandler : IGetUserRolesQueryHandler
{
    private readonly IUserRepository userRepository;
    private readonly IRoleRepository roleRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="GetUserRolesQueryHandler"/> class.
    /// </summary>
    /// <param name="userRepository">The user repository.</param>
    /// <param name="roleRepository">The role repository.</param>
    internal GetUserRolesQueryHandler(
        IUserRepository userRepository,
        IRoleRepository roleRepository)
    {
        this.userRepository = userRepository;
        this.roleRepository = roleRepository;
    }

    /// <inheritdoc />
    public async Task<Result<GetUserRolesResponse>> HandleAsync(
        UserId userId,
        bool activeOnly = true,
        CancellationToken cancellationToken = default)
    {
        // Validate user exists
        User? user = await this.userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return DomainError.NotFound("UserNotFound", "User not found.");
        }

        // Get the user's roles
        IReadOnlyList<AssignedRole> grants = await this.roleRepository.GetUserRoleGrantsAsync(userId, activeOnly, cancellationToken);

        var roleDtos = grants
            .Select(grant => RoleDtoMapper.ToDto(grant.Role) with { AssignedUntil = grant.AssignedUntil })
            .ToList();

        return new GetUserRolesResponse(userId.Value, roleDtos);
    }
}
