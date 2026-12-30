using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Federation.Commands;
using OpenIdentityStack.Application.Federation.Queries;
using OpenIdentityStack.Application.Sessions.Commands;
using OpenIdentityStack.Application.Settings.Queries;
using OpenIdentityStack.Application.Users.Commands;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Users;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Api.Authorization;

namespace OpenIdentityStack.Api.Authentication;

/// <summary>
/// Controller for user account operations (login, logout).
/// </summary>
public partial class AccountController : Controller
{
    private readonly IValidateUserCredentialsUseCase validateCredentialsUseCase;
    private readonly ICreateSessionUseCase createSessionUseCase;
    private readonly IGetAuthenticationSettingsQueryHandler authenticationSettings;
    private readonly IListProvidersQueryHandler providers;
    private readonly IGetUserQueryHandler users;
    private readonly IDynamicAuthenticationSchemeService schemeService;
    private readonly IJitProvisionUserUseCase jitProvisionUseCase;
    private readonly IAuditLog audit;
    private readonly ISessionMonitoringCookieService sessionMonitoringCookies;
    private readonly ICredentialTerminationService credentialTerminationService;
    private readonly AdministrativeMfaPolicy administrativeMfa;

    public AccountController(
        IValidateUserCredentialsUseCase validateCredentialsUseCase,
        ICreateSessionUseCase createSessionUseCase,
        IGetAuthenticationSettingsQueryHandler authenticationSettings,
        IListProvidersQueryHandler providers,
        IGetUserQueryHandler users,
        IDynamicAuthenticationSchemeService schemeService,
        IJitProvisionUserUseCase jitProvisionUseCase,
        IAuditLog audit,
        ISessionMonitoringCookieService sessionMonitoringCookies,
        ICredentialTerminationService credentialTerminationService,
        AdministrativeMfaPolicy administrativeMfa)
    {
        this.validateCredentialsUseCase = validateCredentialsUseCase;
        this.createSessionUseCase = createSessionUseCase;
        this.authenticationSettings = authenticationSettings;
        this.providers = providers;
        this.users = users;
        this.schemeService = schemeService;
        this.jitProvisionUseCase = jitProvisionUseCase;
        this.audit = audit;
        this.sessionMonitoringCookies = sessionMonitoringCookies;
        this.credentialTerminationService = credentialTerminationService;
        this.administrativeMfa = administrativeMfa;
    }

    /// <summary>
    /// Displays the login page.
    /// </summary>
    /// <param name="returnUrl">The URL to return to after login.</param>
    /// <param name="fresh">If true, clears any existing session to ensure a fresh login.</param>
    [HttpGet("~/Account/Login")]
    public async Task<IActionResult> Login(string? returnUrl = null, bool fresh = false)
    {
        // If fresh login is requested, sign out any existing session first
        // This ensures switching from local to external provider works correctly
        if (fresh && this.User.Identity?.IsAuthenticated == true)
        {
            await this.HttpContext.SignOutAsync("Cookies");
            await this.HttpContext.SignOutAsync("ExternalCookie");
            // Generate anonymous antiforgery tokens for the next request, after the cookies are gone.
            this.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
            this.HttpContext.Response.Cookies.Delete(
                SessionManagementDefaults.SessionCookieName,
                SessionManagementDefaults.CreateSessionCookieOptions());
        }

        this.ViewData["ReturnUrl"] = returnUrl;
        // Pass fresh parameter to the view so it can forward it to ExternalLogin
        this.ViewData["Fresh"] = fresh;

        AuthenticationSettingsDto settings = await this.GetAuthenticationSettingsAsync();

        this.ViewData["IsLocalDefault"] = settings.IsLocalDefault;
        this.ViewData["LocalFallbackEnabled"] = settings.LocalFallbackEnabled;

        if (!settings.IsLocalDefault)
        {
            if (Guid.TryParse(settings.DefaultProviderId, out Guid providerId))
            {
                UpstreamProvider? provider = await this.providers.GetByIdAsync(
                    UpstreamProviderId.From(providerId));
                
                if (provider is not null && provider.IsActive)
                {
                    this.ViewData["DefaultProviderName"] = provider.Name;
                    this.ViewData["DefaultProviderDisplayName"] = provider.DisplayName;
                }
                else
                {
                    // Provider not found or disabled, fall back to local
                    this.ViewData["IsLocalDefault"] = true;
                }
            }
        }

        return this.View();
    }

    /// <summary>
    /// Initiates external authentication with the specified provider.
    /// </summary>
    [HttpGet("~/Account/ExternalLogin")]
    [EnableRateLimiting("InteractiveLogin")]
    
    public async Task<IActionResult> ExternalLogin(string provider, string? returnUrl = null, bool fresh = false)
    {
        if (string.IsNullOrEmpty(provider))
        {
            return this.BadRequest("Provider is required");
        }

        // Clear any existing session to ensure fresh external authentication
        // This is critical when switching from local to external provider
        if (this.User.Identity?.IsAuthenticated == true)
        {
            await this.HttpContext.SignOutAsync("Cookies");
            this.HttpContext.Response.Cookies.Delete(
                SessionManagementDefaults.SessionCookieName,
                SessionManagementDefaults.CreateSessionCookieOptions());
        }

        // Also clear any stale external cookie from previous attempts
        await this.HttpContext.SignOutAsync("ExternalCookie");

        // Validate the provider exists and is active
        UpstreamProvider? upstreamProvider = await this.providers.GetByNameAsync(provider);
        if (upstreamProvider is null || !upstreamProvider.IsActive)
        {
            // Provider not found or disabled, redirect to login with error
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "invalid_provider" });
        }

        // Ensure the authentication scheme is registered (handles newly added providers)
        await this.schemeService.RegisterSchemeAsync(upstreamProvider);

        // Build the callback URL
        string callbackUrl = this.Url.Action(
            nameof(ExternalLoginCallback), 
            "Account", 
            new { returnUrl, provider },
            this.Request.Scheme) ?? "/";

        // Challenge the external authentication scheme
        OpenIdConnectChallengeProperties properties = new()
        {
            RedirectUri = callbackUrl,
            Items =
            {
                { "returnUrl", returnUrl ?? "/" },
                { "provider", provider },
                { "providerId", upstreamProvider.Id.Value.ToString() }
            }
        };

        // If fresh login is required, pass prompt=login to the upstream IdP
        // This forces the external IdP (like Authentik) to show its login page
        if (fresh)
        {
            properties.Items.Add("prompt", "login");
            properties.MaxAge = TimeSpan.Zero;
        }

        return this.Challenge(properties, provider);
    }

    /// <summary>
    /// Handles the callback from external authentication providers.
    /// </summary>
    [HttpGet("~/Account/ExternalLoginCallback")]
    public async Task<IActionResult> ExternalLoginCallback(string provider, string? returnUrl = null)
    {
        // Authenticate using the external cookie scheme
        AuthenticateResult authenticateResult = await this.HttpContext.AuthenticateAsync("ExternalCookie");

        if (!authenticateResult.Succeeded || authenticateResult.Principal is null)
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        // Consume the authenticated external ticket before any validation or JIT denial can return.
        await this.HttpContext.SignOutAsync("ExternalCookie");
        if (authenticateResult.Properties?.GetString(ExternalIdentityProperties.LinkIntent) is not null)
        {
            await this.audit.LogAsync("federation", "Account.LinkCallbackDenied", "User", "unknown");
            return this.BadRequest();
        }
        ClaimsPrincipal externalUser = authenticateResult.Principal;
        string? verifiedEvidenceEmail = null;
        authenticateResult.Properties?.Items.TryGetValue(ExternalIdentityProperties.VerifiedEmail, out verifiedEvidenceEmail);

        // Extract claims from the external identity
        string? subjectId = externalUser.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? externalUser.FindFirstValue("sub");
        string? email = externalUser.FindFirstValue(ClaimTypes.Email)
            ?? externalUser.FindFirstValue("email");
        string? name = externalUser.FindFirstValue(ClaimTypes.Name)
            ?? externalUser.FindFirstValue("name")
            ?? externalUser.FindFirstValue("preferred_username");

        string? validatedSubject = authenticateResult.Properties?.GetString(ExternalIdentityProperties.ValidatedSubject);
        if (validatedSubject is not null && validatedSubject != subjectId)
        {
            await this.audit.LogAsync("federation", "Federation.SubjectBindingRejected", "UpstreamProvider", "unknown");
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }
        if (string.IsNullOrEmpty(subjectId))
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "no_subject_claim" });
        }

        string? providerIdString = authenticateResult.Properties?.GetString(ExternalIdentityProperties.ProviderId);
        string? authenticatedProvider = authenticateResult.Properties?.GetString(ExternalIdentityProperties.ProviderName);
        string? issuer = authenticateResult.Properties?.GetString(ExternalIdentityProperties.ValidatedIssuer);
        string? authority = authenticateResult.Properties?.GetString(ExternalIdentityProperties.Authority);
        bool providerIdIsValid = Guid.TryParse(providerIdString, out Guid providerGuid);
        if (!providerIdIsValid || string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(authority) || string.IsNullOrWhiteSpace(authenticatedProvider))
        {
            await this.audit.LogAsync(
                "federation",
                "Federation.IssuerBindingRejected",
                "UpstreamProvider",
                providerIdIsValid ? providerGuid.ToString() : "unknown",
                "Protected external identity binding metadata is missing or invalid.",
                this.HttpContext.RequestAborted);
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        // Reject untrusted group snapshots before JIT can create a user or bind a provider.
        Provisioning.ProvisioningApi? directory = this.HttpContext.RequestServices?.GetService<Provisioning.ProvisioningApi>();
        Provisioning.ProvisioningApi.LoginEvidence? snapshot = null;
        if (directory is not null)
        {
            (bool allowed, snapshot) = await directory.ValidateLoginAsync(authenticateResult.Properties, providerGuid, issuer, subjectId);
            if (!allowed) { return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" }); }
        }

        // Existing and new identities pass the same issuer-bound authentication checks.
        var jitCommand = new JitProvisionUserCommand(UpstreamProviderId.From(providerGuid), subjectId, email, name, issuer, authority,
            !string.IsNullOrWhiteSpace(email) && string.Equals(verifiedEvidenceEmail?.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase));
        Result<JitProvisionUserResult> jitResult = await this.jitProvisionUseCase.ExecuteAsync(jitCommand);
        if (jitResult.IsFailure)
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        Result<GetUserResult>? userResult = await this.users.HandleAsync(new GetUserQuery(jitResult.Value.UserId));
        if (userResult is null || userResult.IsFailure)
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        GetUserResult user = userResult.Value;
        if (user.Status != UserStatus.Active)
        {
            await this.audit.LogAsync("federation", "Federation.AccountAssociationDenied", "User", user.Id.Value.ToString(),
                $"Local account is not active. Provider: {providerGuid}.");
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        if (snapshot is not null && !await directory!.SynchronizeLoginAsync(snapshot, user.Id, this.HttpContext.RequestAborted))
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }

        DateTimeOffset authenticationTime = DateTimeOffset.UtcNow;

        // Create claims for the authenticated user
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.Value.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.DisplayName),
            new(Claims.AuthenticationTime, authenticationTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("auth_method", "external"),
            new(LocalAuthenticationPolicy.Evidence, "external"),
            new(OpenIdentityStack.Api.Authorization.AdministrativeActorContext.HumanSubjectClaim, user.Id.Value.ToString()),
            new("provider", authenticatedProvider)
        };

        string? acr = authenticateResult.Properties?.GetString(ExternalIdentityProperties.ValidatedAcr);
        string? assuranceSubject = authenticateResult.Properties?.GetString(ExternalIdentityProperties.AssuranceSubject);
        if (acr is not null && assuranceSubject == subjectId &&
            externalUser.FindAll(c => c.Type is ClaimTypes.NameIdentifier or "sub").All(c => c.Value == assuranceSubject) &&
            this.administrativeMfa.FederatedEvidence(providerGuid, issuer, acr) is { } mfaEvidence)
        {
            claims.Add(new Claim(AdministrativeMfaPolicy.ClaimType, mfaEvidence));
        }

        // Only the upstream's validated authentication event can establish freshness; receiving an SSO callback cannot.
        string? upstreamAuthenticationTime = authenticateResult.Properties?.GetString(ExternalIdentityProperties.AuthenticationTime);
        if (upstreamAuthenticationTime is not null)
        {
            claims.Add(new Claim(OpenIdentityStack.Api.Authorization.AdministrativeActorContext.HumanAuthenticationClaim, upstreamAuthenticationTime));
        }

        // Create user session
        string ipAddress = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "0.0.0.0";
        string userAgent = this.Request.Headers.UserAgent.ToString();
        var createSessionCommand = new CreateSessionCommand(
            user.Id,
            ipAddress,
            userAgent,
            AuthenticationMethod: "external",
            AuthenticatedAt: long.TryParse(upstreamAuthenticationTime, CultureInfo.InvariantCulture, out long seconds)
                && seconds >= DateTimeOffset.MinValue.ToUnixTimeSeconds() && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null,
            AuthenticationPolicy: authenticatedProvider);

        Result<CreateSessionResult> sessionResult = await this.createSessionUseCase.ExecuteAsync(createSessionCommand);
        if (sessionResult.IsFailure)
        {
            return this.RedirectToAction(nameof(Login), new { returnUrl, error = "external_auth_failed" });
        }
        string sessionId = sessionResult.Value.SessionId.Value.ToString();
        claims.Add(new Claim("sid", sessionId));
        claims.Add(new Claim("session_id", sessionId));

        var claimsIdentity = new ClaimsIdentity(claims, "Cookies");
        var claimsPrincipal = new ClaimsPrincipal(claimsIdentity);

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = true,
            IssuedUtc = authenticationTime,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
        };

        await this.HttpContext.SignInAsync("Cookies", claimsPrincipal, authProperties);
        this.AppendSessionMonitoringCookie(
            user.Id, sessionResult.Value.SessionId, authProperties.ExpiresUtc!.Value);

        return this.RedirectToValidatedUrl(returnUrl);
    }

    /// <summary>
    /// Handles login form submission.
    /// </summary>
    [HttpPost("~/Account/Login")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("InteractiveLogin")]
    
    public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null, bool fresh = false)
    {
        this.ViewData["ReturnUrl"] = returnUrl;
        this.ViewData["Fresh"] = fresh;

        if (!this.ModelState.IsValid)
        {
            return this.View(model);
        }

        string? emergencyProof = null;
        EmergencySignInContext? emergency = null;
        if (this.administrativeMfa.IsRequired && this.administrativeMfa.EmergencyUserId is { } emergencyId)
        {
            X509Certificate2? certificate = this.Request.IsHttps ? this.HttpContext.Connection.ClientCertificate : null;
            emergencyProof = certificate is null ? null : this.administrativeMfa.EmergencyEvidence(emergencyId, certificate);
            emergency = new EmergencySignInContext(emergencyId, emergencyProof is not null);
        }
        var command = new ValidateUserCredentialsCommand(model.Email, model.Password, emergency);
        Result<ValidateUserCredentialsResult> result = await this.validateCredentialsUseCase.ExecuteAsync(command);

        if (result.IsFailure)
        {
            this.ModelState.AddModelError(string.Empty, GetErrorMessage(result.Error.Code));
            return this.View(model);
        }

        if (result.Value.RequiresPasswordChange) { return this.RedirectToAction("FirstSignIn", "MyAccount"); }
        LocalRequirement requirement = this.administrativeMfa.Local.ForReturnUrl(returnUrl);
        if (emergencyProof is null && (requirement != LocalRequirement.Password || model.UseAuthenticator))
        {
            if (requirement == LocalRequirement.Passkey || result.Value.UserId.Value == this.administrativeMfa.EmergencyUserId)
            {
                return await this.FactorDeniedAsync(result.Value.UserId, "Sign in with a user-verified passkey.");
            }
            return await this.BeginFactorLoginAsync(result.Value, returnUrl, model.RememberMe == true);
        }
        return await this.CompleteLocalLoginAsync(result.Value, model, returnUrl, emergencyProof, emergency);
    }

    private async Task<IActionResult> CompleteLocalLoginAsync(ValidateUserCredentialsResult account, LoginViewModel? model,
        string? returnUrl, string? emergencyProof = null, EmergencySignInContext? emergency = null,
        string method = "password", DateTimeOffset? primaryTime = null, string? signInPasskey = null)
    {
        DateTimeOffset authenticationTime = primaryTime ?? this.administrativeMfa.Now;
        if (emergencyProof is not null && account.UserId.Value == emergency?.DesignatedUserId) { method = "emergency"; }
        LocalRequirement requirement = this.administrativeMfa.Local.ForReturnUrl(returnUrl);

        // Create claims for the authenticated user
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, account.UserId.Value.ToString()),
            new(LocalAuthenticationPolicy.Evidence, method),
            new(ClaimTypes.Email, account.Email),
            new(ClaimTypes.Name, account.DisplayName),
            new(Claims.AuthenticationTime, authenticationTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new(OpenIdentityStack.Api.Authorization.AdministrativeActorContext.HumanSubjectClaim, account.UserId.Value.ToString()),
            new(OpenIdentityStack.Api.Authorization.AdministrativeActorContext.HumanAuthenticationClaim, authenticationTime.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
        };

        // Create user session
        string ipAddress = this.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "0.0.0.0";
        string userAgent = this.Request.Headers.UserAgent.ToString();
        var createSessionCommand = new CreateSessionCommand(
            account.UserId,
            ipAddress,
            userAgent,
            ExpectedSecurityVersion: account.SecurityVersion,
            AuthenticationMethod: method,
            AuthenticatedAt: authenticationTime,
            AuthenticationPolicy: requirement.ToString());

        Result<CreateSessionResult> sessionResult = await this.createSessionUseCase.ExecuteAsync(createSessionCommand);
        if (sessionResult.IsFailure)
        {
            if (model is null) { return this.BadRequest(); }
            this.ModelState.AddModelError(string.Empty, "Unable to complete sign-in. Please try again.");
            return this.View(model);
        }
        string sessionId = sessionResult.Value.SessionId.Value.ToString();
        claims.Add(new Claim("sid", sessionId));
        claims.Add(new Claim("session_id", sessionId));

        if (method == LocalAuthenticationPolicy.Passkey && this.administrativeMfa.LocalPasskeyEvidence is { } passkeyProof)
        {
            claims.Add(new Claim(AdministrativeMfaPolicy.ClaimType, passkeyProof));
        }

        if (emergencyProof is not null && account.UserId.Value == emergency?.DesignatedUserId)
        {
            string actor = account.UserId.Value.ToString();
            await this.audit.LogAsync(actor, "EmergencyAdministrator.Authenticated", "User", actor);
            claims.Add(new Claim(AdministrativeMfaPolicy.ClaimType, emergencyProof));
        }

        var claimsIdentity = new ClaimsIdentity(claims, "Cookies");
        var claimsPrincipal = new ClaimsPrincipal(claimsIdentity);

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = model?.RememberMe == true,
            IssuedUtc = authenticationTime,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(model?.RememberMe == true ? 24 : 1)
        };
        if (signInPasskey is not null) { authProperties.SetString(signInPasskeyProperty, signInPasskey); }

        await this.HttpContext.SignInAsync("Cookies", claimsPrincipal, authProperties);
        this.AppendSessionMonitoringCookie(
            account.UserId, sessionResult.Value.SessionId, authProperties.ExpiresUtc!.Value);

        return this.RedirectToValidatedUrl(returnUrl);
    }

    /// <summary>
    /// Handles logout.
    /// </summary>
    [HttpPost("~/Account/Logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        try
        {
            string? sessionId = this.User.FindFirstValue("sid") ?? this.User.FindFirstValue("session_id");
            string actorId = this.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "interactive-user";
            if (sessionId is not null)
            {
                if (!Guid.TryParse(sessionId, out Guid parsedSessionId))
                {
                    return this.StatusCode(StatusCodes.Status500InternalServerError);
                }

                try
                {
                    Result terminationResult = await this.credentialTerminationService.TerminateSessionAsync(
                        new SessionId(parsedSessionId), actorId, "Interactive logout", isLogout: true);
                    if (terminationResult.IsFailure)
                    {
                        return this.StatusCode(StatusCodes.Status500InternalServerError);
                    }
                }
                catch (Exception)
                {
                    try
                    {
                        await this.audit.LogAsync(
                            "authentication",
                            "Authentication.InteractiveLogoutFailed",
                            "Session",
                            "interactive",
                            "Interactive session termination failed.",
                            this.HttpContext.RequestAborted);
                    }
                    catch (Exception)
                    {
                        // Cleanup must still continue when durable audit logging is unavailable.
                    }

                    return this.StatusCode(StatusCodes.Status500InternalServerError);
                }
            }

            return this.Redirect("/");
        }
        finally
        {
            try
            {
                await this.HttpContext.SignOutAsync("Cookies");
            }
            finally
            {
                this.HttpContext.Response.Cookies.Delete(
                    SessionManagementDefaults.SessionCookieName,
                    SessionManagementDefaults.CreateSessionCookieOptions());
            }
        }
    }

    /// <summary>
    /// Displays access denied page.
    /// </summary>
    [HttpGet("~/Account/AccessDenied")]
    public IActionResult AccessDenied()
    {
        return this.View();
    }

    private void AppendSessionMonitoringCookie(
        UserId userId,
        SessionId sessionId,
        DateTimeOffset expiresUtc)
    {
        string value = this.sessionMonitoringCookies.Create(userId, sessionId, expiresUtc);
        this.HttpContext.Response.Cookies.Append(
            SessionManagementDefaults.SessionCookieName,
            value,
            SessionManagementDefaults.CreateSessionCookieOptions(expiresUtc));
    }

    /// <summary>
    /// Reports whether the local login form is available in the current configuration.
    /// This never checks an anonymous email's account or administrator status.
    /// Uses POST to avoid exposing email in URL/logs for existing callers.
    /// </summary>
    [HttpPost("~/Account/CanAccessLocalLogin")]
    [EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> CanAccessLocalLogin([FromBody] CanAccessLocalLoginRequest? request)
    {
        if (!this.ModelState.IsValid || string.IsNullOrWhiteSpace(request?.Email))
        {
            return this.Json(new { canAccess = false });
        }

        AuthenticationSettingsDto settings = await this.GetAuthenticationSettingsAsync();

        // The form is available to anyone when fallback is enabled. Eligibility is
        // checked only after credential verification, never for an anonymous email.
        return this.Json(new { canAccess = settings.IsLocalDefault || settings.LocalFallbackEnabled });
    }

    /// <summary>
    /// Safely redirects to a validated URL, preventing open redirect attacks.
    /// Uses LocalRedirect which throws an exception if the URL is not local.
    /// </summary>
    private IActionResult RedirectToValidatedUrl(string? returnUrl)
    {
        if (!string.IsNullOrEmpty(returnUrl) && this.Url.IsLocalUrl(returnUrl))
        {
            try
            {
                // LocalRedirect throws InvalidOperationException if URL is not local
                return this.LocalRedirect(returnUrl);
            }
            catch (InvalidOperationException)
            {
                // If somehow a non-local URL passed IsLocalUrl, redirect to home
                return this.Redirect("/");
            }
        }

        return this.Redirect("/");
    }

    private async Task<AuthenticationSettingsDto> GetAuthenticationSettingsAsync()
    {
        Result<AuthenticationSettingsDto> result = await this.authenticationSettings.HandleAsync(new GetAuthenticationSettingsQuery());
        if (result.IsFailure)
        {
            return new AuthenticationSettingsDto(AuthenticationSettings.LocalProviderId, true, true, DateTimeOffset.UtcNow);
        }

        return result.Value;
    }

    private static string GetErrorMessage(string errorCode)
    {
        return errorCode switch
        {
            "Unauthorized.User.InvalidCredentials" => "Invalid email or password.",
            "Forbidden.User.AccountDisabled" => "Invalid email or password.",
            "Forbidden.User.AccountNotVerified" => "Please verify your email address before logging in.",
            "Forbidden.AuthenticationSettings.LocalAuthNotPermitted" => "Invalid email or password.",
            _ => "An error occurred during login. Please try again."
        };
    }
}

/// <summary>
/// View model for the login form.
/// </summary>
public sealed class LoginViewModel
{
    /// <summary>
    /// Gets or sets the email address.
    /// </summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the password.
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets whether to remember the login.
    /// </summary>
    public bool? RememberMe { get; set; }
    public bool UseAuthenticator { get; set; }
}

/// <summary>
/// Request model for checking if local login is accessible.
/// </summary>
public sealed class CanAccessLocalLoginRequest
{
    /// <summary>
    /// Gets or sets the email address to check.
    /// </summary>
    public string? Email { get; set; }
}
