namespace OpenIdentityStack.Application.Users.Commands;

/// <summary>
/// Command to validate user credentials.
/// </summary>
/// <param name="Email">The user's email address.</param>
/// <param name="Password">The user's password (plain text).</param>
/// <param name="Emergency">Deployment-owned recovery account and certificate verification from the TLS connection.</param>
public sealed record ValidateUserCredentialsCommand(
    string Email,
    string Password,
    EmergencySignInContext? Emergency = null);

public sealed record EmergencySignInContext(Guid DesignatedUserId, bool CertificateVerified);

/// <summary>
/// Result of validating user credentials.
/// </summary>
/// <param name="UserId">The authenticated user's ID.</param>
/// <param name="Email">The user's email.</param>
/// <param name="DisplayName">The user's display name.</param>
/// <param name="SecurityVersion">The security version observed during authentication.</param>
public sealed record ValidateUserCredentialsResult(
    UserId UserId,
    string Email,
    string DisplayName,
    long SecurityVersion = 0,
    bool RequiresPasswordChange = false);

/// <summary>
/// Use case interface for validating user credentials.
/// </summary>
public interface IValidateUserCredentialsUseCase
{
    /// <summary>
    /// Validates user credentials and returns user information if valid.
    /// </summary>
    /// <param name="command">The validate credentials command.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the operation.</returns>
    Task<Result<ValidateUserCredentialsResult>> ExecuteAsync(
        ValidateUserCredentialsCommand command,
        CancellationToken cancellationToken = default);
}
