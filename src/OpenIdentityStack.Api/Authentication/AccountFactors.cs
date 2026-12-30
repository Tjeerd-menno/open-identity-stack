using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Users.Commands;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using QRCoder;
using AccountUser = OpenIdentityStack.Domain.Users.User;

namespace OpenIdentityStack.Api.Authentication;

public partial class AccountController
{
    private sealed record PendingLogin(string? ReturnUrl, bool RememberMe);
    private LocalFactors Factors => this.HttpContext.RequestServices.GetRequiredService<LocalFactors>();

    private bool FreshProof(bool passkeyOnly = false)
    {
        string? method = this.User.FindFirstValue(LocalAuthenticationPolicy.Evidence);
        return (method == LocalAuthenticationPolicy.Passkey || (!passkeyOnly && method == LocalAuthenticationPolicy.Totp)) &&
            long.TryParse(this.User.FindFirstValue(AdministrativeActorContext.HumanAuthenticationClaim),
                CultureInfo.InvariantCulture, out long time) &&
            this.administrativeMfa.Now.ToUnixTimeSeconds() - time is >= 0 and <= 300;
    }

    private async Task<IActionResult> FactorDeniedAsync(UserId? owner = null, string? message = null)
    {
        string actor = owner?.Value.ToString() ?? this.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        await this.HttpContext.RequestServices.GetRequiredService<IAdministrativeApprovalAudit>()
            .LogAsync(actor, "Authentication.FactorDenied", "User", actor);
        ViewResult failure = this.View("FactorDenied", model: message ?? "Verification failed or expired. Sign in again to retry.");
        failure.StatusCode = StatusCodes.Status400BadRequest;
        this.Response.Headers.CacheControl = "no-store";
        return failure;
    }

    private async Task<IActionResult> BeginFactorLoginAsync(ValidateUserCredentialsResult account, string? returnUrl, bool rememberMe)
    {
        if (!this.Request.IsHttps) { return await this.FactorDeniedAsync(account.UserId); }
        if (this.User.Identity?.IsAuthenticated == true)
        {
            await this.HttpContext.SignOutAsync("Cookies");
            this.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        }
        await this.Factors.BeginAsync(this.HttpContext, account.UserId, account.SecurityVersion, "login",
            JsonSerializer.Serialize(new PendingLogin(returnUrl, rememberMe)), this.HttpContext.RequestAborted);
        this.Response.Headers.CacheControl = "no-store";
        return this.View("VerifyFactor");
    }

    [HttpGet("~/Account/Authenticator")]
    [Authorize(AuthenticationSchemes = "Cookies"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Authenticator([FromServices] OpenIdentityStackDbContext db, CancellationToken ct)
    {
        AccountUser? account = await this.CurrentLocalAccountAsync(db, ct, passkey: false);
        if (account is null || !account.HasPassword()) { return this.NotFound(); }
        int remaining = await db.FactorRecoveryCodes.CountAsync(row => row.UserId == account.Id &&
            row.SecurityVersion == account.SecurityVersion, ct);
        return this.View(new AuthenticatorSummary(account.MfaEnabled, remaining, this.FreshProof(),
            PasswordRequired: !this.FreshProof(passkeyOnly: true)));
    }

    [HttpPost("~/Account/Authenticator")]
    [Authorize(AuthenticationSchemes = "Cookies"), ValidateAntiForgeryToken, EnableRateLimiting("ManageFactor")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> ManageAuthenticator([FromServices] OpenIdentityStackDbContext db,
        [FromForm] string operation, [FromForm] string? password, CancellationToken ct)
    {
        AccountUser? account = await this.ConfirmLocalAccountAsync(db, password, ct, passkey: false);
        if (account is null || !account.HasPassword()) { return await this.FactorDeniedAsync(); }
        switch (operation)
        {
            case "codes" when account.MfaEnabled:
                string[]? codes = await this.Factors.IssueCodesAsync(account, account.Id.Value.ToString(), null, ct);
                return codes is null ? await this.FactorDeniedAsync() : this.View("RecoveryCodes", codes);
            case "remove" when account.MfaEnabled:
                if (!await this.Factors.RotateAsync(account, null, false, ct))
                {
                    return await this.FactorDeniedAsync(account.Id, "A required sign-in method cannot be removed.");
                }
                await this.HttpContext.SignOutAsync("Cookies");
                return this.RedirectToAction(nameof(Login));
            case "enroll":
                string key = this.Factors.GenerateKey();
                await this.Factors.BeginAsync(this.HttpContext, account.Id, account.SecurityVersion, "enroll", key, ct);
                return this.ShowSeed(account, key);
            default:
                return await this.FactorDeniedAsync();
        }
    }

    private ViewResult ShowSeed(AccountUser account, string key) =>
        this.View("VerifyFactor", AuthenticatorSetup.Create(account, key));

    [HttpPost("~/Account/Authenticator/Verify")]
    [ValidateAntiForgeryToken, EnableRateLimiting("VerifyFactor"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> VerifyFactor([FromForm] string? code, [FromForm] string? operation, CancellationToken ct)
    {
        (AccountUser, LocalChallenge, string)? pending = await this.Factors.ConsumeAsync(this.HttpContext, ct);
        if (pending is null) { return await this.FactorDeniedAsync(); }
        (AccountUser account, LocalChallenge challenge, string state) = pending.Value;
        if (operation == "cancel") { return this.RedirectToAction(nameof(Login)); }
        if (challenge.Purpose == "login")
        {
            if (operation == "recover")
            {
                string key = this.Factors.GenerateKey();
                if (!await this.Factors.RedeemAsync(this.HttpContext, account, code, key, ct))
                {
                    return await this.FactorDeniedAsync(account.Id);
                }
                return this.ShowSeed(account, key);
            }

            PendingLogin login = JsonSerializer.Deserialize<PendingLogin>(state)!;
            if (account.MfaSecret is null || this.administrativeMfa.Local.ForReturnUrl(login.ReturnUrl) == LocalRequirement.Passkey ||
                !await this.Factors.VerifyAsync(account, account.MfaSecret, code, ct))
            {
                return await this.FactorDeniedAsync(account.Id);
            }
            await this.audit.LogAsync(account.Id.Value.ToString(), "Totp.Verified", "User", account.Id.Value.ToString(), cancellationToken: ct);
            return await this.CompleteLocalLoginAsync(new(account.Id, account.Email, account.DisplayName, account.SecurityVersion),
                new LoginViewModel { RememberMe = login.RememberMe }, login.ReturnUrl, method: LocalAuthenticationPolicy.Totp,
                primaryTime: DateTimeOffset.FromUnixTimeSeconds(challenge.Created));
        }

        if (challenge.Purpose == "enroll" && this.User.FindFirstValue(ClaimTypes.NameIdentifier) != account.Id.Value.ToString())
        {
            return await this.FactorDeniedAsync(account.Id);
        }
        string protectedSeed = this.Factors.ProtectSeed(account.Id, state);
        if (challenge.Purpose is not ("enroll" or "replace") ||
            !await this.Factors.VerifyAsync(account, protectedSeed, code, ct) ||
            !await this.Factors.RotateAsync(account, protectedSeed, false, ct))
        {
            return await this.FactorDeniedAsync(account.Id);
        }
        await this.HttpContext.SignOutAsync("Cookies");
        return this.RedirectToAction(nameof(Login), new { fresh = true });
    }
}

public sealed record AuthenticatorSummary(bool Enabled, int Remaining, bool Fresh, bool PasswordRequired = true);
public sealed record AuthenticatorSetup(string Key, string Qr)
{
    internal static AuthenticatorSetup Create(AccountUser account, string key)
    {
        string uri = $"otpauth://totp/OpenIdentityStack:{Uri.EscapeDataString(account.Email)}?secret={key}&issuer=OpenIdentityStack&digits=6&period=30";
        byte[] qr = PngByteQRCodeHelper.GetQRCode(uri, QRCodeGenerator.ECCLevel.M, 6);
        return new AuthenticatorSetup(key, Convert.ToBase64String(qr));
    }
}
