using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;

namespace OpenIdentityStack.Domain.Users;

public sealed partial class User
{
    public static Result<User> Invite(string email, string displayName, IDateTimeProvider clock)
    {
        Result valid = ValidateUserInput(email, displayName, null);
        if (valid.IsFailure) { return valid.Error; }
        return new User(UserId.Create(), email.Trim(), displayName.Trim(), null, null, clock.UtcNow)
        {
            Status = UserStatus.PendingVerification
        };
    }

    public Result SetOwnPassword(string passwordHash, IDateTimeProvider clock)
    {
        Result result = this.SetPassword(passwordHash, clock);
        if (result.IsSuccess) { this.RequiresPasswordChange = false; }
        return result;
    }

    public Result RequirePasswordChange(IDateTimeProvider clock)
    {
        if (!this.HasPassword() || !this.OwnsProfile() || !this.CanAuthenticate()) { return UserErrors.InvalidCredentials; }
        this.RequiresPasswordChange = true;
        this.CredentialRevision = Guid.NewGuid();
        this.AdvanceSecurityVersion(clock);
        return Result.Success();
    }

    public Result ConfirmIdentity(UpstreamProvider provider, string subject, string issuer)
    {
        if (!this.CanAuthenticate() || this.GetUpstreamIdentity(provider.Id) is not null)
        {
            return UpstreamIdentityErrors.AlreadyLinked;
        }
        Result<UpstreamIdentity> identity = UpstreamIdentity.Confirm(provider, subject, issuer);
        if (identity.IsFailure) { return identity.Error; }
        this.upstreamIdentities.Add(identity.Value);
        this.ProfileRevision = Guid.NewGuid();
        return Result.Success();
    }

    public Result DisconnectIdentity(UpstreamProviderId providerId, IDateTimeProvider clock)
    {
        if (!this.CanAuthenticate() ||
            this.GetUpstreamIdentity(providerId)?.AssociationEvidence != IdentityAssociationEvidence.UserConfirmed ||
            (!this.HasPassword() && !this.IsPasswordless && !this.upstreamIdentities.Any(i => i.ProviderId != providerId && !i.IsQuarantined)))
        {
            return UserErrors.InvalidCredentials;
        }
        Result removed = this.UnlinkUpstreamIdentity(providerId);
        if (removed.IsFailure) { return removed.Error; }
        this.WithdrawProviderEmailVerification(providerId.Value, clock.UtcNow);
        this.CredentialRevision = Guid.NewGuid();
        this.AdvanceSecurityVersion(clock);
        return Result.Success();
    }

    public Result ConfirmMailbox(string email, IDateTimeProvider clock)
    {
        if (!this.OwnsProfile() || !this.CanAuthenticate()) { return UserErrors.InvalidCredentials; }
        Result valid = ValidateUserInput(email, this.DisplayName, null);
        if (valid.IsFailure) { return valid.Error; }
        foreach (EmailVerificationEvidence evidence in this.emailVerificationEvidence)
        {
            evidence.Withdraw(clock.UtcNow);
        }
        this.Email = email.Trim();
        this.NormalizedEmail = this.Email.ToUpperInvariant();
        this.emailVerificationEvidence.Add(new EmailVerificationEvidence(this.Email, null, null, clock.UtcNow));
        this.EmailEvidenceRevision = Guid.NewGuid();
        this.CredentialRevision = Guid.NewGuid();
        this.AdvanceSecurityVersion(clock);
        this.RaiseDomainEvent(new UserDomainEvents.UserEmailVerified(this.Id, clock.UtcNow));
        return Result.Success();
    }
}
