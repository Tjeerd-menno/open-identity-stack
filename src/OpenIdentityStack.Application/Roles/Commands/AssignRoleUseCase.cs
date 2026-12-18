using OpenIdentityStack.Application.Authorization;

using Microsoft.Extensions.Logging;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Common.Logging;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;

using SharedKernel;
namespace OpenIdentityStack.Application.Roles.Commands;
/// <summary>
/// Use case interface for assigning roles.
/// </summary>
public interface IAssignRoleUseCase
{
    /// <summary>
    /// Executes the assign role command.
    /// </summary>
    /// <param name="command">The command containing user and role IDs.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result indicating success or failure.</returns>
    Task<Result> ExecuteAsync(AssignRoleCommand command, CancellationToken cancellationToken = default);
}

/// <summary>
/// Use case for assigning a role to a user.
/// </summary>
public sealed class AssignRoleUseCase : IAssignRoleUseCase
{
    private readonly IUserRepository userRepository;
    private readonly IRoleRepository roleRepository;
    private readonly IAdministrativeApproval approval;
    private readonly IDateTimeProvider dateTimeProvider;
    private readonly IAuditLog auditLog;
    private readonly ILogger<AssignRoleUseCase> logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AssignRoleUseCase"/> class.
    /// </summary>
    /// <param name="userRepository">The user repository.</param>
    /// <param name="roleRepository">The role repository.</param>
    /// <param name="dateTimeProvider">The date/time provider.</param>
    /// <param name="auditLog">The audit log.</param>
    /// <param name="logger">The logger.</param>
    internal AssignRoleUseCase(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        IDateTimeProvider dateTimeProvider,
        IAuditLog auditLog,
        ILogger<AssignRoleUseCase> logger,
        IAdministrativeApproval approval)
    {
        this.userRepository = userRepository;
        this.roleRepository = roleRepository;
        this.approval = approval;
        this.dateTimeProvider = dateTimeProvider;
        this.auditLog = auditLog;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<Result> ExecuteAsync(
        AssignRoleCommand command,
        CancellationToken cancellationToken = default)
    {
        await this.approval.CaptureAuthorityAsync(cancellationToken);
        // Fetch entities sequentially to avoid DbContext concurrency issues
        User? user = await this.userRepository.GetByIdAsync(command.UserId, cancellationToken);
        Role? role = await this.roleRepository.GetByIdAsync(command.RoleId, cancellationToken);

        // Validate user exists
        if (user is null)
        {
            return Result.Failure(
                DomainError.NotFound("UserNotFound", "User not found."));
        }

        // Validate user is active
        if (user.Status == UserStatus.Disabled)
        {
            return Result.Failure(
                DomainError.Validation("UserDisabled", "Cannot assign role to a disabled user."));
        }

        // Validate role exists
        if (role is null)
        {
            return Result.Failure(
                DomainError.NotFound("RoleNotFound", "Role not found."));
        }

        // Validate role is active
        if (!role.IsActive)
        {
            return Result.Failure(
                DomainError.Validation("RoleDisabled", "Cannot assign a disabled role."));
        }

        // Check if already assigned
        bool isAssigned = await this.roleRepository.IsRoleAssignedAsync(
            command.UserId,
            command.RoleId,
            cancellationToken);

        if (isAssigned)
        {
            return Result.Failure(
                DomainError.Conflict("RoleAlreadyAssigned", "Role is already assigned to this user."));
        }

        if (command.Request is { } request &&
            (request.Approved.HasValue || request.UserId != command.UserId || request.RoleId != command.RoleId ||
             request.DurationMinutes != command.DurationMinutes || request.Justification != command.Reason ||
             role.IsSystemRole || UnrestrictedGrantPolicy.IncludesAllPermissions(role.Permissions)))
        {
            await this.auditLog.LogAsync(command.ActorId, "AccessRequest.ReviewBlocked", "AccessRequest",
                request.Id.ToString(), $"RoleId: {command.RoleId.Value}, Code: RequestChanged", CancellationToken.None);
            return DomainError.Conflict("RequestChanged", "The request is no longer eligible for approval.");
        }

        if (command.DurationMinutes is int minutes)
        {
            if (minutes is < 5 or > 1440 || string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 250 ||
                command.Reason.Any(char.IsControl) || user.Status != UserStatus.Active)
            {
                return DomainError.Validation("InvalidTemporaryAccess", "Choose an active user, 5 to 1440 minutes and a single-line reason of up to 250 characters.");
            }

            Result approved = await this.approval.RequireAsync("User.AssignTemporaryRole",
                $"user:{command.UserId.Value}/role:{command.RoleId.Value}/minutes:{minutes}", cancellationToken: cancellationToken);
            if (approved.IsFailure)
            {
                await this.auditLog.LogAsync(command.ActorId, "User.TemporaryRoleDenied", "User", command.UserId.Value.ToString(),
                    $"RoleId: {command.RoleId.Value}, Code: {approved.Error.Code}", CancellationToken.None);
                return approved.Error;
            }
        }
        else if (UnrestrictedGrantPolicy.IncludesAllPermissions(role.Permissions))
        {
            Result approvalResult = await this.approval.RequireAsync("User.AssignUnrestrictedRole", $"user:{command.UserId.Value}/role:{command.RoleId.Value}", cancellationToken: cancellationToken);
            if (approvalResult.IsFailure) { return approvalResult.Error; }
        }

        Result<RoleAssignment> assignmentResult = RoleAssignment.Create(
            command.UserId,
            command.RoleId,
            this.dateTimeProvider.UtcNow, command.DurationMinutes);

        if (assignmentResult.IsFailure)
        {
            return Result.Failure(assignmentResult.Error);
        }

        await this.roleRepository.AssignRoleAsync(assignmentResult.Value, cancellationToken);
        // Commit the decision, grant and justification in one optimistic save.
        command.Request?.Review(command.ActorId, this.dateTimeProvider.UtcNow, assignmentResult.Value.ExpiresAtUnixSeconds);
        this.auditLog.Stage(
            command.ActorId,
            command.DurationMinutes is null ? "User.RoleAssigned" : "User.TemporaryRoleAssigned",
            "User",
            command.UserId.Value.ToString(),
            $"RoleId: {command.RoleId.Value}, Role: {role.Name}" +
                (assignmentResult.Value.ExpiresAtUnixSeconds is long end
                    ? $", Expires: {DateTimeOffset.FromUnixTimeSeconds(end):O}, Reason: {command.Reason!.Trim()}" : string.Empty));

        await this.roleRepository.SaveChangesAsync(cancellationToken);
        await this.approval.RecordOutcomeAsync(true, CancellationToken.None);
        this.logger.LogRoleAssigned(command.RoleId.Value, command.UserId.Value);
        return Result.Success();
    }
}
