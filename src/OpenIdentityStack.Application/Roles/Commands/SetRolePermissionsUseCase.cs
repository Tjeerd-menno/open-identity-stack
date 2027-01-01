using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Domain.Roles;

namespace OpenIdentityStack.Application.Roles.Commands;

/// <summary>
/// Use case interface for replacing the permissions on a role.
/// </summary>
public interface ISetRolePermissionsUseCase
{
    /// <summary>
    /// Executes the set role permissions command.
    /// </summary>
    /// <param name="command">The command containing the permissions to set.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result containing the updated role or an error.</returns>
    Task<Result<RoleDto>> ExecuteAsync(SetRolePermissionsCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Use case for replacing all permissions on a role.
/// </summary>
public sealed class SetRolePermissionsUseCase : ISetRolePermissionsUseCase
{
    private readonly IRoleRepository roleRepository;
    private readonly IAdministrativeApproval approval;
    private readonly IPermissionAssignmentValidator permissionAssignmentValidator;

    internal SetRolePermissionsUseCase(
        IRoleRepository roleRepository,
        IPermissionAssignmentValidator permissionAssignmentValidator,
        IAdministrativeApproval approval)
    {
        this.roleRepository = roleRepository;
        this.approval = approval;
        this.permissionAssignmentValidator = permissionAssignmentValidator;
    }

    /// <inheritdoc />
    public async Task<Result<RoleDto>> ExecuteAsync(
        SetRolePermissionsCommand command,
        CancellationToken cancellationToken = default)
    {
        await this.approval.CaptureAuthorityAsync(cancellationToken);
        Role? role = await this.roleRepository.GetByIdAsync(command.RoleId, cancellationToken);
        if (role is null)
        {
            return RoleErrors.NotFound;
        }

        if (command.Configuration is RoleConfigurationChange change)
        {
            if (role.Revision != change.ExpectedRevision || role.Name != change.Name)
            {
                return DomainError.Conflict("Role.Revision", "Role changed. Review the current configuration.");
            }
            if (string.IsNullOrWhiteSpace(change.DisplayName) || change.DisplayName.Length > 100 || change.DisplayName.Any(char.IsControl) ||
                command.Permissions.Any(string.IsNullOrWhiteSpace) ||
                command.Permissions.Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != command.Permissions.Count)
            {
                return DomainError.Validation("Role.Configuration", "Supply a display name and distinct permission keys.");
            }
            if (!role.IsActive || role.IsSystemRole || role.Name is "super-admin" or "user-admin" or "session-admin" or "audit-viewer" or "application-admin" ||
                role.Permissions.Concat(command.Permissions).Any(p => p.Contains('*') || Permissions.IsPlatformPermission(p.Trim().ToLowerInvariant())))
            {
                return DomainError.Forbidden("Role.Protected", "Only active business roles with concrete application permissions can be reconciled.");
            }
        }

        IReadOnlyList<string> newPermissions = command.Permissions
            .Except(role.Permissions, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (UnrestrictedGrantPolicy.IncludesAllPermissions(newPermissions))
        {
            Result approvalResult = await this.approval.RequireAsync("Role.GrantUnrestricted", role.Id.Value.ToString(), command.AcknowledgeWildcardGrant, cancellationToken);
            if (approvalResult.IsFailure) { return approvalResult.Error; }
        }
        Result validationResult = await this.permissionAssignmentValidator.ValidateAssignableAsync(
            command.Configuration is null ? newPermissions : command.Permissions,
            command.AcknowledgeWildcardGrant,
            cancellationToken);
        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        if (command.Configuration is not null) { role.UpdateDisplayName(command.Configuration.DisplayName); }
        role.SetPermissions(command.Permissions);
        await this.roleRepository.SaveChangesAsync(cancellationToken);
        await this.approval.RecordOutcomeAsync(true, cancellationToken);

        return RoleDtoMapper.ToDto(role);
    }
}
