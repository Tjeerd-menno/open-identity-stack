using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using OpenIdentityStack.Infrastructure.Identity;
using static OpenIddict.Abstractions.OpenIddictConstants;

#pragma warning disable CA2012 // NSubstitute setup captures ValueTask-returning calls.

namespace OpenIdentityStack.Infrastructure.Tests.Identity;

public sealed class AuthorizationErrorRedirectMiddlewareTests
{
    private const string ClientId = "oidf-code-client";
    private const string RedirectUri = "https://client.example.com/callback";

    private readonly IOpenIddictApplicationManager _applicationManager = Substitute.For<IOpenIddictApplicationManager>();

    [Fact]
    public async Task InvokeAsync_RedirectsInvalidRequest_WhenClientAndRedirectUriAreValid()
    {
        // Arrange – invalid_request (e.g. a bad code_challenge_method) must redirect per OIDC Core §3.1.2.6
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            State = "state-456"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldStartWith(RedirectUri + "?");
        location.ShouldContain("error=invalid_request");
        location.ShouldContain("state=state-456");
    }

    [Fact]
    public async Task InvokeAsync_StillRedirectsRequestNotSupported()
    {
        // Arrange – the error this middleware was originally written for must keep redirecting
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(
            new OpenIddictRequest
            {
                ClientId = ClientId,
                RedirectUri = RedirectUri,
                ResponseType = ResponseTypes.Code,
                Request = CreateUnsignedRequestObject("state-123")
            },
            new OpenIddictResponse
            {
                Error = Errors.RequestNotSupported,
                ErrorDescription = "The 'request' parameter is not supported."
            });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldContain("error=request_not_supported");
        location.ShouldContain("state=state-123");
    }

    [Fact]
    public async Task InvokeAsync_RestoresStateFromJwtRequestObject()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            Request = CreateUnsignedRequestObject("state-from-jwt")
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        context.Response.Headers.Location.ToString().ShouldContain("state=state-from-jwt");
    }

    [Fact]
    public async Task InvokeAsync_UsesFormPost_WhenResponseModeIsOnlyInsideTheRequestObject()
    {
        // Arrange – the conformance suite copies response_mode into the request object and
        // omits the duplicate from the query. Rejecting the object must still post the error.
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(
            new OpenIddictRequest
            {
                ClientId = ClientId,
                RedirectUri = RedirectUri,
                ResponseType = ResponseTypes.Code,
                Request = CreateUnsignedRequestObject("state-in-object", ResponseModes.FormPost)
            },
            new OpenIddictResponse
            {
                Error = Errors.RequestNotSupported,
                ErrorDescription = "The 'request' parameter is not supported."
            });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertFormPost(context, Errors.RequestNotSupported, "state-in-object");
    }

    [Fact]
    public async Task InvokeAsync_UsesFormPostForAnyError_WhenResponseModeIsOnlyInsideTheRequestObject()
    {
        // Arrange – response mode is a property of the request, not of one error code
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            Request = CreateUnsignedRequestObject("state-any-error", ResponseModes.FormPost)
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertFormPost(context, Errors.InvalidRequest, "state-any-error");
    }

    [Fact]
    public async Task InvokeAsync_UsesFragment_WhenResponseModeIsOnlyInsideTheRequestObject()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            Request = CreateUnsignedRequestObject("state-fragment-object", ResponseModes.Fragment)
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldStartWith(RedirectUri + "#");
        location.ShouldContain("error=invalid_request");
        location.ShouldContain("state=state-fragment-object");
        location.ShouldNotContain("?");
    }

    [Fact]
    public async Task InvokeAsync_LeavesErrorPage_WhenRequestObjectResponseModeIsUnsupported()
    {
        // Arrange – an unsupported mode inside the object must not be downgraded to a query redirect
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            Request = CreateUnsignedRequestObject("state-web-message", "web_message")
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "The requested response mode cannot be used.");
        ReadBody(context).ShouldNotContain("web_message");
        ReadBody(context).ShouldNotContain("state-web-message");
    }

    [Fact]
    public async Task InvokeAsync_RendersHtmlErrorPage_WhenRedirectUriIsOnlyInsideTheRequestObject()
    {
        // Arrange – a redirect_uri inside a rejected request object is not a place we may send the browser
        AllowClient();
        const string objectUri = "https://evil.example/from-request-object";
        string header = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"alg":"none"}"""));
        string payload = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(
            $$"""{"redirect_uri":"{{objectUri}}","state":"inside-only"}"""));
        DefaultHttpContext context = CreateAuthorizationContext(
            new OpenIddictRequest
            {
                ClientId = ClientId,
                ResponseType = ResponseTypes.Code,
                Request = $"{header}.{payload}."
            },
            new OpenIddictResponse
            {
                Error = Errors.RequestNotSupported,
                ErrorDescription = $"redirect_uri {objectUri} was supplied"
            });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.RequestNotSupported, "The redirect_uri parameter is missing.");
        ReadBody(context).ShouldNotContain(objectUri);
        ReadBody(context).ShouldNotContain("inside-only");
    }

    [Fact]
    public async Task InvokeAsync_PrefersOuterResponseMode_OverTheRequestObject()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            ResponseMode = ResponseModes.Query,
            State = "outer-state",
            Request = CreateUnsignedRequestObject("inner-state", ResponseModes.FormPost)
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldStartWith(RedirectUri + "?");
        location.ShouldContain("error=invalid_request");
        location.ShouldContain("state=outer-state");
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task InvokeAsync_DefaultsToQuery_WhenRequestObjectPayloadIsNotAnObject(string payloadJson)
    {
        // Arrange – an outer state used to skip payload parsing. response_mode resolution now
        // reads the object, and a non-object payload must not become a server error.
        AllowClient();
        string header = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"alg":"none"}"""));
        string payload = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            State = "outer-state",
            Request = $"{header}.{payload}."
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldStartWith(RedirectUri + "?");
        location.ShouldContain("error=invalid_request");
        location.ShouldContain("state=outer-state");
    }

    [Fact]
    public async Task InvokeAsync_DefaultsToQuery_WhenRequestObjectPayloadIsMalformed()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            State = "outer-state",
            Request = "not-a-jwt"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        context.Response.Headers.Location.ToString().ShouldContain("error=invalid_request");
    }

    [Fact]
    public async Task InvokeAsync_UsesFormPost_WhenRequestedResponseModeIsFormPost()
    {
        // Arrange – a form_post client never consumes a query redirect, so the error must be posted back
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            ResponseMode = ResponseModes.FormPost,
            State = "state-form-post"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        context.Response.ContentType.ShouldBe("text/html;charset=UTF-8");
        context.Response.Headers.Location.ToString().ShouldBeEmpty();

        string body = ReadBody(context);
        body.ShouldContain($"""<form method="post" action="{RedirectUri}">""");
        body.ShouldContain("""<input type="hidden" name="error" value="invalid_request"/>""");
        body.ShouldContain("""<input type="hidden" name="state" value="state-form-post"/>""");
    }

    [Fact]
    public async Task InvokeAsync_UsesFragment_WhenRequestedResponseModeIsFragment()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            ResponseMode = ResponseModes.Fragment,
            State = "state-fragment"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status302Found);
        string location = context.Response.Headers.Location.ToString();
        location.ShouldStartWith(RedirectUri + "#");
        location.ShouldContain("error=invalid_request");
        location.ShouldContain("state=state-fragment");
        location.ShouldNotContain("?");
    }

    [Fact]
    public async Task InvokeAsync_DefaultsToFragment_ForFrontChannelResponseTypes()
    {
        // Arrange – implicit and hybrid flows default to the fragment encoding
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = $"{ResponseTypes.Code} {ResponseTypes.IdToken}",
            State = "state-hybrid"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.Headers.Location.ToString().ShouldStartWith(RedirectUri + "#");
    }

    [Fact]
    public async Task InvokeAsync_LeavesErrorPage_WhenResponseModeIsUnsupported()
    {
        // Arrange – silently downgrading to a query redirect would deliver the error
        // somewhere the client is not listening
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code,
            ResponseMode = "web_message"
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "The requested response mode cannot be used.");
        ReadBody(context).ShouldNotContain("web_message");
    }

    [Fact]
    public async Task InvokeAsync_LeavesErrorPage_WhenRedirectUriIsMissing()
    {
        // Arrange – missing redirect_uri means we cannot safely redirect
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            ResponseType = ResponseTypes.Code
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "The redirect_uri parameter is missing.");
    }

    [Fact]
    public async Task InvokeAsync_RendersHtmlErrorPage_WhenClientIdIsMissing()
    {
        // Arrange
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "The client_id parameter is missing.");
        await _applicationManager.DidNotReceive()
            .FindByClientIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InvokeAsync_RendersHtmlErrorPage_WhenClientIsUnknown()
    {
        // Arrange
        const string clientId = "attacker-client-id";
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = clientId,
            RedirectUri = "https://evil.example/callback",
            ResponseType = ResponseTypes.Code
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "The client identifier is unknown.");
        string body = ReadBody(context);
        body.ShouldNotContain(clientId);
        body.ShouldNotContain("evil.example");
    }

    [Fact]
    public async Task InvokeAsync_EncodesHostileErrorText_OnTheLocalPage()
    {
        // Arrange
        DefaultHttpContext context = CreateAuthorizationContext(
            new OpenIddictRequest
            {
                ClientId = "attacker-client-id",
                RedirectUri = "https://evil.example/callback?x=<script>",
                ResponseType = ResponseTypes.Code
            },
            new OpenIddictResponse
            {
                Error = "invalid_request\"><script>alert(1)</script>",
                ErrorDescription = "https://evil.example/callback?x=<script>"
            });

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.ContentType.ShouldBe("text/html; charset=utf-8");
        string body = ReadBody(context);
        body.ShouldContain("The request was rejected.");
        body.ShouldContain("&lt;script&gt;");
        body.ShouldNotContain("<script>");
        body.ShouldNotContain("evil.example");
        body.ShouldNotContain("attacker-client-id");
    }

    [Fact]
    public async Task InvokeAsync_LeavesErrorPage_WhenRedirectUriIsNotRegistered()
    {
        // Arrange
        object application = new();
        _applicationManager.FindByClientIdAsync(ClientId, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<object?>(application));
        _applicationManager.ValidateRedirectUriAsync(application, RedirectUri, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(false));

        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code
        });

        // Act
        await InvokeAsync(context);

        // Assert
        AssertLocalErrorPage(context, Errors.InvalidRequest, "redirect_uri is not registered for this client.");
        ReadBody(context).ShouldNotContain(RedirectUri);
    }

    [Fact]
    public async Task InvokeAsync_LeavesResponseUntouched_WhenThereIsNoError()
    {
        // Arrange – successful responses are never rewritten
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(
            new OpenIddictRequest
            {
                ClientId = ClientId,
                RedirectUri = RedirectUri,
                ResponseType = ResponseTypes.Code
            },
            new OpenIddictResponse(),
            statusCode: StatusCodes.Status200OK,
            body: "consent page");

        // Act
        await InvokeAsync(context);

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        ReadBody(context).ShouldBe("consent page");
        await _applicationManager.DidNotReceive()
            .FindByClientIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InvokeAsync_SkipsNonAuthorizationEndpoints()
    {
        // Arrange
        AllowClient();
        DefaultHttpContext context = CreateAuthorizationContext(new OpenIddictRequest
        {
            ClientId = ClientId,
            RedirectUri = RedirectUri,
            ResponseType = ResponseTypes.Code
        });
        context.Request.Path = "/connect/token";

        // Act
        await InvokeAsync(context);
        context.RequestServices.DidNotReceive().GetService(typeof(IOpenIddictApplicationManager));

        // Assert
        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        ReadBody(context).ShouldBe("error page");
    }

    private void AllowClient()
    {
        object application = new();
        _applicationManager.FindByClientIdAsync(ClientId, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<object?>(application));
        _applicationManager.ValidateRedirectUriAsync(application, RedirectUri, Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(true));
    }

    private Task InvokeAsync(HttpContext context)
    {
        var middleware = new AuthorizationErrorRedirectMiddleware(async downstream =>
        {
            HttpResponse response = downstream.Response;
            response.StatusCode = (int)downstream.Items["status"]!;
            await response.WriteAsync((string)downstream.Items["body"]!);
        });

        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IOpenIddictApplicationManager)).Returns(_applicationManager);
        context.RequestServices = services;
        return middleware.InvokeAsync(context);
    }

    private static DefaultHttpContext CreateAuthorizationContext(
        OpenIddictRequest request,
        OpenIddictResponse? response = null,
        int statusCode = StatusCodes.Status400BadRequest,
        string body = "error page")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/connect/authorize";
        context.Response.Body = new MemoryStream();
        context.Items["status"] = statusCode;
        context.Items["body"] = body;

        context.Features.Set(new OpenIddictServerAspNetCoreFeature
        {
            Transaction = new OpenIddictServerTransaction
            {
                Request = request,
                Response = response ?? new OpenIddictResponse
                {
                    Error = Errors.InvalidRequest,
                    ErrorDescription = "One or more parameters are invalid."
                }
            }
        });

        return context;
    }

    private static void AssertLocalErrorPage(HttpContext context, string error, string description)
    {
        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.ContentType.ShouldBe("text/html; charset=utf-8");
        context.Response.Headers.Location.ToString().ShouldBeEmpty();
        string body = ReadBody(context);
        body.ShouldContain("<h1>The request was rejected.</h1>");
        body.ShouldContain($"{error}: {description}");
        body.ShouldNotContain("<form");
    }

    private static string ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static void AssertFormPost(HttpContext context, string error, string state)
    {
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        context.Response.ContentType.ShouldBe("text/html;charset=UTF-8");
        context.Response.Headers.Location.ToString().ShouldBeEmpty();

        string body = ReadBody(context);
        body.ShouldContain($"""<form method="post" action="{RedirectUri}">""");
        body.ShouldContain($"""<input type="hidden" name="error" value="{error}"/>""");
        body.ShouldContain($"""<input type="hidden" name="state" value="{state}"/>""");
        body.ShouldNotContain($"{RedirectUri}?");
    }

    private static string CreateUnsignedRequestObject(string state, string? responseMode = null)
    {
        static string Encode(string json) =>
            WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(json));

        string responseModeProperty = responseMode is null
            ? string.Empty
            : $",\"response_mode\":\"{responseMode}\"";
        string header = Encode("""{"alg":"none"}""");
        string payload = Encode($$"""{"client_id":"{{ClientId}}","redirect_uri":"{{RedirectUri}}","response_type":"code","scope":"openid","state":"{{state}}"{{responseModeProperty}}}""");
        return $"{header}.{payload}.";
    }
}
