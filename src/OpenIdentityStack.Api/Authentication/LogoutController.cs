using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Sessions.Commands;
using OpenIdentityStack.Domain.Common;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OpenIdentityStack.Infrastructure.Identity;
using AppPermissions = OpenIdentityStack.Application.Authorization.Permissions;

namespace OpenIdentityStack.Api.Authentication;

/// <summary>
/// Controller for OpenID Connect logout endpoints including Single Logout (SLO).
/// </summary>
[ApiController]
[Route("connect")]
public sealed class LogoutController : Controller
{
    private readonly IProcessLogoutUseCase processLogoutUseCase;
    private readonly IFrontChannelLogoutService frontChannelLogoutService;
    private readonly ILogoutNotifier logoutNotifier;
    private readonly IOpenIddictRequestService requestService;
    private readonly IAntiforgery antiforgery;

    public LogoutController(
        IProcessLogoutUseCase processLogoutUseCase,
        IFrontChannelLogoutService frontChannelLogoutService,
        ILogoutNotifier logoutNotifier,
        IOpenIddictRequestService requestService,
        IAntiforgery antiforgery)
    {
        this.processLogoutUseCase = processLogoutUseCase;
        this.frontChannelLogoutService = frontChannelLogoutService;
        this.logoutNotifier = logoutNotifier;
        this.requestService = requestService;
        this.antiforgery = antiforgery;
    }

    /// <summary>
    /// OpenID Connect End Session Endpoint.
    /// Processes logout and triggers Single Logout (SLO) to participating clients.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Logout response with optional front-channel logout iframes.</returns>
    [AcceptVerbs("GET", "POST", Route = "logout")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LogoutResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(
        CancellationToken cancellationToken = default)
    {
        OpenIddictRequest request = this.requestService.GetRequest(this.HttpContext) ?? new OpenIddictRequest();
        if (HttpMethods.IsGet(this.HttpContext.Request.Method)
            || (HttpMethods.IsPost(this.HttpContext.Request.Method)
                && !await this.IsLogoutConfirmationRequestAsync(cancellationToken)))
        {
            return this.RenderLogoutConfirmation(request);
        }

        try
        {
            await this.antiforgery.ValidateRequestAsync(this.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return this.WantsHtml() ? this.LogoutResult(false) : this.BadRequest();
        }

        return await this.ProcessLogoutAsync(request, cancellationToken);
    }

    private async Task<IActionResult> ProcessLogoutAsync(
        OpenIddictRequest request,
        CancellationToken cancellationToken)
    {
        string? postLogoutRedirectUri = request.PostLogoutRedirectUri;
        string? state = request.State;

        // CRITICAL: Always sign out the authentication cookies to terminate the SSO session.
        // This must happen before any response is sent to ensure the session is properly cleared.
        await this.HttpContext.SignOutAsync("Cookies");
        await this.HttpContext.SignOutAsync("ExternalCookie");

        // Also delete the session management cookie
        this.HttpContext.Response.Cookies.Delete(
            SessionManagementDefaults.SessionCookieName,
            SessionManagementDefaults.CreateSessionCookieOptions());

        SessionId? sessionId = this.GetCurrentSessionId();
        if (sessionId is null)
        {
            // No active session, just redirect if provided
            if (!string.IsNullOrEmpty(postLogoutRedirectUri))
            {
                return this.Redirect(AppendStateParameter(postLogoutRedirectUri, state));
            }

            return this.WantsHtml() ? this.LogoutResult(true) : this.Ok(new LogoutResponse(true, "No active session", postLogoutRedirectUri, []));
        }

        // The initiating client is not resolved from 'id_token_hint'. Decoding the hint without
        // validating it would let a caller name any client it likes, and validating it through
        // OpenIddict is not implemented (deferred item 3 in
        // docs/reference/DEFERRED-BACKEND-REMEDIATION-ITEMS.md). Until then no client is treated
        // as the initiator, so every client with a logout URI is notified.
        string? initiatingClientId = null;

        // Process the logout
        string actorId = this.HttpContext.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? this.HttpContext.User?.FindFirst("sub")?.Value
            ?? this.HttpContext.User?.Identity?.Name
            ?? "system";
        Result<ProcessLogoutResult> result = await this.processLogoutUseCase.ExecuteAsync(sessionId.Value, initiatingClientId, actorId, cancellationToken);

        if (result.IsFailure)
        {
            return this.WantsHtml() ? this.LogoutResult(false) : this.BadRequest(new LogoutResponse(false, result.Error.Description, null, []));
        }

        if (result.Value.FrontChannelLogoutUrls.Count > 0)
        {
            string[] frameOrigins = result.Value.FrontChannelLogoutUrls
                .Select(url => Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.GetLeftPart(UriPartial.Authority) : null)
                .Where(origin => origin is not null)
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (frameOrigins.Length > 0)
            {
                string existingPolicy = this.HttpContext.Response.Headers["Content-Security-Policy"].ToString();
                string framePolicy = $"frame-src 'self' {string.Join(" ", frameOrigins)};";
                string retainedPolicy = string.Join("; ", existingPolicy.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(directive => !directive.Split(' ', 2)[0].Equals("frame-src", StringComparison.OrdinalIgnoreCase)));
                this.HttpContext.Response.Headers["Content-Security-Policy"] = retainedPolicy.Length > 0
                    ? $"{retainedPolicy}; {framePolicy}"
                    : framePolicy;
            }
            this.ViewData["PostLogoutRedirectUri"] = postLogoutRedirectUri;
            this.ViewData["FrontChannelLogoutFrames"] = result.Value.FrontChannelLogoutUrls;
            this.ViewData["State"] = state;
            return this.View("~/Authentication/Views/Logout.cshtml");
        }

        // No front-channel logout needed, redirect immediately
        if (!string.IsNullOrEmpty(postLogoutRedirectUri))
        {
            return this.Redirect(AppendStateParameter(postLogoutRedirectUri, state));
        }

        return this.WantsHtml() ? this.LogoutResult(true) : this.Ok(new LogoutResponse(true, "Logout successful", postLogoutRedirectUri, []));
    }

    private bool WantsHtml() => this.Request.GetTypedHeaders().Accept?
        .Where(item => item.Quality != 0)
        .OrderByDescending(item => item.Quality ?? 1)
        .FirstOrDefault()?.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) == true;

    private ViewResult LogoutResult(bool signedOut)
    {
        ViewResult view = this.View("~/Authentication/Views/LogoutResult.cshtml", signedOut);
        view.StatusCode = signedOut ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
        return view;
    }

    private ViewResult RenderLogoutConfirmation(OpenIddictRequest request)
    {
        this.ViewData["IdTokenHint"] = request.IdTokenHint;
        this.ViewData["PostLogoutRedirectUri"] = request.PostLogoutRedirectUri;
        this.ViewData["State"] = request.State;
        this.ViewData["ClientId"] = request.ClientId;
        return this.View("~/Authentication/Views/LogoutConfirmation.cshtml");
    }

    private async Task<bool> IsLogoutConfirmationRequestAsync(CancellationToken cancellationToken)
    {
        if (!this.HttpContext.Request.HasFormContentType)
        {
            return false;
        }

        IFormCollection form = await this.HttpContext.Request.ReadFormAsync(cancellationToken);
        return string.Equals(form["confirm_logout"], "true", StringComparison.Ordinal);
    }

    /// <summary>
    /// API endpoint for administrative session logout.
    /// </summary>
    /// <param name="sessionId">The session ID to terminate.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    [HttpPost("api/admin/sessions/{sessionId}/logout")]
    [Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, Policy = AppPermissions.Sessions.Revoke)]
    [ProducesResponseType(typeof(LogoutResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AdminLogout(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        string actorId = this.HttpContext.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? this.HttpContext.User?.FindFirst("sub")?.Value
            ?? this.HttpContext.User?.Identity?.Name
            ?? "system";
        Result<ProcessLogoutResult> result = await this.processLogoutUseCase.ExecuteAsync(new SessionId(sessionId), null, actorId, cancellationToken);

        if (result.IsFailure)
        {
            if (result.Error.Code.Contains("NotFound", StringComparison.Ordinal))
            {
                return this.NotFound(new { error = result.Error.Description });
            }
            return this.BadRequest(new { error = result.Error.Description });
        }

        return this.Ok(new LogoutResponse(
            true,
            "Session terminated",
            null,
            []));
    }

    private SessionId? GetCurrentSessionId()
    {
        // Extract session ID from claims if present
        string? sessionIdClaim = this.HttpContext.User?.FindFirst("sid")?.Value
            ?? this.HttpContext.User?.FindFirst("session_id")?.Value;
        if (!string.IsNullOrEmpty(sessionIdClaim) && Guid.TryParse(sessionIdClaim, out Guid sessionGuid))
        {
            return new SessionId(sessionGuid);
        }

        // Session resolution from the session cookie and the OpenIddict authentication context
        // is not implemented. Tracked as deferred item 3 in
        // docs/reference/DEFERRED-BACKEND-REMEDIATION-ITEMS.md; until then a request whose
        // principal carries no 'sid' claim is treated as having no active session.
        return null;
    }

    /// <summary>
    /// Appends the state parameter to the redirect URI if provided.
    /// According to OIDC RP-Initiated Logout spec, the state parameter must be returned to the client.
    /// </summary>
    /// <param name="redirectUri">The base redirect URI.</param>
    /// <param name="state">The state parameter from the logout request.</param>
    /// <returns>The redirect URI with state parameter appended if provided.</returns>
    private static string AppendStateParameter(string redirectUri, string? state)
    {
        if (string.IsNullOrEmpty(state))
        {
            return redirectUri;
        }

        // Use QueryHelpers to properly append the state parameter
        return QueryHelpers.AddQueryString(redirectUri, "state", state);
    }

}

/// <summary>
/// Response from the logout endpoint.
/// </summary>
/// <param name="Success">Whether the logout was successful.</param>
/// <param name="Message">Status message.</param>
/// <param name="PostLogoutRedirectUri">Optional URI to redirect to after logout.</param>
/// <param name="FrontChannelLogoutFrames">Iframes for front-channel logout to participating clients.</param>
public sealed record LogoutResponse(
    bool Success,
    string Message,
    string? PostLogoutRedirectUri,
    IReadOnlyList<FrontChannelLogoutIframe> FrontChannelLogoutFrames);

/// <summary>
/// Represents an iframe for front-channel logout.
/// </summary>
/// <param name="Url">The URL to render in an iframe for front-channel logout.</param>
public sealed record FrontChannelLogoutIframe(string Url);
