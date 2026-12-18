using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;

using SharedKernel;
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

        // Map to role DTOs
        var roleDtos = grants.Select(grant => new RoleDto(
            grant.Role.Id.Value,
            grant.Role.Name,
            grant.Role.DisplayName,
            grant.Role.Description,
            grant.Role.IsSystemRole,
            grant.Role.IsActive,
            grant.Role.Permissions) { AssignedUntil = grant.AssignedUntil }).ToList();

        return new GetUserRolesResponse(userId.Value, roleDtos);
    }
}
