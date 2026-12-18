using SharedKernel;
namespace OpenIdentityStack.Api.Users;

/// <summary>
/// Response for a single user.
/// </summary>
/// <param name="Id">The user ID.</param>
/// <param name="Email">The user's email.</param>
/// <param name="DisplayName">The user's display name.</param>
/// <param name="Status">The user's status.</param>
/// <param name="MfaEnabled">Whether MFA is enabled.</param>
/// <param name="LastLoginAt">The last login time.</param>
/// <param name="CreatedAt">When the user was created.</param>
/// <param name="ModifiedAt">When the user was last modified.</param>
/// <param name="Profile">Optional profile attributes.</param>
public sealed record UserResponse(
    Guid Id,
    string Email,
    string DisplayName,
    string Status,
    bool MfaEnabled,
    DateTimeOffset? LastLoginAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ModifiedAt,
    UserProfileResponse Profile)
{
    public bool EmailVerified { get; init; }
    public IReadOnlyList<EmailVerificationEvidenceResponse> EmailVerificationEvidence { get; init; } = [];
}

public sealed record EmailVerificationEvidenceResponse(string Email, Guid? ProviderId, string? Issuer, DateTimeOffset VerifiedAt, DateTimeOffset? WithdrawnAt);

/// <summary>
/// Response for a user in a list.
/// </summary>
/// <param name="Id">The user ID.</param>
/// <param name="Email">The user's email.</param>
/// <param name="DisplayName">The user's display name.</param>
/// <param name="Status">The user's status.</param>
/// <param name="CreatedAt">When the user was created.</param>
public sealed record UserListItemResponse(
    Guid Id,
    string Email,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>
/// Paginated response for listing users.
/// </summary>
/// <param name="Items">The list of users.</param>
/// <param name="TotalCount">The total number of users.</param>
/// <param name="Page">The current page number.</param>
/// <param name="PageSize">The page size.</param>
/// <param name="TotalPages">The total number of pages.</param>
public sealed record UserListResponse(
    IReadOnlyList<UserListItemResponse> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int TotalPages);

/// <summary>
/// Response for user creation.
/// </summary>
/// <param name="Id">The created user's ID.</param>
/// <param name="Email">The user's email.</param>
/// <param name="DisplayName">The user's display name.</param>
/// <param name="Status">The user's status.</param>
/// <param name="CreatedAt">When the user was created.</param>
public sealed record CreateUserResponse(
    Guid Id,
    string Email,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAt);

/// <summary>
/// Receipt for a successful user update.
/// </summary>
/// <param name="UserId">The updated user's ID.</param>
/// <param name="UpdatedAt">When the update completed, in UTC.</param>
public sealed record UpdateUserResponse(
    Guid UserId,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Response for disable/enable operations.
/// </summary>
/// <param name="UserId">The user ID.</param>
/// <param name="Timestamp">When the operation occurred.</param>
public sealed record UserStatusChangeResponse(
    Guid UserId,
    DateTimeOffset Timestamp);

/// <summary>
/// Response for password reset.
/// </summary>
/// <param name="UserId">The user ID.</param>
/// <param name="ResetAt">When the password was reset.</param>
public sealed record PasswordResetResponse(
    Guid UserId,
    DateTimeOffset ResetAt);

/// <summary>Receipt for a role assigned to a user.</summary>
public sealed record TemporaryRoleRequest(int DurationMinutes, string Reason);

public sealed record AssignRoleResponse(Guid UserId, Guid RoleId, DateTimeOffset AssignedAt);

/// <summary>Receipt for a role removed from a user.</summary>
public sealed record UnassignRoleResponse(Guid UserId, Guid RoleId, DateTimeOffset UnassignedAt);

/// <summary>
/// Response for a single upstream identity.
/// </summary>
/// <param name="ProviderId">The upstream provider ID.</param>
/// <param name="ProviderName">The provider name.</param>
/// <param name="SubjectId">The subject ID from the upstream provider.</param>
/// <param name="Email">The email from the upstream provider.</param>
/// <param name="LinkedAt">When the identity was linked.</param>
/// <param name="LastLoginAt">The last login time via this identity.</param>
public sealed record UpstreamIdentityResponse(
    Guid ProviderId,
    string ProviderName,
    string SubjectId,
    string? Email,
    DateTimeOffset LinkedAt,
    DateTimeOffset? LastLoginAt,
    string? Issuer = null,
    string AssociationEvidence = "Unknown",
    bool IsQuarantined = true);

/// <summary>
/// Response for listing user upstream identities.
/// </summary>
/// <param name="Items">The list of upstream identities.</param>
public sealed record UpstreamIdentitiesResponse(
    IReadOnlyList<UpstreamIdentityResponse> Items);

/// <summary>
/// Response for linking an upstream identity.
/// </summary>
/// <param name="UserId">The user ID.</param>
/// <param name="ProviderId">The upstream provider ID.</param>
/// <param name="SubjectId">The subject ID.</param>
/// <param name="LinkedAt">When the identity was linked.</param>
public sealed record LinkUpstreamIdentityResponse(
    Guid UserId,
    Guid ProviderId,
    string SubjectId,
    DateTimeOffset LinkedAt);

/// <summary>
/// User profile attributes exposed as OpenID Connect standard profile claims.
/// </summary>
public sealed record UserProfileResponse(
    string? GivenName,
    string? FamilyName,
    string? MiddleName,
    string? Nickname,
    string? PreferredUsername,
    string? Profile,
    string? Picture,
    string? Website,
    string? Gender,
    string? Birthdate,
    string? ZoneInfo,
    string? Locale,
    UserAddressResponse? Address,
    string? PhoneNumber,
    bool PhoneNumberVerified);

/// <summary>
/// The OpenID Connect standard <c>address</c> claim components.
/// </summary>
public sealed record UserAddressResponse(
    string? Formatted,
    string? StreetAddress,
    string? Locality,
    string? Region,
    string? PostalCode,
    string? Country);
