using Microsoft.Extensions.Logging;

using SharedKernel;
namespace OpenIdentityStack.Application.Common.Logging;

/// <summary>
/// High-performance structured logging extensions for the application layer.
/// Uses source-generated LoggerMessage for optimal performance (CA1848 compliance).
/// </summary>
public static partial class ApplicationLoggerExtensions
{
    // User operations
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "User created successfully. UserId: {UserId}, Email: {Email}")]
    public static partial void LogUserCreated(this ILogger logger, Guid userId, string email);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "User operation failed. Operation: {Operation}, Error: {ErrorCode}")]
    public static partial void LogUserOperationFailed(this ILogger logger, string operation, string errorCode);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Information,
        Message = "User credentials validated. UserId: {UserId}")]
    public static partial void LogCredentialsValidated(this ILogger logger, Guid userId);

    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Warning,
        Message = "User credentials validation failed. Email: {Email}, Reason: {Reason}")]
    public static partial void LogCredentialsValidationFailed(this ILogger logger, string email, string reason);

    // Role operations
    [LoggerMessage(
        EventId = 2002,
        Level = LogLevel.Information,
        Message = "Role assigned to user. RoleId: {RoleId}, UserId: {UserId}")]
    public static partial void LogRoleAssigned(this ILogger logger, Guid roleId, Guid userId);
}
