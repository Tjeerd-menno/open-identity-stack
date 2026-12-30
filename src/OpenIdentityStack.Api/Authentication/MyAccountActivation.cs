using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

public sealed partial class MyAccountController
{
    // Only the protected three-minute challenge holds the proposed credentials.
    private sealed record PendingActivation(Guid Revision, string Hash, LocalRequirement Requirement, string Proof);
    private LocalFactors Factors => this.HttpContext.RequestServices.GetRequiredService<LocalFactors>();
    private AdministrativeMfaPolicy Policy => this.HttpContext.RequestServices.GetRequiredService<AdministrativeMfaPolicy>();

    private static bool CanActivate(User user, AdministrativeMfaPolicy policy) =>
        user.Status == UserStatus.PendingVerification && !user.HasPassword() && !user.IsPasswordless &&
        !user.MfaEnabled && user.UpstreamIdentities.Count == 0 && user.Id.Value != policy.EmergencyUserId;

    private async Task<IActionResult> BeginActivationAsync(User user, AccountAction action, string hash, CancellationToken ct)
    {
        LocalRequirement requirement = this.Policy.Local.For(null);
        if (requirement == LocalRequirement.Password) { return await this.ActivateAsync(user, action, hash, null, ct); }
        if (!this.Request.IsHttps) { return await this.DeniedAsync(user, "Account.Activation"); }

        string proof;
        ViewResult prompt;
        if (requirement == LocalRequirement.Passkey)
        {
            if (!AccountPasskeys.Matches(this.Request)) { return await this.DeniedAsync(user, "Account.Activation"); }
            PasskeyCreationOptionsResult creation = await this.HttpContext.RequestServices.GetRequiredService<IPasskeyHandler<User>>()
                .MakeCreationOptionsAsync(new PasskeyUserEntity
                {
                    Id = user.Id.Value.ToString(), Name = user.Email, DisplayName = user.DisplayName
                }, this.HttpContext);
            if (string.IsNullOrEmpty(creation.AttestationState)) { return await this.DeniedAsync(user, "Account.Activation"); }
            proof = creation.AttestationState;
            prompt = this.View("ActivatePasskey", creation.CreationOptionsJson);
        }
        else
        {
            string key = this.Factors.GenerateKey();
            proof = this.Factors.ProtectSeed(user.Id, key);
            this.ViewData["Invitation"] = true;
            prompt = this.View("~/Views/Account/VerifyFactor.cshtml", AuthenticatorSetup.Create(user, key));
        }
        long expires = await this.Factors.BeginAsync(this.HttpContext, user.Id, user.SecurityVersion, LocalFactors.Invitation,
            JsonSerializer.Serialize(new PendingActivation(action.Revision, hash, requirement, proof)), ct);
        var deadline = DateTimeOffset.FromUnixTimeSeconds(Math.Min(expires, action.ExpiresAt));
        this.ViewData["SetupExpiresAt"] = deadline;
        this.ViewData["SetupRemainingMs"] = (long)(deadline - this.clock.UtcNow).TotalMilliseconds;
        return prompt;
    }

    [AllowAnonymous, HttpPost("Activate/Verify"), EnableRateLimiting("InteractiveLogin"), RequestSizeLimit(131072)]
    public async Task<IActionResult> VerifyActivation([FromForm] string? code, [FromForm] string? credential,
        [FromForm] string? operation, [FromForm] string? deviceName, CancellationToken ct)
    {
        (User Account, LocalChallenge Pending, string State)? pending = await this.Factors.ConsumeAsync(this.HttpContext, ct, invitation: true);
        if (pending is null) { return await this.DeniedAsync(null, "Account.Activation", invalidLink); }
        if (operation == "cancel") { return this.RedirectToAction("Login", "Account"); }

        User user = pending.Value.Account;
        PendingActivation state = JsonSerializer.Deserialize<PendingActivation>(pending.Value.State)!;
        long now = this.clock.UtcNow.ToUnixTimeSeconds();
        AccountAction? action = await this.db.AccountActions.SingleOrDefaultAsync(a => a.UserId == user.Id &&
            a.Purpose == AccountPurpose.Invitation && a.Revision == state.Revision && a.ExpiresAt > now, ct);
        if (!this.Request.IsHttps || action is null || user.SecurityVersion != action.SecurityVersion ||
            user.Email != action.Destination || !CanActivate(user, this.Policy) || this.Policy.Local.For(null) != state.Requirement)
        {
            return await this.DeniedAsync(user, "Account.Activation", invalidLink);
        }

        if (state.Requirement == LocalRequirement.Mfa &&
            await this.Factors.VerifyAsync(user, state.Proof, code, ct, invitation: true))
        {
            user.ChangeAuthenticator(state.Proof);
            this.audit.Stage(user.Id.Value.ToString(), "Totp.Activated", "User", user.Id.Value.ToString(), null);
            return await this.ActivateAsync(user, action, state.Hash, null, ct);
        }
        if (state.Requirement == LocalRequirement.Passkey && !string.IsNullOrEmpty(credential) && AccountPasskeys.Matches(this.Request))
        {
            PasskeyAttestationResult registration = await this.HttpContext.RequestServices.GetRequiredService<IPasskeyHandler<User>>()
                .PerformAttestationAsync(new PasskeyAttestationContext
                {
                    HttpContext = this.HttpContext, CredentialJson = credential, AttestationState = state.Proof
                });
            if (registration.Succeeded && registration.Passkey.IsUserVerified && registration.UserEntity.Id == user.Id.Value.ToString())
            {
                registration.Passkey.Name = AccountPasskeys.DeviceName(deviceName);
                return await this.ActivateAsync(user, action, state.Hash, registration.Passkey, ct);
            }
        }
        return await this.DeniedAsync(user, "Account.Activation", "Verification failed. Reopen the invitation to try again.");
    }

    private async Task<IActionResult> ActivateAsync(User user, AccountAction action, string hash, UserPasskeyInfo? key, CancellationToken ct)
    {
        if (user.SetOwnPassword(hash, this.clock).IsFailure || user.VerifyEmail(this.clock).IsFailure)
        {
            return await this.DeniedAsync(user, "Account.Activation");
        }
        if (key is not null)
        {
            this.HttpContext.RequestServices.GetRequiredService<PasskeyStore>().StageRegistration(user, key);
            this.audit.Stage(user.Id.Value.ToString(), "Passkey.Registered", "User", user.Id.Value.ToString(), null);
        }
        this.db.AccountActions.Remove(action);
        return await this.FinishChangeAsync(user, "Account.Activated", ct);
    }
}
