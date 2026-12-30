
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using OpenIddict.Abstractions;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Api.Tests.Helpers;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Sessions.Commands;
using OpenIdentityStack.Domain.Common;
using System.Security.Claims;

using SharedKernel;
namespace OpenIdentityStack.Api.Tests.Authentication;
public sealed class LogoutControllerTests : IDisposable
{
    private readonly IProcessLogoutUseCase _processLogoutUseCase;
    private readonly IFrontChannelLogoutService _frontChannelLogoutService;
    private readonly ILogoutNotifier _logoutNotifier;
    private readonly IOpenIddictRequestService _requestService;
    private readonly IAntiforgery _antiforgery;
    private readonly LogoutController _controller;

    public LogoutControllerTests()
    {
        this._processLogoutUseCase = Substitute.For<IProcessLogoutUseCase>();
        this._frontChannelLogoutService = Substitute.For<IFrontChannelLogoutService>();
        this._logoutNotifier = Substitute.For<ILogoutNotifier>();
        this._requestService = Substitute.For<IOpenIddictRequestService>();
        this._antiforgery = Substitute.For<IAntiforgery>();
        this._antiforgery.ValidateRequestAsync(Arg.Any<HttpContext>()).Returns(Task.CompletedTask);

        this._controller = new LogoutController(
            this._processLogoutUseCase,
            this._frontChannelLogoutService,
            this._logoutNotifier,
            this._requestService,
            this._antiforgery);

        DefaultHttpContext httpContext = HttpContextTestHelper.CreateWithAuthenticationServices();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.ContentType = "application/x-www-form-urlencoded";
        httpContext.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["confirm_logout"] = "true"
        });
        this._controller.ControllerContext = new ControllerContext
        {
            HttpContext = httpContext
        };
        this._controller.TempData = new TempDataDictionary(
            this._controller.HttpContext,
            Substitute.For<ITempDataProvider>());
    }

    [Fact]
    public async Task Logout_ShouldRenderConfirmation_ForProtocolPostWithoutConfirmationMarker()
    {
        // Arrange
        this._controller.HttpContext.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["client_id"] = "client"
        });
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest
        {
            ClientId = "client",
            PostLogoutRedirectUri = "https://example.com/logout",
            State = "protocol-state"
        });

        // Act
        IActionResult result = await this._controller.Logout();

        // Assert
        ViewResult view = result.ShouldBeOfType<ViewResult>();
        view.ViewName.ShouldBe("~/Authentication/Views/LogoutConfirmation.cshtml");
        view.ViewData["ClientId"].ShouldBe("client");
        view.ViewData["PostLogoutRedirectUri"].ShouldBe("https://example.com/logout");
        view.ViewData["State"].ShouldBe("protocol-state");
        await this._antiforgery.DidNotReceive().ValidateRequestAsync(Arg.Any<HttpContext>());
        await this._processLogoutUseCase.DidNotReceive().ExecuteAsync(
            Arg.Any<SessionId>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("abc", "https://example.com/logout?state=abc")]
    [InlineData(null, "https://example.com/logout")]
    public async Task Logout_ShouldRedirect_WhenNoSessionAndRedirectProvided(string? state, string expected)
    {
        var request = new OpenIddictRequest
        {
            PostLogoutRedirectUri = "https://example.com/logout",
            State = state
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // Act
        IActionResult result = await this._controller.Logout();

        // Assert - Controller now uses explicit SignOutAsync before redirecting, so returns RedirectResult
        RedirectResult redirect = result.ShouldBeOfType<RedirectResult>();
        redirect.Url.ShouldBe(expected);
        await this._processLogoutUseCase.DidNotReceiveWithAnyArgs().ExecuteAsync(default, null, string.Empty, default);
    }

    [Fact]
    public async Task Logout_ShouldReturnOk_WhenNoSessionAndNoRedirect()
    {
        // Arrange
        var request = new OpenIddictRequest();
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // Act
        IActionResult result = await this._controller.Logout();

        // Assert
        OkObjectResult ok = result.ShouldBeOfType<OkObjectResult>();
        LogoutResponse response = ok.Value.ShouldBeOfType<LogoutResponse>();
        response.Success.ShouldBeTrue();
        response.Message.ShouldBe("No active session");
        
        // Verify session cookie was deleted
        this._controller.HttpContext.Response.Headers.ShouldContain(h => h.Key == "Set-Cookie");
    }

    public void Dispose() => this._controller.Dispose();

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Logout_BrowserWithoutRedirect_ShowsReceiptOrRecovery(bool active, bool success)
    {
        this._controller.Request.Headers.Accept = "text/html,application/xhtml+xml,*/*;q=0.8";
        if (active)
        {
            SessionId sessionId = this.SignInForLogout();
            Result<ProcessLogoutResult> result = success
                ? new ProcessLogoutResult(sessionId, new LogoutNotificationResult(0, 0, []), [])
                : DomainError.Validation("Logout.Failed", "Logout failed");
            this._processLogoutUseCase.ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>()).Returns(result);
        }

        ViewResult view = (await this._controller.Logout()).ShouldBeOfType<ViewResult>();
        view.ViewName.ShouldBe("~/Authentication/Views/LogoutResult.cshtml");
        view.Model.ShouldBe(success);
        view.StatusCode.ShouldBe(success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    [Fact]
    public async Task Logout_ExpiredBrowserConfirmation_OffersRetryWithoutCallingLogout()
    {
        this._controller.Request.Headers.Accept = "text/html";
        this._antiforgery.ValidateRequestAsync(Arg.Any<HttpContext>())
            .Returns(Task.FromException(new AntiforgeryValidationException("Invalid confirmation")));

        ViewResult view = (await this._controller.Logout()).ShouldBeOfType<ViewResult>();
        view.Model.ShouldBe(false);
        view.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        this._controller.Response.Headers.ContainsKey("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task Logout_Get_RendersConfirmationWithoutTerminatingSession()
    {
        // Arrange
        this._controller.HttpContext.Request.Method = HttpMethods.Get;
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest());

        // Act
        IActionResult result = await this._controller.Logout();

        // Assert
        ViewResult view = result.ShouldBeOfType<ViewResult>();
        view.ViewName.ShouldBe("~/Authentication/Views/LogoutConfirmation.cshtml");
        await this._processLogoutUseCase.DidNotReceive().ExecuteAsync(
            Arg.Any<SessionId>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    private SessionId SignInForLogout()
    {
        var sessionId = SessionId.Create();
        this._controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("session_id", sessionId.Value.ToString()),
            new Claim("sub", "operator")
        ], "TestAuth"));
        return sessionId;
    }

    [Fact]
    public async Task Logout_WhenProcessFails_ReturnsBadRequest()
    {
        SessionId sessionId = this.SignInForLogout();
        this._processLogoutUseCase.ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)DomainError.Validation("Logout.Failed", "Logout failed"));

        BadRequestObjectResult result = (await this._controller.Logout()).ShouldBeOfType<BadRequestObjectResult>();
        LogoutResponse response = result.Value.ShouldBeOfType<LogoutResponse>();
        response.Success.ShouldBeFalse();
        response.Message.ShouldBe("Logout failed");
    }

    [Fact]
    public async Task Logout_WithFrontChannelIframes_RendersLogoutViewWithScopedFramePolicy()
    {
        SessionId sessionId = this.SignInForLogout();
        string[] urls = ["https://client1.com/logout", "https://client2.com/logout"];
        var result = new ProcessLogoutResult(sessionId, new LogoutNotificationResult(1, 0, []), urls);
        this._processLogoutUseCase.ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)result);

        this._controller.HttpContext.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; frame-src 'none'; object-src 'none';";

        // Act
        IActionResult response = await this._controller.Logout();

        // Assert
        ViewResult view = response.ShouldBeOfType<ViewResult>();
        view.ViewName.ShouldBe("~/Authentication/Views/Logout.cshtml");
        Assert.Equal(urls, Assert.IsAssignableFrom<IReadOnlyList<string>>(view.ViewData["FrontChannelLogoutFrames"]));
        this._controller.HttpContext.Response.Headers["Content-Security-Policy"].ToString()
            .ShouldContain("frame-src 'self' https://client1.com https://client2.com");
        this._controller.HttpContext.Response.Headers["Content-Security-Policy"].ToString()
            .ShouldContain("object-src 'none'");
        this._controller.HttpContext.Response.Headers["Content-Security-Policy"].ToString()
            .ShouldNotContain("frame-src 'none'");
        
        // Verify session cookie was deleted
        this._controller.HttpContext.Response.Headers.ShouldContain(h => h.Key == "Set-Cookie");
    }

    [Theory]
    [InlineData("s1", false, "https://example.com/logout?state=s1")]
    [InlineData(null, false, "https://example.com/logout")]
    [InlineData(null, true, "https://example.com/logout")]
    public async Task Logout_WithoutFrames_RedirectsEvenWhenSomeNotificationsFail(string? state, bool partialFailure, string expected)
    {
        SessionId sessionId = this.SignInForLogout();
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest
        {
            PostLogoutRedirectUri = "https://example.com/logout",
            State = state
        });
        LogoutNotificationResult notifications = partialFailure
            ? new LogoutNotificationResult(1, 1, ["failed-client"])
            : new LogoutNotificationResult(2, 0, []);
        this._processLogoutUseCase.ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)new ProcessLogoutResult(sessionId, notifications, []));

        RedirectResult redirect = (await this._controller.Logout()).ShouldBeOfType<RedirectResult>();
        redirect.Url.ShouldBe(expected);
        await this._processLogoutUseCase.Received(1).ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Logout_WithoutRedirectOrFrames_ReturnsSuccessfulLogout()
    {
        SessionId sessionId = this.SignInForLogout();
        this._processLogoutUseCase.ExecuteAsync(sessionId, null, "operator", Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)new ProcessLogoutResult(sessionId, new LogoutNotificationResult(0, 0, []), []));

        OkObjectResult result = (await this._controller.Logout()).ShouldBeOfType<OkObjectResult>();
        LogoutResponse response = result.Value.ShouldBeOfType<LogoutResponse>();
        response.Success.ShouldBeTrue();
        response.Message.ShouldBe("Logout successful");
        response.FrontChannelLogoutFrames.ShouldBeEmpty();
    }

    [Fact]
    public async Task AdminLogout_ShouldReturnNotFound_WhenSessionMissing()
    {
        // Arrange
        this._processLogoutUseCase.ExecuteAsync(Arg.Any<SessionId>(), Arg.Is<string?>(value => value == null), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)DomainError.NotFound("Session.NotFound", "Missing"));

        // Act
        IActionResult result = await this._controller.AdminLogout(Guid.NewGuid(), CancellationToken.None);

        // Assert
        result.ShouldBeOfType<NotFoundObjectResult>();
    }

    [Fact]
    public async Task AdminLogout_ShouldReturnOk_WhenSuccess()
    {
        // Arrange
        var sessionId = SessionId.Create();
        var logoutResult = new ProcessLogoutResult(
            sessionId,
            new LogoutNotificationResult(0, 0, []),
            []);

        this._processLogoutUseCase.ExecuteAsync(Arg.Any<SessionId>(), Arg.Is<string?>(value => value == null), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((Result<ProcessLogoutResult>)logoutResult);

        // Act
        IActionResult result = await this._controller.AdminLogout(sessionId.Value, CancellationToken.None);

        // Assert
        OkObjectResult ok = result.ShouldBeOfType<OkObjectResult>();
        LogoutResponse response = ok.Value.ShouldBeOfType<LogoutResponse>();
        response.Success.ShouldBeTrue();
        response.Message.ShouldBe("Session terminated");
    }
}
