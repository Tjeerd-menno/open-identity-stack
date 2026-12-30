using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using OpenIdentityStack.Application.Settings.Queries;
using OpenIdentityStack.Application.Users.Commands;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using AccountUser = OpenIdentityStack.Domain.Users.User;

namespace OpenIdentityStack.Api.Authentication;

internal static class AccountPasskeys
{
    public static string? DeviceName(string? name)
    {
        string? label = name?.Trim();
        return label is { Length: > 0 and <= 64 } && !label.Any(c => char.IsControl(c) ||
            (c is not ('\u200C' or '\u200D') && char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            ? label : null;
    }

    public static Uri? Origin(IConfiguration configuration) =>
        Uri.TryCreate(configuration["Passkeys:Origin"] ?? configuration["OpenIddict:Issuer"], UriKind.Absolute, out Uri? uri)
        && uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0 ? uri : null;

    public static void AddAccountPasskeys(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityCore<AccountUser>();
        services.AddScoped<PasskeyStore>();
        services.AddScoped<LocalFactors>();
        services.AddScoped<IUserStore<AccountUser>>(provider => provider.GetRequiredService<PasskeyStore>());
        services.AddScoped<IPasskeyHandler<AccountUser>, PasskeyHandler<AccountUser>>();
        services.Configure<IdentityPasskeyOptions>(options =>
        {
            options.ServerDomain = Origin(configuration)?.IdnHost;
            options.UserVerificationRequirement = "required";
            options.ResidentKeyRequirement = "required";
        });
    }

    public static bool Matches(HttpRequest request)
    {
        Uri? origin = Origin(request.HttpContext.RequestServices.GetRequiredService<IConfiguration>());
        return origin is not null && request.IsHttps &&
            string.Equals(origin.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase) &&
            (HttpMethods.IsGet(request.Method) || string.Equals(request.Headers.Origin.ToString(),
                origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
    }
}

public partial class AccountController
{
    private const string challengeCookie = "__Host-ois-passkey";
    private const string signInPasskeyProperty = "SignInPasskey";

    [HttpGet("~/Account/Passkeys")]
    [Authorize(AuthenticationSchemes = "Cookies")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Passkeys([FromServices] OpenIdentityStackDbContext db, CancellationToken ct)
    {
        AccountUser? account = await this.CurrentLocalAccountAsync(db, ct);
        if (account is null) { return this.NotFound(); }
        IQueryable<PasskeyRecord> activeKeys = this.Factors.ActiveKeys(account);
        var records = await db.Passkeys.AsNoTracking().Where(key => key.UserId == account.Id)
            .Select(key => new { Key = key, Active = activeKeys.Any(active => active.Id == key.Id) }).ToListAsync(ct);
        this.ViewData["MinimumPasskeys"] = this.Factors.MinimumPasskeys(account);
        this.ViewData["Email"] = account.Email;
        this.ViewData["ZoneInfo"] = account.ZoneInfo;
        this.ViewData["Passwordless"] = account.IsPasswordless;
        this.ViewData["Confirmed"] = this.FreshProof(passkeyOnly: true);
        this.ViewData[signInPasskeyProperty] = (await this.HttpContext.AuthenticateAsync("Cookies")).Properties?.GetString(signInPasskeyProperty);
        return this.View(records.Select(record =>
        {
            UserPasskeyInfo info = PasskeyStore.Decode(record.Key);
            return new PasskeySummary(record.Key.Id, info.CreatedAt, record.Active, info.Name, info.Transports?.Contains("usb") == true);
        }).OrderByDescending(key => key.CreatedAt).ToArray());
    }

    [HttpPost("~/Account/Passkeys/Options")]
    [ValidateAntiForgeryToken, EnableRateLimiting("PasskeyOptions")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PasskeyOptions([FromServices] IPasskeyHandler<AccountUser> handler,
        [FromServices] OpenIdentityStackDbContext db, [FromForm] bool register, [FromForm] string? password, CancellationToken ct)
    {
        if (!await this.LocalPasskeysAllowedAsync(ct)) { return this.NotFound(); }
        AccountUser? account = null;
        string? state;
        string options;
        if (register)
        {
            account = await this.ConfirmLocalAccountAsync(db, password, ct);
            if (account is null) { return await this.PasskeyDeniedAsync(); }
            PasskeyCreationOptionsResult creation = await handler.MakeCreationOptionsAsync(new PasskeyUserEntity
            {
                Id = account.Id.Value.ToString(), Name = account.Email, DisplayName = account.DisplayName
            }, this.HttpContext);
            state = creation.AttestationState;
            options = creation.CreationOptionsJson;
        }
        else
        {
            PasskeyRequestOptionsResult request = await handler.MakeRequestOptionsAsync(null, this.HttpContext);
            state = request.AssertionState;
            options = request.RequestOptionsJson;
        }

        if (string.IsNullOrEmpty(state)) { return await this.PasskeyDeniedAsync(); }
        string handle = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        DateTimeOffset now = this.administrativeMfa.Now;
        long timestamp = now.ToUnixTimeSeconds();
        await db.PasskeyChallenges.Where(item => item.ExpiresAt <= timestamp).ExecuteDeleteAsync(ct);
        db.PasskeyChallenges.Add(new PasskeyChallenge
        {
            Id = ChallengeId(handle), State = state, UserId = account?.Id, SecurityVersion = account?.SecurityVersion,
            ExpiresAt = now.AddMinutes(3).ToUnixTimeSeconds()
        });
        await db.SaveChangesAsync(ct);
        this.Response.Cookies.Append(challengeCookie, handle, new CookieOptions
        {
            Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, MaxAge = TimeSpan.FromMinutes(3)
        });
        return this.Content(options, "application/json");
    }

    [HttpPost("~/Account/Passkeys/Cancel")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelPasskey([FromServices] OpenIdentityStackDbContext db, CancellationToken ct)
    {
        if (!await this.LocalPasskeysAllowedAsync(ct)) { return this.NotFound(); }
        if (this.Request.Cookies[challengeCookie] is { Length: 64 } handle)
        {
            string id = ChallengeId(handle);
            await db.PasskeyChallenges.Where(item => item.Id == id).ExecuteDeleteAsync(ct);
            this.Response.Cookies.Delete(challengeCookie, new CookieOptions { Path = "/", Secure = true });
        }
        return this.NoContent();
    }

    [HttpPost("~/Account/Passkeys/Finish")]
    [ValidateAntiForgeryToken, EnableRateLimiting("PasskeyFinish"), RequestSizeLimit(131072)]
    public async Task<IActionResult> FinishPasskey([FromServices] IPasskeyHandler<AccountUser> handler,
        [FromServices] OpenIdentityStackDbContext db, [FromServices] IUserStore<AccountUser> store,
        [FromForm] string? credential, [FromForm] string? returnUrl, [FromForm] string? deviceName, CancellationToken ct)
    {
        if (!await this.LocalPasskeysAllowedAsync(ct)) { return this.NotFound(); }
        string? handle = this.Request.Cookies[challengeCookie];
        if (handle is not { Length: 64 } || string.IsNullOrEmpty(credential)) { return await this.PasskeyDeniedAsync(); }
        this.Response.Cookies.Delete(challengeCookie, new CookieOptions { Path = "/", Secure = true });
        string id = ChallengeId(handle);
        PasskeyChallenge? challenge = await db.PasskeyChallenges.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
        if (challenge is null || challenge.ExpiresAt <= this.administrativeMfa.Now.ToUnixTimeSeconds() ||
            await db.PasskeyChallenges.Where(item => item.Id == id).ExecuteDeleteAsync(ct) != 1)
        {
            return await this.PasskeyDeniedAsync();
        }

        var keys = (IUserPasskeyStore<AccountUser>)store;
        if (challenge.UserId is { } owner)
        {
            AccountUser? account = await this.CurrentLocalAccountAsync(db, ct);
            if (account is null || account.Id != owner || account.SecurityVersion != challenge.SecurityVersion ||
                (account.IsPasswordless && !this.FreshProof(passkeyOnly: true)))
            {
                return await this.PasskeyDeniedAsync();
            }

            PasskeyAttestationResult registration = await handler.PerformAttestationAsync(new PasskeyAttestationContext
            {
                HttpContext = this.HttpContext, CredentialJson = credential, AttestationState = challenge.State
            });
            if (!registration.Succeeded || !registration.Passkey.IsUserVerified || registration.UserEntity.Id != owner.Value.ToString())
            {
                return await this.PasskeyDeniedAsync();
            }

            registration.Passkey.Name = AccountPasskeys.DeviceName(deviceName);
            try { await keys.AddOrUpdatePasskeyAsync(account, registration.Passkey, ct); }
            catch (DbUpdateException exception)
            {
                foreach (EntityEntry entry in exception.Entries) { entry.State = EntityState.Detached; }
                return await this.PasskeyDeniedAsync();
            }
            await this.audit.LogAsync(owner.Value.ToString(), "Passkey.Registered", "User", owner.Value.ToString(), cancellationToken: ct);
            return this.RedirectToAction(nameof(Passkeys));
        }

        PasskeyAssertionResult<AccountUser> assertion = await handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = this.HttpContext, CredentialJson = credential, AssertionState = challenge.State
        });
        if (!assertion.Succeeded || !assertion.Passkey.IsUserVerified || !this.Eligible(assertion.User))
        {
            return await this.PasskeyDeniedAsync();
        }

        AccountUser user = assertion.User;
        try { await keys.AddOrUpdatePasskeyAsync(user, assertion.Passkey, ct); }
        catch (DbUpdateConcurrencyException exception)
        {
            foreach (EntityEntry entry in exception.Entries) { entry.State = EntityState.Detached; }
            return await this.PasskeyDeniedAsync();
        }
        await this.audit.LogAsync(user.Id.Value.ToString(), "Passkey.Verified", "User", user.Id.Value.ToString(), cancellationToken: ct);
        return await this.CompleteLocalLoginAsync(new(user.Id, user.Email, user.DisplayName, user.SecurityVersion), null, returnUrl,
            method: Authorization.LocalAuthenticationPolicy.Passkey, signInPasskey: PasskeyStore.Key(assertion.Passkey.CredentialId));
    }

    [HttpPost("~/Account/Passkeys/Rename")]
    [Authorize(AuthenticationSchemes = "Cookies"), ValidateAntiForgeryToken, EnableRateLimiting("ManageFactor")]
    public async Task<IActionResult> RenamePasskey([FromServices] OpenIdentityStackDbContext db,
        [FromForm] string id, [FromForm] string? deviceName, [FromForm] string? password, CancellationToken ct)
    {
        string? name = AccountPasskeys.DeviceName(deviceName);
        AccountUser? account = await this.ConfirmLocalAccountAsync(db, password, ct);
        if (name is null || account is null || !await this.Factors.RenameKeyAsync(account, id, name, ct))
        {
            return await this.PasskeyDeniedAsync();
        }

        return this.RedirectToAction(nameof(Passkeys));
    }

    [HttpPost("~/Account/Passkeys/Remove")]
    [Authorize(AuthenticationSchemes = "Cookies"), ValidateAntiForgeryToken, EnableRateLimiting("ManageFactor")]
    public async Task<IActionResult> RemovePasskey([FromServices] OpenIdentityStackDbContext db,
        [FromForm] string id, [FromForm] string? password, [FromForm] bool removalConfirmed, CancellationToken ct)
    {
        AccountUser? account = await this.ConfirmLocalAccountAsync(db, password, ct);
        if (!removalConfirmed || account is null || !await this.Factors.RemoveKeyAsync(account, id, ct))
        {
            return await this.PasskeyDeniedAsync();
        }

        return this.RedirectToAction(nameof(Passkeys));
    }

    [HttpPost("~/Account/Passkeys/RemovePassword")]
    [Authorize(AuthenticationSchemes = "Cookies"), ValidateAntiForgeryToken, EnableRateLimiting("ManageFactor")]
    public async Task<IActionResult> RemovePassword([FromServices] OpenIdentityStackDbContext db,
        [FromForm] bool backupConfirmed, CancellationToken ct)
    {
        AccountUser? account = await this.CurrentLocalAccountAsync(db, ct);
        if (!backupConfirmed || account is null || !account.HasPassword() || !this.FreshProof(passkeyOnly: true) ||
            !await this.Factors.RotateAsync(account, null, true, ct))
        {
            return await this.PasskeyDeniedAsync();
        }
        await this.HttpContext.SignOutAsync("Cookies");
        return this.RedirectToAction(nameof(Login), new { fresh = true });
    }

    private static string ChallengeId(string handle) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(handle)));

    private async Task<bool> LocalPasskeysAllowedAsync(CancellationToken ct)
    {
        if (!AccountPasskeys.Matches(this.Request)) { return false; }
        Result<AuthenticationSettingsDto> settings = await this.authenticationSettings.HandleAsync(new GetAuthenticationSettingsQuery(), ct);
        return settings.IsSuccess && settings.Value.IsLocalDefault;
    }

    private bool Eligible(AccountUser user) => user.CanAuthenticate() && (user.HasPassword() || user.IsPasswordless) &&
        user.Id.Value != this.administrativeMfa.EmergencyUserId;

    private async Task<AccountUser?> CurrentLocalAccountAsync(OpenIdentityStackDbContext db, CancellationToken ct, bool passkey = true)
    {
        Result<AuthenticationSettingsDto> settings = await this.authenticationSettings.HandleAsync(new GetAuthenticationSettingsQuery(), ct);
        if (!this.Request.IsHttps || (passkey && !AccountPasskeys.Matches(this.Request)) ||
            settings.IsFailure || !settings.Value.IsLocalDefault || this.User.Identity?.IsAuthenticated != true ||
            this.User.FindFirstValue(Authorization.LocalAuthenticationPolicy.Evidence) is not ("password" or Authorization.LocalAuthenticationPolicy.Totp or Authorization.LocalAuthenticationPolicy.Passkey) ||
            !Guid.TryParse(this.User.FindFirstValue(ClaimTypes.NameIdentifier), out Guid subject)) { return null; }
        AccountUser? account = await db.Users.SingleOrDefaultAsync(item => item.Id == new UserId(subject), ct);
        return account is not null && this.Eligible(account) ? account : null;
    }

    private async Task<AccountUser?> ConfirmLocalAccountAsync(OpenIdentityStackDbContext db, string? password, CancellationToken ct, bool passkey = true)
    {
        AccountUser? account = await this.CurrentLocalAccountAsync(db, ct, passkey);
        if (account is null) { return null; }
        if (this.FreshProof(passkeyOnly: true)) { return account; }
        if (account.IsPasswordless || (account.MfaEnabled && !this.FreshProof()) || string.IsNullOrEmpty(password)) { return null; }
        Result<ValidateUserCredentialsResult> verified = await this.validateCredentialsUseCase.ExecuteAsync(new(account.Email, password), ct);
        return verified.IsSuccess && verified.Value.UserId == account.Id && verified.Value.SecurityVersion == account.SecurityVersion ? account : null;
    }

    private async Task<IActionResult> PasskeyDeniedAsync()
    {
        string actor = this.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        await this.HttpContext.RequestServices.GetRequiredService<Application.Abstractions.IAdministrativeApprovalAudit>()
            .LogAsync(actor, "Passkey.Denied", "User", actor);
        return this.BadRequest("Could not verify the passkey request. Go back and try again.");
    }
}

public sealed record PasskeySummary(string Id, DateTimeOffset CreatedAt, bool Active, string? Name = null, bool IsUsb = false);
