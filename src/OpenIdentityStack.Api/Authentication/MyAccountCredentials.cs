using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

public sealed partial class MyAccountController
{
    private const string recoveryNotice = "If this address is eligible, a password reset email will arrive shortly.";
    private const string invalidLink = "This link is invalid, expired or has already been used. Request a new link.";

    [HttpGet("Email")]
    public async Task<IActionResult> Email([FromServices] IAccessMailSettings settings, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null || !user.OwnsProfile()) { return this.Forbid("Cookies"); }
        this.ViewData["Enabled"] = (await settings.ReadAsync(ct)).Enabled;
        this.ViewData["Fresh"] = this.Fresh(user);
        this.ViewData["ZoneInfo"] = user.ZoneInfo;
        return this.View(await this.db.AccountActions.AsNoTracking().SingleOrDefaultAsync(
            a => a.UserId == user.Id && a.Purpose == AccountPurpose.Email && a.SecurityVersion == user.SecurityVersion, ct));
    }

    [HttpPost("Email"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> RequestEmail([FromForm] string? address, [FromServices] AccountMail mail,
        [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null || !user.OwnsProfile() || !this.Fresh(user) || policy.EmergencyUserId == user.Id.Value ||
            address is not { Length: > 0 and <= 256 } || !MailAddress.TryCreate(address, out MailAddress? parsed) ||
            parsed.Address != address || !parsed.Host.Contains('.', StringComparison.Ordinal) ||
            !await mail.IssueAsync(user, AccountPurpose.Email, address, ct))
        {
            return await this.DeniedAsync(user, "Account.EmailRequest", "Check the address, sign in again and wait one minute between requests.");
        }
        try { await this.RecordAsync(user, "Account.EmailRequested", ct); }
        catch (DbUpdateException) { return await this.DeniedAsync(user, "Account.EmailRequest"); }
        return this.RedirectToAction(nameof(Email));
    }

    [HttpGet("ConfirmEmail")]
    public async Task<IActionResult> ConfirmEmail(CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null) { return this.Challenge("Cookies"); }
        this.ViewData["Destination"] = await this.db.AccountActions.AsNoTracking().Where(a => a.UserId == user.Id &&
            a.Purpose == AccountPurpose.Email && a.SecurityVersion == user.SecurityVersion)
            .Select(a => a.Destination).SingleOrDefaultAsync(ct);
        return this.View("Credentials", "ConfirmEmail");
    }

    [HttpPost("ConfirmEmail"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> VerifyEmail([FromForm] string? code, [FromServices] AccountMail mail,
        [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        AccountAction? action = await mail.FindAsync(AccountPurpose.Email, code, ct);
        string? normalized = action?.Destination.ToUpperInvariant();
        if (user is null || action is null || action.UserId != user.Id || action.SecurityVersion != user.SecurityVersion ||
            policy.EmergencyUserId == user.Id.Value || !user.OwnsProfile() ||
            await this.db.Users.AnyAsync(u => u.Id != user.Id && u.NormalizedEmail == normalized, ct))
        {
            return await this.DeniedAsync(user, "Account.EmailChange", invalidLink);
        }
        if (user.EmailVerified) { mail.Notify(user.Email, "Your verified email address changed."); }
        if (user.ConfirmMailbox(action.Destination, this.clock).IsFailure)
        {
            return await this.DeniedAsync(user, "Account.EmailChange", invalidLink);
        }
        this.db.AccountActions.Remove(action);
        return await this.FinishChangeAsync(user, "Account.EmailChanged", ct);
    }

    [AllowAnonymous, HttpGet("Recover")]
    public IActionResult Recover() => this.View("Credentials", "Recover");

    [AllowAnonymous, HttpPost("Recover"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> RequestReset([FromForm] string? address, [FromServices] AccountMail mail,
        [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        string normalized = address?.Trim().ToUpperInvariant() ?? "";
        User? user = await this.db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        bool eligible = user is not null && CanRecover(user, policy) &&
            await mail.IssueAsync(user, AccountPurpose.Recovery, user.Email, ct);
        try
        {
            await this.audit.LogAsync("anonymous", eligible ? "Account.RecoveryRequested" : "Account.RecoveryDenied",
                "User", eligible ? user!.Id.Value.ToString() : "anonymous", null, CancellationToken.None);
        }
        catch (DbUpdateException)
        {
            this.db.ChangeTracker.Clear();
            await this.audit.LogAsync("anonymous", "Account.RecoveryDenied", "User", "anonymous", null, CancellationToken.None);
        }
        return this.View("Notice", recoveryNotice);
    }

    private static bool CanRecover(User user, AdministrativeMfaPolicy policy) =>
        user.Status == UserStatus.Active && user.HasPassword() && user.OwnsProfile() && user.EmailVerified &&
        user.Id.Value != policy.EmergencyUserId;

    [HttpGet("Password")]
    public IActionResult Password() => this.View("Credentials", "Password");

    [AllowAnonymous, HttpGet("Reset")]
    public IActionResult Reset() => this.View("Credentials", "Reset");

    [AllowAnonymous, HttpGet("Activate")]
    public IActionResult Activate() => this.View("Credentials", "Activate");

    [AllowAnonymous, HttpGet("FirstSignIn")]
    public IActionResult FirstSignIn() => this.View("Credentials", "FirstSignIn");

    [HttpPost("Password"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> ChangePassword([FromForm] string? current, [FromForm] string? password,
        [FromServices] IPasswordHasher hasher, [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        return await this.ChangeKnownAsync(user, current, password, hasher, policy, ct);
    }

    [AllowAnonymous, HttpPost("FirstSignIn"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> CompleteFirstSignIn([FromForm] string? address, [FromForm] string? current,
        [FromForm] string? password, [FromServices] IPasswordHasher hasher,
        [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        string normalized = address?.Trim().ToUpperInvariant() ?? "";
        User? user = await this.db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized && u.RequiresPasswordChange, ct);
        return await this.ChangeKnownAsync(user, current, password, hasher, policy, ct);
    }

    private async Task<IActionResult> ChangeKnownAsync(User? user, string? current, string? password, IPasswordHasher hasher,
        AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        if (!hasher.VerifyPassword(user?.PasswordHash ?? "", current ?? "") || user is null ||
            !user.HasPassword() || !user.OwnsProfile() || user.Status != UserStatus.Active || user.Id.Value == policy.EmergencyUserId)
        {
            return await this.DeniedAsync(user, "Account.PasswordChange", "Unable to verify your current credentials.");
        }
        return await this.ReplaceAsync(user, password, hasher, null, ct);
    }

    [AllowAnonymous, HttpPost("Reset"), EnableRateLimiting("InteractiveLogin")]
    public Task<IActionResult> CompleteReset([FromForm] string? code, [FromForm] string? password,
        [FromServices] AccountMail mail, CancellationToken ct) =>
        this.RedeemAsync(AccountPurpose.Recovery, code, password, mail, ct);

    [AllowAnonymous, HttpPost("Activate"), EnableRateLimiting("InteractiveLogin")]
    public Task<IActionResult> CompleteActivation([FromForm] string? code, [FromForm] string? password,
        [FromServices] AccountMail mail, CancellationToken ct) =>
        this.RedeemAsync(AccountPurpose.Invitation, code, password, mail, ct);

    private async Task<IActionResult> RedeemAsync(AccountPurpose purpose, string? code, string? password,
        AccountMail mail, CancellationToken ct)
    {
        AccountAction? action = await mail.FindAsync(purpose, code, ct);
        User? user = action is null ? null : await this.db.Users.SingleOrDefaultAsync(u => u.Id == action.UserId, ct);
        AdministrativeMfaPolicy policy = this.HttpContext.RequestServices.GetRequiredService<AdministrativeMfaPolicy>();
        if (user is null || action is null || user.SecurityVersion != action.SecurityVersion || user.Email != action.Destination ||
            (purpose == AccountPurpose.Recovery ? !CanRecover(user, policy) :
                !CanActivate(user, policy)))
        {
            return await this.DeniedAsync(user, "Account.Redemption", invalidLink);
        }
        return await this.ReplaceAsync(user, password, this.HttpContext.RequestServices.GetRequiredService<IPasswordHasher>(), action, ct);
    }

    private async Task<IActionResult> ReplaceAsync(User user, string? password, IPasswordHasher hasher, AccountAction? action, CancellationToken ct)
    {
        IPasswordPolicyValidator policy = this.HttpContext.RequestServices.GetRequiredService<IPasswordPolicyValidator>();
        if (password is null || password.Length > 512 || policy.ValidatePassword(password).IsFailure ||
            (user.PasswordHash is not null && hasher.VerifyPassword(user.PasswordHash, password)))
        {
            return await this.DeniedAsync(user, "Account.PasswordChange",
                "Choose a different password with at least 12 characters, upper and lower case, a number and a symbol. Go back to retry.");
        }
        string hash = hasher.HashPassword(password);
        if (action?.Purpose == AccountPurpose.Invitation)
        {
            return await this.BeginActivationAsync(user, action, hash, ct);
        }
        if (user.SetOwnPassword(hash, this.clock).IsFailure)
        {
            return await this.DeniedAsync(user, "Account.PasswordChange");
        }
        if (action is not null) { this.db.AccountActions.Remove(action); }
        return await this.FinishChangeAsync(user, "Account.PasswordChanged", ct);
    }

    private async Task<IActionResult> FinishChangeAsync(User user, string action, CancellationToken ct)
    {
        try
        {
            await AccountCredentialChanges.TerminateAsync(this.db, user, this.clock, ct);
            await this.RecordAsync(user, action, ct);
        }
        catch (DbUpdateException) { return await this.DeniedAsync(user, action, "No changes saved. Reload or request a new link."); }
        if (this.User.FindFirstValue(ClaimTypes.NameIdentifier) == user.Id.Value.ToString())
        {
            await this.HttpContext.SignOutAsync("Cookies");
        }
        return this.View("Notice", "Change saved. Sign in again with your updated credentials.");
    }

    private Task RecordAsync(User user, string action, CancellationToken ct) =>
        this.audit.LogAsync(user.Id.Value.ToString(), action, "User", user.Id.Value.ToString(), null, ct);
}
