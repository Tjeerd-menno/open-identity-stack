using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Users;

namespace OpenIdentityStack.Application.Users.Commands;

/// <summary>
/// Implementation of the delete user use case.
/// </summary>
public sealed class DeleteUserUseCase : IDeleteUserUseCase
{
    private readonly IUserRepository userRepository;
    private readonly IAuditLog auditLog;

    internal DeleteUserUseCase(IUserRepository userRepository, IAuditLog auditLog)
    {
        this.userRepository = userRepository;
        this.auditLog = auditLog;
    }

    /// <inheritdoc />
    public async Task<Result> ExecuteAsync(
        DeleteUserCommand command,
        CancellationToken cancellationToken = default)
    {
        User? user = await this.userRepository.GetByIdAsync(command.UserId, cancellationToken);
        if (user is null)
        {
            return UserErrors.NotFound;
        }

        if (await this.userRepository.IsDirectoryManagedAsync(user.Id, cancellationToken))
        {
            await this.auditLog.LogAsync(command.ActorId, "User.DirectoryRetentionDenied", "User", user.Id.Value.ToString(),
                "The source account and its federation evidence must be retained.", cancellationToken);
            return DomainError.Forbidden("User.DirectoryManaged", "This account is managed by a directory. Deactivate it through its source.");
        }

        if (user.UpstreamIdentities.Any(identity => identity.IsQuarantined))
        {
            await this.auditLog.LogAsync(command.ActorId, "User.QuarantinedIdentityDeletionDenied", "User",
                user.Id.Value.ToString(), "Retained association evidence cannot be erased by ordinary account deletion.", cancellationToken);
            return UpstreamIdentityErrors.QuarantineRetentionRequired;
        }

        await this.userRepository.DeleteAsync(user, cancellationToken);
        await this.userRepository.SaveChangesAsync(cancellationToken);

        await this.auditLog.LogAsync(
            command.ActorId,
            "User.Deleted",
            "User",
            user.Id.Value.ToString(),
            $"Email: {user.Email}",
            cancellationToken);

        return Result.Success();
    }
}
