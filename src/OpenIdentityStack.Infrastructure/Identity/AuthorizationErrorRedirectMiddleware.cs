using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OpenIdentityStack.Infrastructure.Identity;

/// <summary>
/// Middleware that rewrites authorization errors into a response delivered to the client's
/// redirect URI when client_id and redirect_uri are valid, per OIDC Core §3.1.2.6.
/// </summary>
public sealed class AuthorizationErrorRedirectMiddleware(RequestDelegate next)
{
    /// <summary>
    /// Intercepts OpenIddict authorization errors before they are written to the client and
    /// re-encodes them using the response mode the request asked for.
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method)
            && !HttpMethods.IsPost(context.Request.Method))
        {
            await next(context);
            return;
        }

        if (!context.Request.Path.Equals("/connect/authorize", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        IOpenIddictApplicationManager applicationManager = context.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
        Stream originalBody = context.Response.Body;
        await using var responseBuffer = new MemoryStream();
        context.Response.Body = responseBuffer;

        try
        {
            await next(context);

            AuthorizationErrorDecision decision =
                await AuthorizationErrorRedirectHelper.DecideAsync(context, applicationManager);
            if (decision.Delivered is { } delivered)
            {
                context.Response.Body = originalBody;
                await WriteErrorResponseAsync(context, delivered);
                return;
            }

            if (decision.LocalDescription is { } description)
            {
                context.Response.Body = originalBody;
                await WriteLocalErrorPageAsync(context, decision.LocalError, description);
                return;
            }

            responseBuffer.Position = 0;
            await responseBuffer.CopyToAsync(originalBody, context.RequestAborted);
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    private static async Task WriteErrorResponseAsync(HttpContext context, AuthorizationErrorResponse errorResponse)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";

        if (string.Equals(errorResponse.ResponseMode, ResponseModes.FormPost, StringComparison.Ordinal))
        {
            byte[] document = Encoding.UTF8.GetBytes(errorResponse.BuildFormPostDocument());

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html;charset=UTF-8";
            context.Response.ContentLength = document.Length;
            await context.Response.Body.WriteAsync(document, context.RequestAborted);
            return;
        }

        context.Response.Headers.Location = errorResponse.BuildLocation();
        context.Response.StatusCode = StatusCodes.Status302Found;
        context.Response.ContentLength = 0;
        context.Response.ContentType = null;
    }

    private static async Task WriteLocalErrorPageAsync(HttpContext context, string? error, string description)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        context.Response.Headers.Remove("Location");
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/html; charset=utf-8";

        byte[] document = Encoding.UTF8.GetBytes(BuildLocalErrorDocument(error, description));
        context.Response.ContentLength = document.Length;
        await context.Response.Body.WriteAsync(document, context.RequestAborted);
    }

    /// <summary>
    /// Renders the on-server page shown when an authorization error cannot be returned to a
    /// redirect URI. The text is fixed server-side copy, HTML-encoded, and never includes the
    /// caller's raw parameter values.
    /// </summary>
    internal static string BuildLocalErrorDocument(string? error, string description)
    {
        StringBuilder builder = new StringBuilder()
            .Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<title>Authorization request rejected</title></head><body>")
            .Append("<h1>The request was rejected.</h1><p>");

        if (!string.IsNullOrWhiteSpace(error))
        {
            builder.Append(HtmlEncoder.Default.Encode(error)).Append(": ");
        }

        return builder
            .Append(HtmlEncoder.Default.Encode(description))
            .Append("</p></body></html>")
            .ToString();
    }
}

/// <summary>
/// Extension methods for registering the authorization error redirect middleware.
/// </summary>
public static class AuthorizationErrorRedirectMiddlewareExtensions
{
    /// <summary>
    /// Rewrites authorization endpoint protocol errors into a response delivered to the
    /// registered redirect URI when client_id and redirect_uri are valid, per OIDC Core §3.1.2.6.
    /// </summary>
    public static IApplicationBuilder UseAuthorizationErrorRedirects(this IApplicationBuilder app) =>
        app.UseMiddleware<AuthorizationErrorRedirectMiddleware>();
}

/// <summary>
/// An authorization error that is deliverable to the client, encoded using the response mode
/// the authorization request asked for.
/// </summary>
/// <param name="ResponseMode">The response mode used to deliver the error.</param>
/// <param name="RedirectUri">The validated redirect URI the error is delivered to.</param>
/// <param name="Parameters">The error parameters, in the order they are written.</param>
internal sealed record AuthorizationErrorResponse(
    string ResponseMode,
    string RedirectUri,
    IReadOnlyList<KeyValuePair<string, string?>> Parameters)
{
    /// <summary>
    /// Builds the <c>Location</c> header value for the query and fragment response modes.
    /// </summary>
    internal string BuildLocation() =>
        string.Equals(ResponseMode, ResponseModes.Fragment, StringComparison.Ordinal)
            ? string.Concat(RedirectUri, "#", EncodeParameters())
            : QueryHelpers.AddQueryString(RedirectUri, Parameters);

    /// <summary>
    /// Builds the self-submitting HTML document used by the form_post response mode.
    /// </summary>
    internal string BuildFormPostDocument()
    {
        StringBuilder builder = new StringBuilder()
            .Append("<!DOCTYPE html><html><head><title>Submitting authorization response</title></head>")
            .Append("<body onload=\"document.forms[0].submit()\">")
            .Append("<form method=\"post\" action=\"")
            .Append(HtmlEncoder.Default.Encode(RedirectUri))
            .Append("\">");

        foreach ((string name, string? value) in Parameters)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            builder.Append("<input type=\"hidden\" name=\"")
                .Append(HtmlEncoder.Default.Encode(name))
                .Append("\" value=\"")
                .Append(HtmlEncoder.Default.Encode(value))
                .Append("\"/>");
        }

        return builder
            .Append("<noscript><button type=\"submit\">Continue</button></noscript>")
            .Append("</form></body></html>")
            .ToString();
    }

    private string EncodeParameters() => string.Join(
        '&',
        Parameters
            .Where(parameter => !string.IsNullOrEmpty(parameter.Value))
            .Select(parameter => string.Concat(
                Uri.EscapeDataString(parameter.Key),
                "=",
                Uri.EscapeDataString(parameter.Value!))));
}

/// <summary>
/// How an authorization failure is shown: delivered to a validated redirect URI, or rendered
/// on the authorization endpoint because no redirect would be safe.
/// </summary>
/// <param name="Delivered">The redirect or form-post response, when the client and redirect URI are trusted.</param>
/// <param name="LocalError">The OAuth error code shown on the local page.</param>
/// <param name="LocalDescription">The fixed description shown on the local page.</param>
internal sealed record AuthorizationErrorDecision(
    AuthorizationErrorResponse? Delivered,
    string? LocalError,
    string? LocalDescription)
{
    internal static AuthorizationErrorDecision PassThrough { get; } = new(null, null, null);

    internal static AuthorizationErrorDecision Page(string? error, string description) =>
        new(null, error, description);
}

internal static class AuthorizationErrorRedirectHelper
{
    private const string incompleteRequest = "The authorization request could not be completed.";
    private const string unknownClient = "The client identifier is unknown.";
    private const string unregisteredRedirectUri = "redirect_uri is not registered for this client.";

    internal static async Task<AuthorizationErrorDecision> DecideAsync(
        HttpContext context,
        IOpenIddictApplicationManager applicationManager)
    {
        if (context.Response.StatusCode != StatusCodes.Status400BadRequest)
        {
            return AuthorizationErrorDecision.PassThrough;
        }

        OpenIddictServerTransaction? transaction =
            context.Features.Get<OpenIddictServerAspNetCoreFeature>()?.Transaction;
        OpenIddictRequest? request = transaction?.Request;
        OpenIddictResponse? response = transaction?.Response;
        string? error = response?.Error;

        if (request is null || response is null || string.IsNullOrWhiteSpace(error))
        {
            return AuthorizationErrorDecision.Page(error, incompleteRequest);
        }

        if (string.IsNullOrWhiteSpace(request.ClientId))
        {
            return AuthorizationErrorDecision.Page(error, "The client_id parameter is missing.");
        }

#pragma warning disable CA2012
        object? application = await applicationManager.FindByClientIdAsync(request.ClientId, context.RequestAborted);
        if (application is null)
        {
            return AuthorizationErrorDecision.Page(error, unknownClient);
        }

        if (string.IsNullOrWhiteSpace(request.RedirectUri))
        {
            return AuthorizationErrorDecision.Page(error, "The redirect_uri parameter is missing.");
        }

        if (!await applicationManager.ValidateRedirectUriAsync(application, request.RedirectUri, context.RequestAborted))
        {
            return AuthorizationErrorDecision.Page(
                error,
                string.Equals(error, Errors.InvalidRequest, StringComparison.Ordinal)
                    ? unregisteredRedirectUri
                    : Describe(error));
        }
#pragma warning restore CA2012

        // An unrecognised response_mode cannot be honoured, and silently downgrading it to a
        // query redirect would deliver the error somewhere the client is not listening.
        if (ResolveResponseMode(request) is not { } responseMode)
        {
            return AuthorizationErrorDecision.Page(error, "The requested response mode cannot be used.");
        }

        var parameters = new List<KeyValuePair<string, string?>>
        {
            new(Parameters.Error, response.Error),
            new(Parameters.ErrorDescription, response.ErrorDescription),
            new(Parameters.ErrorUri, response.ErrorUri)
        };

        if (ExtractState(request) is { } state)
        {
            parameters.Add(new KeyValuePair<string, string?>(Parameters.State, state));
        }

        return new AuthorizationErrorDecision(
            new AuthorizationErrorResponse(responseMode, request.RedirectUri, parameters),
            null,
            null);
    }

    private static string Describe(string error) => error switch
    {
        Errors.InvalidRequest => "The authorization request is invalid.",
        Errors.InvalidClient => unknownClient,
        Errors.UnauthorizedClient => "The client is not allowed to use this request.",
        Errors.AccessDenied => "Access was denied.",
        Errors.UnsupportedResponseType => "The response type is not supported.",
        Errors.InvalidScope => "The requested scope is not allowed.",
        Errors.ServerError => "The authorization server could not complete the request.",
        Errors.TemporarilyUnavailable => "The authorization server is temporarily unavailable.",
        Errors.LoginRequired => "The user is not currently authenticated.",
        Errors.RequestNotSupported => "The request parameter is not supported.",
        Errors.RequestUriNotSupported => "The request_uri parameter is not supported.",
        _ => incompleteRequest
    };

    /// <summary>
    /// Resolves the response mode the error must be encoded with, or <see langword="null"/> when
    /// the request asked for one this middleware cannot render.
    /// </summary>
    internal static string? ResolveResponseMode(OpenIddictRequest request)
    {
        // An outer response_mode was validated with the OAuth request. A value carried only
        // inside a rejected request object is still the channel the client is listening on.
        string? requested = string.IsNullOrWhiteSpace(request.ResponseMode)
            ? ReadUnsignedRequestObjectString(request, Parameters.ResponseMode)
            : request.ResponseMode;

        if (string.IsNullOrWhiteSpace(requested))
        {
            // Per OAuth 2.0 Multiple Response Type Encoding Practices, response types that return
            // artifacts through the front channel default to the fragment encoding.
            return request.HasResponseType(ResponseTypes.Token)
                || request.HasResponseType(ResponseTypes.IdToken)
                ? ResponseModes.Fragment
                : ResponseModes.Query;
        }

        return requested switch
        {
            ResponseModes.Query or ResponseModes.Fragment or ResponseModes.FormPost => requested,
            _ => null
        };
    }

    internal static string? ExtractState(OpenIddictRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.State))
        {
            return request.State;
        }

        return ReadUnsignedRequestObjectString(request, Parameters.State);
    }

    /// <summary>
    /// Reads one string claim from an unverified request-object payload. The object is rejected
    /// and is never merged into the authorization request; only delivery values are recovered.
    /// </summary>
    private static string? ReadUnsignedRequestObjectString(OpenIddictRequest request, string claimName)
    {
        string? requestObject = request.Request;
        if (string.IsNullOrWhiteSpace(requestObject))
        {
            return null;
        }

        string[] segments = requestObject.Split('.');
        if (segments.Length < 2 || string.IsNullOrWhiteSpace(segments[1]))
        {
            return null;
        }

        try
        {
            byte[] payloadBytes = WebEncoders.Base64UrlDecode(segments[1]);
            using var document = JsonDocument.Parse(payloadBytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return document.RootElement.TryGetProperty(claimName, out JsonElement claim)
                && claim.ValueKind == JsonValueKind.String
                ? claim.GetString()
                : null;
        }
        catch (FormatException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
