using System.Text.RegularExpressions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;

namespace OpenIdentityStack.Domain.Users;

/// <summary>
/// Represents a user who can authenticate to the system.
/// </summary>
public sealed partial class User : AggregateRoot<UserId>
{
    private static readonly Regex emailRegex = GenerateEmailRegex();
    private readonly List<UpstreamIdentity> upstreamIdentities = [];
    private readonly List<EmailVerificationEvidence> emailVerificationEvidence = [];

    public IReadOnlyList<EmailVerificationEvidence> EmailVerificationEvidence => this.emailVerificationEvidence.AsReadOnly();

    public bool EmailVerified => !string.IsNullOrWhiteSpace(this.Email) &&
        this.emailVerificationEvidence.Any(e => e.WithdrawnAt is null && e.NormalizedEmail == this.NormalizedEmail);
    public void RecordProviderEmailVerification(
        UpstreamProvider provider, string? issuer, string? email, bool verified, DateTimeOffset verifiedAt)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!provider.TrustEmailVerification || !verified || string.IsNullOrWhiteSpace(issuer) ||
            string.IsNullOrWhiteSpace(email) || !string.Equals(email.Trim(), this.NormalizedEmail, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!this.emailVerificationEvidence.Any(e => e.ProviderId == provider.Id.Value &&
            e.Issuer == issuer && e.NormalizedEmail == this.NormalizedEmail && e.WithdrawnAt is null))
        {
            this.emailVerificationEvidence.Add(new EmailVerificationEvidence(this.Email, provider.Id.Value, issuer, verifiedAt));
            this.EmailEvidenceRevision = Guid.NewGuid();
        }
    }

    public Guid ProfileRevision { get; private set; } = Guid.NewGuid();

    public bool RequiresPasswordChange { get; private set; }

    public bool OwnsProfile() => (this.HasPassword() || this.IsPasswordless) &&
        this.upstreamIdentities.All(link => link.AssociationEvidence == IdentityAssociationEvidence.UserConfirmed);

    public Guid CredentialRevision { get; private set; }

    public Guid EmailEvidenceRevision { get; private set; }

    public bool WithdrawProviderEmailVerification(Guid providerId, DateTimeOffset withdrawnAt)
    {
        string[] affectedAddresses = this.emailVerificationEvidence
            .Where(e => e.ProviderId == providerId && e.WithdrawnAt is null)
            .Select(e => e.NormalizedEmail).Distinct(StringComparer.Ordinal).ToArray();
        foreach (EmailVerificationEvidence evidence in this.emailVerificationEvidence.Where(e => e.ProviderId == providerId))
        {
            evidence.Withdraw(withdrawnAt);
        }

        if (affectedAddresses.Length > 0)
        {
            this.EmailEvidenceRevision = Guid.NewGuid();
        }

        // Old-address credentials also lose their assertion when their last source is withdrawn.
        bool invalidated = affectedAddresses.Any(address => !this.emailVerificationEvidence
            .Any(e => e.NormalizedEmail == address && e.WithdrawnAt is null));
        if (invalidated)
        {
            this.CredentialRevision = Guid.NewGuid();
        }

        return invalidated;
    }

    public string Email { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the normalized (uppercase) email for lookups.
    /// </summary>
    public string NormalizedEmail { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string? GivenName { get; private set; }

    public string? FamilyName { get; private set; }

    public string? MiddleName { get; private set; }

    public string? Nickname { get; private set; }

    public string? PreferredUsername { get; private set; }

    /// <summary>
    /// Gets the normalized (uppercase) preferred username for case-insensitive lookups.
    /// </summary>
    public string? NormalizedPreferredUsername { get; private set; }

    /// <summary>
    /// Gets the user's profile page URL.
    /// </summary>
    public string? Profile { get; private set; }

    /// <summary>
    /// Gets the user's profile picture URL.
    /// </summary>
    public string? Picture { get; private set; }

    /// <summary>
    /// Gets the user's website URL.
    /// </summary>
    public string? Website { get; private set; }

    public string? Gender { get; private set; }

    public string? Birthdate { get; private set; }

    /// <summary>
    /// Gets the user's time zone identifier.
    /// </summary>
    public string? ZoneInfo { get; private set; }

    public string? Locale { get; private set; }

    /// <summary>
    /// Gets the user's postal address, exposed as the OpenID Connect <c>address</c> claim.
    /// </summary>
    public Address? Address { get; private set; }

    public string? PhoneNumber { get; private set; }

    /// <summary>
    /// Gets whether the phone number has been verified. Phone verification is not currently
    /// supported, so profile writes cannot assert this value.
    /// </summary>
    public bool PhoneNumberVerified { get; private set; }

    /// <summary>
    /// Gets the hashed password. Null for federated-only users.
    /// </summary>
    public string? PasswordHash { get; private set; }
    public bool IsPasswordless { get; private set; }

    public void RemovePassword()
    {
        if (!this.HasPassword() || !this.CanAuthenticate()) { throw new InvalidOperationException("No active password."); }
        this.PasswordHash = null;
        this.IsPasswordless = true;
        this.ChangeAuthenticator(null);
    }

    public void ChangeAuthenticator(string? protectedSeed)
    {
        this.MfaSecret = protectedSeed;
        this.MfaEnabled = protectedSeed is not null;
        this.SecurityVersion++;
        this.CredentialRevision = Guid.NewGuid();
    }

    /// <summary>
    /// Gets the current status of the user account.
    /// </summary>
    public UserStatus Status { get; private set; }

    /// <summary>
    /// Gets whether MFA is enabled for this user.
    /// </summary>
    public bool MfaEnabled { get; private set; }

    public bool DirectoryDisabled { get; private set; }

    public bool LocalSuspension { get; private set; }

    public Result SetDirectoryEnabled(bool enabled, IDateTimeProvider clock)
    {
        if (this.DirectoryDisabled == !enabled) { return Result.Success(); }
        if (!enabled)
        {
            this.LocalSuspension = this.Status == UserStatus.Disabled;
            if (!this.LocalSuspension)
            {
                Result result = this.Disable("Directory deactivated account", clock);
                if (result.IsFailure) { return result; }
            }
            this.DirectoryDisabled = true;
        }
        else
        {
            this.DirectoryDisabled = false;
            if (!this.LocalSuspension) { return this.Enable(clock); }
            this.LocalSuspension = false;
        }
        this.SetModified(clock.UtcNow);
        return Result.Success();
    }

    public Result UpdateDirectoryProfile(string email, string displayName, string? givenName, string? familyName, IDateTimeProvider clock)
    {
        UserProfileData profile = this.GetProfileData() with { GivenName = givenName, FamilyName = familyName };
        Result validation = ValidateUserInput(email, displayName, profile);
        if (validation.IsFailure) { return validation; }
        string normalized = email.Trim().ToUpperInvariant();
        if (this.Email == email.Trim() && this.DisplayName == displayName.Trim()
            && this.GivenName == givenName && this.FamilyName == familyName) { return Result.Success(); }
        if (this.NormalizedEmail != normalized)
        {
            foreach (EmailVerificationEvidence proof in this.emailVerificationEvidence) { proof.Withdraw(clock.UtcNow); }
            this.EmailEvidenceRevision = Guid.NewGuid();
            this.CredentialRevision = Guid.NewGuid();
        }
        this.Email = email.Trim();
        this.NormalizedEmail = normalized;
        this.DisplayName = displayName.Trim();
        this.ApplyProfileData(profile);
        this.ProfileRevision = Guid.NewGuid();
        this.SetModified(clock.UtcNow);
        return Result.Success();
    }

    /// <summary>
    /// Gets the encrypted TOTP secret if MFA is enabled.
    /// </summary>
    public string? MfaSecret { get; private set; }

    /// <summary>
    /// Gets the last successful login time.
    /// </summary>
    public DateTimeOffset? LastLoginAt { get; private set; }

    /// <summary>
    /// Monotonically increasing credential epoch. Sessions created before the
    /// current value are permanently invalid after a password reset or disable.
    /// </summary>
    public long SecurityVersion { get; private set; }

    /// <summary>
    /// Gets the linked upstream identities for federated login.
    /// </summary>
    public IReadOnlyList<UpstreamIdentity> UpstreamIdentities => this.upstreamIdentities.AsReadOnly();

    // EF Core constructor
    private User() : base() { }

    private User(
        UserId id,
        string email,
        string displayName,
        string? passwordHash,
        UserProfileData? profile,
        DateTimeOffset createdAt) : base(id)
    {
        this.Email = email;
        this.NormalizedEmail = email.ToUpperInvariant();
        this.DisplayName = displayName;
        ApplyProfileData(profile);
        this.PasswordHash = passwordHash;
        this.Status = passwordHash is null ? UserStatus.Active : UserStatus.PendingVerification;
        this.MfaEnabled = false;
        this.MfaSecret = null;
        this.LastLoginAt = null;
        this.SecurityVersion = 0;
        this.CreatedAt = createdAt;
    }

    /// <summary>
    /// Creates a new local user with email and password.
    /// </summary>
    public static Result<User> CreateLocal(
        string email,
        string displayName,
        string passwordHash,
        IDateTimeProvider dateTimeProvider,
        UserProfileData? profile = null)
    {
        Result validationResult = ValidateUserInput(email, displayName, profile);
        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            return UserErrors.PasswordRequired;
        }

        var user = new User(
            UserId.Create(),
            email.Trim(),
            displayName.Trim(),
            passwordHash,
            profile,
            dateTimeProvider.UtcNow);

        user.RaiseDomainEvent(new UserDomainEvents.UserCreated(
            user.Id,
            user.Email,
            user.DisplayName,
            dateTimeProvider.UtcNow));

        return user;
    }

    /// <summary>
    /// Creates a new active local account for controlled installation bootstrap.
    /// Activation is independent of email verification and cannot reactivate an existing account.
    /// </summary>
    public static Result<User> CreateBootstrap(
        string email,
        string displayName,
        string passwordHash,
        IDateTimeProvider dateTimeProvider,
        UserProfileData? profile = null)
    {
        Result<User> result = CreateLocal(email, displayName, passwordHash, dateTimeProvider, profile);
        if (result.IsSuccess)
        {
            result.Value.Status = UserStatus.Active;
        }

        return result;
    }

    /// <summary>
    /// Creates a new federated user (no password).
    /// </summary>
    public static Result<User> CreateFederated(
        string email,
        string displayName,
        IDateTimeProvider dateTimeProvider,
        UserProfileData? profile = null)
    {
        Result validationResult = ValidateUserInput(email, displayName, profile);
        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        var user = new User(
            UserId.Create(),
            email.Trim(),
            displayName.Trim(),
            passwordHash: null,
            profile,
            dateTimeProvider.UtcNow);

        user.RaiseDomainEvent(new UserDomainEvents.UserCreated(
            user.Id,
            user.Email,
            user.DisplayName,
            dateTimeProvider.UtcNow));

        return user;
    }

    /// <summary>
    /// Creates a new federated user with an upstream identity.
    /// </summary>
    public static Result<User> CreateFederated(
        string email,
        string displayName,
        UpstreamProviderId providerId,
        string providerName,
        string subjectId,
        UserProfileData? profile = null,
        string? issuer = null)
    {
        return CreateFederatedWithIdentity(email, displayName, providerId, providerName, subjectId, profile, issuer, false);
    }

    /// <summary>Provisions a new account from a validated identity after excluding existing account collisions.</summary>
    public static Result<User> ProvisionFederated(string email, string displayName, UpstreamProviderId providerId, string providerName, string subjectId, string issuer, UserProfileData? profile = null)
    {
        return CreateFederatedWithIdentity(email, displayName, providerId, providerName, subjectId, profile, issuer, true);
    }

    private static Result<User> CreateFederatedWithIdentity(string email, string displayName, UpstreamProviderId providerId, string providerName, string subjectId, UserProfileData? profile, string? issuer, bool newAccount)
    {
        Result validationResult = ValidateFederatedUserInput(email, displayName, profile);
        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        Result<UpstreamIdentity> identityResult = newAccount && issuer is not null
            ? UpstreamIdentity.CreateForNewAccount(providerId, providerName, subjectId, email, issuer)
            : UpstreamIdentity.Create(providerId, providerName, subjectId, email, issuer);
        if (identityResult.IsFailure)
        {
            return identityResult.Error;
        }

        var user = new User(
            UserId.Create(),
            email?.Trim() ?? string.Empty,
            displayName?.Trim() ?? email?.Split('@')[0] ?? "User",
            passwordHash: null,
            profile,
            DateTimeOffset.UtcNow);

        user.upstreamIdentities.Add(identityResult.Value);

        return user;
    }

    /// <summary>
    /// Verifies the user's email, activating the account.
    /// </summary>
    public Result VerifyEmail(IDateTimeProvider dateTimeProvider)
    {
        if (this.Status != UserStatus.PendingVerification)
        {
            return UserErrors.InvalidStatusTransition(this.Status, UserStatus.Active);
        }

        this.emailVerificationEvidence.Add(new EmailVerificationEvidence(this.Email, null, null, dateTimeProvider.UtcNow));
        this.EmailEvidenceRevision = Guid.NewGuid();
        this.Status = UserStatus.Active;
        this.SetModified(dateTimeProvider.UtcNow);

        this.RaiseDomainEvent(new UserDomainEvents.UserEmailVerified(this.Id, dateTimeProvider.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Disables the user account.
    /// </summary>
    public Result Disable(string reason, IDateTimeProvider dateTimeProvider)
    {
        if (this.Status == UserStatus.Disabled)
        {
            if (this.DirectoryDisabled && !this.LocalSuspension)
            {
                this.LocalSuspension = true;
                this.SetModified(dateTimeProvider.UtcNow);
                return Result.Success();
            }
            return UserErrors.AlreadyDisabled;
        }

        if (this.Status == UserStatus.PendingVerification)
        {
            return UserErrors.InvalidStatusTransition(this.Status, UserStatus.Disabled);
        }

        this.Status = UserStatus.Disabled;
        this.SecurityVersion++;
        this.SetModified(dateTimeProvider.UtcNow);

        this.RaiseDomainEvent(new UserDomainEvents.UserDisabled(this.Id, reason, dateTimeProvider.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Re-enables a disabled user account.
    /// </summary>
    public Result Enable(IDateTimeProvider dateTimeProvider)
    {
        if (this.DirectoryDisabled)
        {
            return UserErrors.AccountDisabled;
        }
        if (this.Status != UserStatus.Disabled)
        {
            return UserErrors.NotDisabled;
        }

        this.Status = UserStatus.Active;
        this.SetModified(dateTimeProvider.UtcNow);

        this.RaiseDomainEvent(new UserDomainEvents.UserEnabled(this.Id, dateTimeProvider.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Records a successful login.
    /// </summary>
    public void RecordLogin(IDateTimeProvider dateTimeProvider)
    {
        this.LastLoginAt = dateTimeProvider.UtcNow;
        this.SetModified(dateTimeProvider.UtcNow);

        this.RaiseDomainEvent(new UserDomainEvents.UserLoggedIn(this.Id, dateTimeProvider.UtcNow));
    }

    /// <summary>
    /// Updates the user's password.
    /// </summary>
    public Result SetPassword(string newPasswordHash, IDateTimeProvider dateTimeProvider)
    {
        if (this.IsPasswordless)
        {
            return UserErrors.Passwordless;
        }

        if (string.IsNullOrWhiteSpace(newPasswordHash))
        {
            return UserErrors.PasswordRequired;
        }

        this.PasswordHash = newPasswordHash;
        this.SecurityVersion++;
        this.CredentialRevision = Guid.NewGuid();
        this.SetModified(dateTimeProvider.UtcNow);

        this.RaiseDomainEvent(new UserDomainEvents.UserPasswordChanged(this.Id, dateTimeProvider.UtcNow));

        return Result.Success();
    }

    /// <summary>
    /// Updates the user's display name.
    /// </summary>
    public Result UpdateDisplayName(string displayName, IDateTimeProvider dateTimeProvider)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return UserErrors.DisplayNameRequired;
        }

        if (displayName.Length > 256)
        {
            return UserErrors.DisplayNameTooLong;
        }

        this.DisplayName = displayName.Trim();
        this.ProfileRevision = Guid.NewGuid();
        this.SetModified(dateTimeProvider.UtcNow);

        return Result.Success();
    }

    /// <summary>
    /// Replaces the user's optional profile attributes.
    /// </summary>
    public Result UpdateProfile(UserProfileData profile, IDateTimeProvider dateTimeProvider)
    {
        Result validationResult = ValidateProfileData(profile);
        if (validationResult.IsFailure)
        {
            return validationResult.Error;
        }

        ApplyProfileData(profile);
        this.ProfileRevision = Guid.NewGuid();
        this.SetModified(dateTimeProvider.UtcNow);
        return Result.Success();
    }

    /// <summary>
    /// Returns the user's optional profile attributes.
    /// </summary>
    public UserProfileData GetProfileData() => new(
        this.GivenName,
        this.FamilyName,
        this.MiddleName,
        this.Nickname,
        this.PreferredUsername,
        this.Profile,
        this.Picture,
        this.Website,
        this.Gender,
        this.Birthdate,
        this.ZoneInfo,
        this.Locale,
        this.Address,
        this.PhoneNumber,
        this.PhoneNumberVerified);

    /// <summary>
    /// Checks if the user can authenticate.
    /// </summary>
    public bool CanAuthenticate() => this.Status == UserStatus.Active && !this.RequiresPasswordChange;

    public void AdvanceSecurityVersion(IDateTimeProvider dateTimeProvider)
    {
        this.SecurityVersion++;
        this.SetModified(dateTimeProvider.UtcNow);
    }

    /// <summary>
    /// Checks if the user has a password set.
    /// </summary>
    public bool HasPassword() => this.PasswordHash is not null;

    /// <summary>
    /// Links an upstream identity to this user.
    /// </summary>
    public Result LinkUpstreamIdentity(
        UpstreamProviderId providerId,
        string providerName,
        string subjectId,
        string? email, string? issuer = null)
    {
        if (this.upstreamIdentities.Any(i => i.ProviderId == providerId))
        {
            return UpstreamIdentityErrors.AlreadyLinked;
        }

        Result<UpstreamIdentity> identityResult = UpstreamIdentity.Create(providerId, providerName, subjectId, email, issuer);
        if (identityResult.IsFailure)
        {
            return identityResult.Error;
        }

        this.upstreamIdentities.Add(identityResult.Value);
        return Result.Success();
    }

    /// <summary>
    /// Gets the upstream identity for a specific provider.
    /// </summary>
    public UpstreamIdentity? GetUpstreamIdentity(UpstreamProviderId providerId) =>
        this.upstreamIdentities.FirstOrDefault(i => i.ProviderId == providerId);

    /// <summary>
    /// Unlinks an upstream identity from this user.
    /// </summary>
    public Result UnlinkUpstreamIdentity(UpstreamProviderId providerId)
    {
        UpstreamIdentity? identity = this.upstreamIdentities.FirstOrDefault(i => i.ProviderId == providerId);
        if (identity is null)
        {
            return UpstreamIdentityErrors.NotLinked;
        }

        if (identity.IsQuarantined)
        {
            return UpstreamIdentityErrors.QuarantineRetentionRequired;
        }

        this.upstreamIdentities.Remove(identity);
        return Result.Success();
    }

    private static Result ValidateUserInput(string email, string displayName, UserProfileData? profile)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return UserErrors.EmailRequired;
        }

        string trimmedEmail = email.Trim();
        if (trimmedEmail.Length > 256)
        {
            return UserErrors.EmailTooLong;
        }

        if (!emailRegex.IsMatch(trimmedEmail))
        {
            return UserErrors.EmailInvalidFormat;
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return UserErrors.DisplayNameRequired;
        }

        string trimmedDisplayName = displayName.Trim();
        if (trimmedDisplayName.Length > 256)
        {
            return UserErrors.DisplayNameTooLong;
        }

        return ValidateProfileData(profile);
    }

    private static Result ValidateFederatedUserInput(string? email, string? displayName, UserProfileData? profile)
    {
        // Email is optional for federated users
        if (!string.IsNullOrWhiteSpace(email))
        {
            string trimmedEmail = email.Trim();
            if (trimmedEmail.Length > 256)
            {
                return UserErrors.EmailTooLong;
            }

            if (!emailRegex.IsMatch(trimmedEmail))
            {
                return UserErrors.EmailInvalidFormat;
            }
        }

        // Display name is optional - we'll use email prefix or default
        if (!string.IsNullOrWhiteSpace(displayName) && displayName.Trim().Length > 256)
        {
            return UserErrors.DisplayNameTooLong;
        }

        return ValidateProfileData(profile);
    }

    private static Result ValidateProfileData(UserProfileData? profile)
    {
        if (profile is null)
        {
            return Result.Success();
        }

        if (profile.PhoneNumberVerified == true)
        {
            return UserErrors.PhoneVerificationEvidenceRequired;
        }

        Result validationResult = ValidateMaxLength(profile.GivenName, nameof(User.GivenName), 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.FamilyName, nameof(User.FamilyName), 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.MiddleName, nameof(User.MiddleName), 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.Nickname, nameof(User.Nickname), 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidatePreferredUsername(profile.PreferredUsername);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateAbsoluteUri(profile.Profile, nameof(User.Profile));
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateAbsoluteUri(profile.Picture, nameof(User.Picture));
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateAbsoluteUri(profile.Website, nameof(User.Website));
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.Gender, nameof(User.Gender), 64);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.Birthdate, nameof(User.Birthdate), 32);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.ZoneInfo, nameof(User.ZoneInfo), 128);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(profile.Locale, nameof(User.Locale), 35);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateAddress(profile.Address);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        return ValidateMaxLength(profile.PhoneNumber, nameof(User.PhoneNumber), 64);
    }

    private static Result ValidateAddress(Address? address)
    {
        if (address is null)
        {
            return Result.Success();
        }

        Result validationResult = ValidateMaxLength(address.Formatted, "AddressFormatted", 512);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(address.StreetAddress, "AddressStreetAddress", 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(address.Locality, "AddressLocality", 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(address.Region, "AddressRegion", 256);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        validationResult = ValidateMaxLength(address.PostalCode, "AddressPostalCode", 64);
        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        return ValidateMaxLength(address.Country, "AddressCountry", 256);
    }

    private static Result ValidateMaxLength(string? value, string fieldName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Success();
        }

        return value.Trim().Length <= maxLength
            ? Result.Success()
            : Result.Failure(UserErrors.ProfileFieldTooLong(fieldName, maxLength));
    }

    private static Result ValidatePreferredUsername(string? preferredUsername)
    {
        if (string.IsNullOrWhiteSpace(preferredUsername))
        {
            return Result.Success();
        }

        string trimmed = preferredUsername.Trim();
        if (trimmed.Length > 64)
        {
            return Result.Failure(UserErrors.ProfileFieldTooLong(nameof(User.PreferredUsername), 64));
        }

        foreach (char character in trimmed)
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_' or '.')
            {
                continue;
            }

            return Result.Failure(UserErrors.PreferredUsernameInvalid);
        }

        return Result.Success();
    }

    private static Result ValidateAbsoluteUri(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Result.Success();
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return Result.Failure(UserErrors.ProfileUriInvalid(fieldName));
        }

        // Only allow HTTP and HTTPS schemes to prevent XSS vectors like javascript: or data:
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return Result.Failure(UserErrors.ProfileUriInvalid(fieldName));
        }

        return Result.Success();
    }

    private static string? NormalizeOptionalValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void ApplyProfileData(UserProfileData? profile)
    {
        this.GivenName = NormalizeOptionalValue(profile?.GivenName);
        this.FamilyName = NormalizeOptionalValue(profile?.FamilyName);
        this.MiddleName = NormalizeOptionalValue(profile?.MiddleName);
        this.Nickname = NormalizeOptionalValue(profile?.Nickname);
        this.PreferredUsername = NormalizeOptionalValue(profile?.PreferredUsername);
        this.NormalizedPreferredUsername = this.PreferredUsername?.ToUpperInvariant();
        this.Profile = NormalizeOptionalValue(profile?.Profile);
        this.Picture = NormalizeOptionalValue(profile?.Picture);
        this.Website = NormalizeOptionalValue(profile?.Website);
        this.Gender = NormalizeOptionalValue(profile?.Gender);
        this.Birthdate = NormalizeOptionalValue(profile?.Birthdate);
        this.ZoneInfo = NormalizeOptionalValue(profile?.ZoneInfo);
        this.Locale = NormalizeOptionalValue(profile?.Locale);
        this.Address = NormalizeAddress(profile?.Address);
        this.PhoneNumber = NormalizeOptionalValue(profile?.PhoneNumber);
        this.PhoneNumberVerified = profile?.PhoneNumberVerified ?? false;
    }

    private static Address? NormalizeAddress(Address? address)
    {
        if (address is null)
        {
            return null;
        }

        Address normalized = new(
            NormalizeOptionalValue(address.Formatted),
            NormalizeOptionalValue(address.StreetAddress),
            NormalizeOptionalValue(address.Locality),
            NormalizeOptionalValue(address.Region),
            NormalizeOptionalValue(address.PostalCode),
            NormalizeOptionalValue(address.Country));

        // An address with nothing in it must not surface as an empty `address` claim.
        return normalized.IsEmpty ? null : normalized;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.IgnoreCase)]
    private static partial Regex GenerateEmailRegex();
}

/// <summary>
/// User-related domain errors.
/// </summary>
public static class UserErrors
{
    public static readonly DomainError EmailRequired =
        DomainError.Validation("User.EmailRequired", "Email is required.");

    public static readonly DomainError EmailTooLong =
        DomainError.Validation("User.EmailTooLong", "Email cannot exceed 256 characters.");

    public static readonly DomainError EmailInvalidFormat =
        DomainError.Validation("User.EmailInvalidFormat", "Email format is invalid.");

    public static readonly DomainError DisplayNameRequired =
        DomainError.Validation("User.DisplayNameRequired", "Display name is required.");

    public static readonly DomainError DisplayNameTooLong =
        DomainError.Validation("User.DisplayNameTooLong", "Display name cannot exceed 256 characters.");

    public static readonly DomainError PhoneVerificationEvidenceRequired =
        DomainError.Validation("User.PhoneVerificationEvidenceRequired", "Phone verification requires independently verified evidence.");

    public static DomainError ProfileFieldTooLong(string fieldName, int maxLength) =>
        DomainError.Validation($"User.{fieldName}TooLong", $"{fieldName} cannot exceed {maxLength} characters.");

    public static DomainError ProfileUriInvalid(string fieldName) =>
        DomainError.Validation($"User.{fieldName}Invalid", $"{fieldName} must be an absolute URI.");

    public static readonly DomainError PreferredUsernameInvalid =
        DomainError.Validation(
            "User.PreferredUsernameInvalid",
            "PreferredUsername may only contain letters, digits, hyphens, underscores, and periods.");

    public static readonly DomainError Passwordless =
        DomainError.Forbidden("User.Passwordless", "Password reset is unavailable for passwordless accounts.");

    public static readonly DomainError PasswordRequired =
        DomainError.Validation("User.PasswordRequired", "Password is required for local users.");

    public static readonly DomainError AlreadyDisabled =
        DomainError.Conflict("User.AlreadyDisabled", "User is already disabled.");

    public static readonly DomainError NotDisabled =
        DomainError.Conflict("User.NotDisabled", "User is not disabled.");

    public static readonly DomainError EmailAlreadyExists =
        DomainError.Conflict("User.EmailAlreadyExists", "A user with this email already exists.");

    public static readonly DomainError PreferredUsernameAlreadyExists =
        DomainError.Conflict("User.PreferredUsernameAlreadyExists", "A user with this preferred username already exists.");

    public static readonly DomainError NotFound =
        DomainError.NotFound("User.NotFound", "User not found.");

    public static readonly DomainError InvalidCredentials =
        DomainError.Unauthorized("User.InvalidCredentials", "Invalid email or password.");

    public static readonly DomainError AccountDisabled =
        DomainError.Forbidden("User.AccountDisabled", "This account has been disabled.");

    public static readonly DomainError AccountNotVerified =
        DomainError.Forbidden("User.AccountNotVerified", "This account has not been verified.");

    public static DomainError InvalidStatusTransition(UserStatus from, UserStatus to) =>
        DomainError.Conflict("User.InvalidStatusTransition", $"Cannot transition from {from} to {to}.");
}
