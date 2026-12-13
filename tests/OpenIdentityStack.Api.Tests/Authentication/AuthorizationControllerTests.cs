using System.Collections.Immutable;
using System.Globalization;
using System.Security.Claims;
using OpenIdentityStack.Testing;
using System.Text.Json;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Authentication;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups.Queries;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Sessions.Commands;
using OpenIdentityStack.Application.Sessions.Queries;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Users;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

using SharedKernel;
namespace OpenIdentityStack.Api.Tests.Authentication;

public class AuthorizationControllerTests : IDisposable
{
    public void Dispose() => this._controller.Dispose();
    private const string AcrClaim = "acr";
    private const string SupportedAcrValue = "1";
    private const string RequestedUserInfoClaim = "requested_userinfo_claim";
    private const string UpdatedAtClaim = "updated_at";

    private readonly IOpenIddictApplicationManager _applicationManager;
    private readonly IOpenIddictAuthorizationManager _authorizationManager;
    private readonly IConsentApprovalTransactionRunner _consentApprovalTransactionRunner;
    private readonly IOpenIddictScopeManager _scopeManager;
    private readonly IGetUserQueryHandler _userRepository;
    private readonly ITokenPermissionSnapshot tokenPermissionSnapshot;
    private readonly IGetGroupClaimsForUserQueryHandler _getGroupClaimsForUserQueryHandler;
    private readonly IAddClientSessionUseCase _addClientSessionUseCase;
    private readonly IValidateSessionQueryHandler _validateSessionQueryHandler;
    private readonly IOpenIddictRequestService _requestService;
    private readonly ICredentialSessionValidator _credentialSessionValidator;
    private readonly IAntiforgery _antiforgery;
    private readonly AuthorizationController _controller;
    private readonly AdministrativeMfaPolicy productionMfa = AdministrativeMfaTestPolicy.Create("Production");
    private readonly IAuditLog audit = Substitute.For<IAuditLog>();
    private readonly IResourcePermissionService resourcePermissions = Substitute.For<IResourcePermissionService>();

    public AuthorizationControllerTests()
    {
        this._applicationManager = Substitute.For<IOpenIddictApplicationManager>();
        this._authorizationManager = Substitute.For<IOpenIddictAuthorizationManager>();
        this._consentApprovalTransactionRunner = Substitute.For<IConsentApprovalTransactionRunner>();
        this._consentApprovalTransactionRunner.ExecuteAsync(
                Arg.Any<Func<CancellationToken, Task<string>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<Func<CancellationToken, Task<string>>>()(call.Arg<CancellationToken>()));
        this._scopeManager = Substitute.For<IOpenIddictScopeManager>();
        this._userRepository = Substitute.For<IGetUserQueryHandler>();
        this.tokenPermissionSnapshot = Substitute.For<ITokenPermissionSnapshot>();
        this._getGroupClaimsForUserQueryHandler = Substitute.For<IGetGroupClaimsForUserQueryHandler>();
        this._addClientSessionUseCase = Substitute.For<IAddClientSessionUseCase>();
        this._addClientSessionUseCase.ExecuteAsync(Arg.Any<AddClientSessionCommand>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Result.Success()));
        this._validateSessionQueryHandler = Substitute.For<IValidateSessionQueryHandler>();
        this._validateSessionQueryHandler.HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(true));
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._requestService = Substitute.For<IOpenIddictRequestService>();
        this._credentialSessionValidator = Substitute.For<ICredentialSessionValidator>();
        this._antiforgery = Substitute.For<IAntiforgery>();
        IDateTimeProvider validatedUserClock = Substitute.For<IDateTimeProvider>();
        validatedUserClock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User validatedUser = User.CreateLocal("john@example.com", "John Doe", "fixture-hash", validatedUserClock).Value;
        this._credentialSessionValidator.ValidateAsync(Arg.Any<UserId>(), Arg.Any<SessionId>(), Arg.Any<CancellationToken>())
            .Returns(validatedUser);

        this._controller = new AuthorizationController(
            this._applicationManager,
            this._authorizationManager,
            this._consentApprovalTransactionRunner,
            this._scopeManager,
            this._userRepository,
            this.tokenPermissionSnapshot,
            this._getGroupClaimsForUserQueryHandler,
            this._addClientSessionUseCase,
            this._validateSessionQueryHandler,
            this._requestService,
            this.audit,
            this._credentialSessionValidator,
            this._antiforgery,
            new EphemeralDataProtectionProvider(),
            this.productionMfa,
            resourcePermissionService: this.resourcePermissions);
        this.resourcePermissions.ProjectAsync(Arg.Any<ResourceTokenRequest>(), Arg.Any<CancellationToken>())
            .Returns((Result<ResourceTokenProjection>)new ResourceTokenProjection([], [], new Dictionary<Guid, long>()));

        var httpContext = new DefaultHttpContext();
        this._controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        this.SetupMockServices(null, authSuccess: false);
    }

    private void SetupMockServices(
        ClaimsPrincipal? principal = null,
        bool authSuccess = true,
        AuthenticationProperties? properties = null,
        bool addSession = true)
    {
        if (principal is not null && addSession && principal.Identity is ClaimsIdentity identity
            && !principal.HasClaim(claim => claim.Type is "sid" or "session_id"))
        {
            identity.AddClaim(new Claim("sid", Guid.NewGuid().ToString()));
        }
        if (principal is not null && addSession && principal.Identity is ClaimsIdentity subjectIdentity)
        {
            Claim? subject = subjectIdentity.FindFirst(OpenIddictConstants.Claims.Subject)
                ?? subjectIdentity.FindFirst(ClaimTypes.NameIdentifier);
            if (subject is not null
                && !principal.HasClaim(claim => claim.Type == OpenIddictConstants.Claims.ClientId)
                && !Guid.TryParse(subject.Value, out _))
            {
                subjectIdentity.RemoveClaim(subject);
                subjectIdentity.AddClaim(new Claim(OpenIddictConstants.Claims.Subject, Guid.NewGuid().ToString()));
            }
        }
        IAuthenticationService authService = Substitute.For<IAuthenticationService>();
        AuthenticationTicket? ticket = principal != null
            ? new AuthenticationTicket(
                principal,
                properties ?? new AuthenticationProperties(),
                OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)
            : null;

        authService.AuthenticateAsync(Arg.Any<HttpContext>(), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)
            .Returns(authSuccess && ticket != null
                ? AuthenticateResult.Success(ticket)
                : AuthenticateResult.Fail("Auth failed"));
        authService.AuthenticateAsync(Arg.Any<HttpContext>(), "Cookies")
            .Returns(authSuccess && ticket != null
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    principal!,
                    properties ?? new AuthenticationProperties(),
                    "Cookies"))
                : AuthenticateResult.Fail("Auth failed"));

        IServiceProvider serviceProvider = Substitute.For<IServiceProvider>();
        serviceProvider.GetService(typeof(IAuthenticationService)).Returns(authService);
        ITempDataDictionaryFactory tempDataFactory = Substitute.For<ITempDataDictionaryFactory>();
        tempDataFactory.GetTempData(this._controller.HttpContext)
            .Returns(new TempDataDictionary(this._controller.HttpContext, Substitute.For<ITempDataProvider>()));
        serviceProvider.GetService(typeof(ITempDataDictionaryFactory)).Returns(tempDataFactory);
        this._controller.HttpContext.RequestServices = serviceProvider;
    }

    private static string ReturnUrl(RedirectResult redirect)
    {
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> redirectQuery =
            QueryHelpers.ParseQuery(new Uri("https://example.test" + redirect.Url).Query);
        return redirectQuery["returnUrl"].Single()!;
    }

    private static ClaimsPrincipal WithSession(ClaimsPrincipal principal)
    {
        if (!principal.HasClaim(claim => claim.Type is "sid" or "session_id"))
        {
            ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim("sid", Guid.NewGuid().ToString()));
        }
        return principal;
    }

    private User SetupPersistedTokenUser()
    {
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User user = User.CreateLocal($"token-user-{Guid.NewGuid():N}@example.test", "Token User", "fixture-hash", clock).Value;
        this._userRepository.HandleAsync(new GetUserQuery(user.Id), Arg.Any<CancellationToken>()).Returns(PersistedUser.From(user));
        return user;
    }

    [Theory]
    [InlineData("Session not found")]
    [InlineData("Session has been revoked")]
    [InlineData("Session has expired")]
    public async Task Authorize_WithUnavailablePersistedSession_DeniesSilentIssuance(string reason)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("sid", Guid.NewGuid().ToString())], "Cookies"));
        this.SetupMockServices(principal);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest { ClientId = "client", Prompt = "none" });
        this._validateSessionQueryHandler.HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(false, reason));

        ForbidResult result = (await this._controller.Authorize()).ShouldBeOfType<ForbidResult>();
        result.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error].ShouldBe("login_required");
        await this._addClientSessionUseCase.DidNotReceive().ExecuteAsync(Arg.Any<AddClientSessionCommand>(), Arg.Any<CancellationToken>());
    }

    private static bool HasTokenDestinations(Claim claim) =>
        claim.Properties.TryGetValue("destinations", out string? destinations)
        && !string.IsNullOrWhiteSpace(destinations);

    #region Authorize Tests

    [Fact]
    public async Task Authorize_ProductionAdminScopeRequiresMfaBeforeParticipation()
    {
        User user = this.SetupPersistedTokenUser();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, user.Id.Value.ToString())], "Cookies"));
        this.SetupMockServices(principal);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(
            new OpenIddictRequest { ClientId = "management-web-client", Scope = "openid ois.admin" });

        ForbidResult result = Assert.IsType<ForbidResult>(await this._controller.Authorize());

        result.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error].ShouldBe("access_denied");
        await this.audit.Received(1).LogAsync(user.Id.Value.ToString(), "Authentication.AdministrativeMfaDenied", "User",
            user.Id.Value.ToString(), "Administrative MFA requirement was not met. Flow: authorization.", Arg.Any<CancellationToken>());
        await this._addClientSessionUseCase.DidNotReceive().ExecuteAsync(
            Arg.Any<AddClientSessionCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("authorization_code")]
    [InlineData("refresh_token")]
    public async Task Exchange_ProductionRejectsLegacyDelegatedAdminCredential(string grantType)
    {
        User user = this.SetupPersistedTokenUser();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", user.Id.Value.ToString()),
            new Claim("ois_human_subject", user.Id.Value.ToString())], "token"));
        principal.SetScopes("openid", "ois.admin");
        this.SetupMockServices(principal);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(
            new OpenIddictRequest { ClientId = "management-web-client", GrantType = grantType });

        ForbidResult result = Assert.IsType<ForbidResult>(await this._controller.Exchange());
        result.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error].ShouldBe("invalid_grant");
        await this.audit.Received(1).LogAsync(user.Id.Value.ToString(), "Authentication.AdministrativeMfaDenied", "User",
            user.Id.Value.ToString(), $"Administrative MFA requirement was not met. Flow: {grantType}.", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ManagementWebCodeAndRefreshPreserveMfaAndOriginalAuthenticationEvent()
    {
        const string clientId = "management-web-client";
        var authenticationEvent = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 300);
        string originalAuthentication = authenticationEvent.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        User user = this.SetupPersistedTokenUser();
        string subject = user.Id.Value.ToString();
        string evidence = this.productionMfa.FederatedEvidence(
            AdministrativeMfaTestPolicy.ProviderId, AdministrativeMfaTestPolicy.Issuer, AdministrativeMfaTestPolicy.Acr)!;
        var cookie = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, subject),
            new Claim(AdministrativeActorContext.HumanSubjectClaim, subject),
            new Claim(AdministrativeActorContext.HumanAuthenticationClaim, originalAuthentication),
            new Claim(AdministrativeMfaPolicy.ClaimType, evidence)], "Cookies"));
        this.SetupMockServices(cookie, properties: new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow });
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest
            { ClientId = clientId, Scope = "openid profile offline_access ois.admin" });
        this.resourcePermissions.ProjectAsync(Arg.Any<ResourceTokenRequest>(), Arg.Any<CancellationToken>())
            .Returns((Result<ResourceTokenProjection>)new ResourceTokenProjection(
                [ProtectedResource.AdministrativeAudience], ["users:read"], new Dictionary<Guid, long>()));

        ClaimsPrincipal projected = Assert.IsType<SignInResult>(await this._controller.Authorize()).Principal;
        foreach (string grantType in new[] { "authorization_code", "refresh_token" })
        {
            this.SetupMockServices(projected, properties: new AuthenticationProperties { IssuedUtc = DateTimeOffset.UtcNow });
            this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest
                { ClientId = clientId, GrantType = grantType });
            projected = Assert.IsType<SignInResult>(await this._controller.Exchange()).Principal;
            projected.GetClaim(AdministrativeMfaPolicy.ClaimType).ShouldBe(evidence);
            projected.FindFirst(AdministrativeMfaPolicy.ClaimType)!.GetDestinations().ShouldBe([OpenIddictConstants.Destinations.AccessToken]);
            projected.GetClaim(AdministrativeActorContext.HumanAuthenticationClaim).ShouldBe(originalAuthentication);
        }

        // Exercise the approval that protects unrestricted grants with the refreshed credential.
        this._controller.HttpContext.User = projected;
        var actor = new AdministrativeActorContext(new HttpContextAccessor { HttpContext = this._controller.HttpContext });
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(authenticationEvent.AddMinutes(5));
        user.VerifyEmail(clock).IsSuccess.ShouldBeTrue();
        IUserRepository users = Substitute.For<IUserRepository>();
        users.GetByIdAsync(user.Id, Arg.Any<CancellationToken>()).Returns(user);
        IGetUserEffectiveRolesQueryHandler roles = Substitute.For<IGetUserEffectiveRolesQueryHandler>();
        roles.HandleAsync(user.Id, Arg.Any<CancellationToken>()).Returns(
            (Result<IReadOnlyList<RoleDto>>)new[] { new RoleDto(Guid.NewGuid(), "operator", "Operator", null, false, true, ["*"]) });
        var approval = new AdministrativeApproval(actor, users, roles, clock, Substitute.For<IAdministrativeApprovalAudit>(),
            Substitute.For<IAdministrativeAuthoritySnapshot>(), NullLogger<AdministrativeApproval>.Instance);
        (await approval.RequireAsync("Role.GrantUnrestricted", "test-role", acknowledged: true)).IsSuccess.ShouldBeTrue();
        clock.UtcNow.Returns(authenticationEvent.AddMinutes(5).AddSeconds(1));
        (await approval.RequireAsync("Role.GrantUnrestricted", "test-role", acknowledged: true))
            .Error.Code.ShouldContain("ReauthenticationRequired");
    }

    [Fact]
    public async Task Authorize_ExplicitConsentWithPromptNone_ReturnsConsentRequired()
    {
        var request = new OpenIddictRequest { ClientId = "test-client", Prompt = "none", Scope = "openid profile" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("sid", Guid.NewGuid().ToString())], "Cookies"));
        this.SetupMockServices(principal);
        object application = new();
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>()).Returns(application);
        this._applicationManager.GetConsentTypeAsync(application, Arg.Any<CancellationToken>())
            .Returns(OpenIddictConstants.ConsentTypes.Explicit);
        this._applicationManager.GetIdAsync(application, Arg.Any<CancellationToken>()).Returns("application-id");
        this._authorizationManager.CreateAsync(Arg.Any<OpenIddictAuthorizationDescriptor>(), Arg.Any<CancellationToken>())
            .Returns(new object());
        this._authorizationManager.GetIdAsync(Arg.Any<object>(), Arg.Any<CancellationToken>()).Returns("authorization-id");

        ForbidResult result = Assert.IsType<ForbidResult>(await this._controller.Authorize());
        Assert.Equal(OpenIddictConstants.Errors.ConsentRequired,
            result.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
        await this._addClientSessionUseCase.DidNotReceive().ExecuteAsync(
            Arg.Any<AddClientSessionCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Authorize_ExplicitConsentWithoutDecision_ShowsConsentPrompt()
    {
        var request = new OpenIddictRequest { ClientId = "test-client", Scope = "openid profile" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("sid", Guid.NewGuid().ToString())], "Cookies"));
        this.SetupMockServices(principal);
        object application = new();
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>()).Returns(application);
        this._applicationManager.GetConsentTypeAsync(application, Arg.Any<CancellationToken>())
            .Returns(OpenIddictConstants.ConsentTypes.Explicit);

        ViewResult result = Assert.IsType<ViewResult>(await this._controller.Authorize());
        Assert.Equal("~/Authentication/Views/Consent.cshtml", result.ViewName);
        await this._addClientSessionUseCase.DidNotReceive().ExecuteAsync(
            Arg.Any<AddClientSessionCommand>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("approve", typeof(SignInResult), null)]
    [InlineData("deny", typeof(ForbidResult), OpenIddictConstants.Errors.AccessDenied)]
    public async Task Authorize_ExplicitConsentDecision_RequiresBoundTicket(
        string action, Type expectedResult, string? error)
    {
        var request = new OpenIddictRequest { ClientId = "test-client", Scope = "openid profile" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("sid", Guid.NewGuid().ToString())], "Cookies"));
        this.SetupMockServices(principal);
        object application = new();
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>()).Returns(application);
        this._applicationManager.GetConsentTypeAsync(application, Arg.Any<CancellationToken>())
            .Returns(OpenIddictConstants.ConsentTypes.Explicit);
        this._applicationManager.GetIdAsync(application, Arg.Any<CancellationToken>()).Returns("application-id");
        this._authorizationManager.CreateAsync(Arg.Any<OpenIddictAuthorizationDescriptor>(), Arg.Any<CancellationToken>())
            .Returns(new object());
        this._authorizationManager.GetIdAsync(Arg.Any<object>(), Arg.Any<CancellationToken>()).Returns("authorization-id");

        ViewResult prompt = Assert.IsType<ViewResult>(await this._controller.Authorize());
        ConsentViewModel model = Assert.IsType<ConsentViewModel>(prompt.Model);
        this._controller.Request.Method = "POST";
        this._controller.Request.ContentType = "application/x-www-form-urlencoded";
        this._controller.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["consent_action"] = action,
            ["consent_ticket"] = model.Ticket
        });

        IActionResult decision = await this._controller.Authorize();
        Assert.IsType(expectedResult, decision);
        if (error is not null)
        {
            Assert.Equal(error, Assert.IsType<ForbidResult>(decision).Properties!
                .Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
        }
    }

    [Fact]
    public async Task Authorize_ExplicitConsentTicketForDifferentScopes_DeniesAuthorization()
    {
        var request = new OpenIddictRequest { ClientId = "test-client", Scope = "openid" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("sid", Guid.NewGuid().ToString())], "Cookies"));
        this.SetupMockServices(principal);
        object application = new();
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>()).Returns(application);
        this._applicationManager.GetConsentTypeAsync(application, Arg.Any<CancellationToken>())
            .Returns(OpenIddictConstants.ConsentTypes.Explicit);

        ViewResult prompt = Assert.IsType<ViewResult>(await this._controller.Authorize());
        string ticket = Assert.IsType<ConsentViewModel>(prompt.Model).Ticket;
        this._controller.Request.Method = "POST";
        this._controller.Request.ContentType = "application/x-www-form-urlencoded";
        this._controller.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["consent_action"] = "approve", ["consent_ticket"] = ticket
        });
        request.Scope = "openid profile";

        ForbidResult result = Assert.IsType<ForbidResult>(await this._controller.Authorize());
        Assert.Equal(OpenIddictConstants.Errors.AccessDenied,
            result.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
    }

    [Theory]
    [InlineData("authorization", false, "access_denied")]
    [InlineData("authorization", true, "invalid_target")]
    [InlineData("authorization_code", false, "invalid_grant")]
    [InlineData("authorization_code", true, "invalid_target")]
    [InlineData("refresh_token", false, "invalid_grant")]
    [InlineData("refresh_token", true, "invalid_target")]
    public async Task ResourceDenial_UsesEndpointSpecificProtocolError(string flow, bool unknownResource, string expectedError)
    {
        string subject = Guid.NewGuid().ToString();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, subject),
            new Claim(OpenIddictConstants.Claims.Subject, subject)], "Cookies"));
        this.SetupMockServices(WithSession(principal));
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest { ClientId = "browser-client", GrantType = flow });
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this.resourcePermissions.ProjectAsync(Arg.Any<ResourceTokenRequest>(), Arg.Any<CancellationToken>())
            .Returns((Result<ResourceTokenProjection>)(unknownResource
                ? Domain.Resources.ResourceAccessErrors.UnknownResource : Domain.Resources.ResourceAccessErrors.NotGranted));

        IActionResult result = flow == "authorization" ? await this._controller.Authorize() : await this._controller.Exchange();

        result.ShouldBeOfType<ForbidResult>().Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error].ShouldBe(expectedError);
    }

    [Theory]
    [InlineData("authorization")]
    [InlineData("authorization_code")]
    [InlineData("refresh_token")]
    public async Task ExistingCredentials_ForLocallyDisabledUser_CannotIssueTokens(string flow)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        DbContextOptions<OpenIdentityStackDbContext> options = new DbContextOptionsBuilder<OpenIdentityStackDbContext>().UseSqlite(connection).Options;
        await using var db = new OpenIdentityStackDbContext(options);
        await db.Database.EnsureCreatedAsync();
        IDateTimeProvider auditClock = Substitute.For<IDateTimeProvider>();
        auditClock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var durableAudit = new AuditLogService(NullLogger<AuditLogService>.Instance, db, auditClock);
        this.audit.LogAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => durableAudit.LogAsync(call.ArgAt<string>(0), call.ArgAt<string>(1), call.ArgAt<string>(2), call.ArgAt<string>(3), call.ArgAt<string?>(4), call.ArgAt<CancellationToken>(5)));
        User user = User.CreateFederated("disabled@example.com", "Disabled", Domain.Federation.UpstreamProviderId.Create(), "provider", "subject").Value;
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        user.Disable("Local administrative decision", clock).IsSuccess.ShouldBeTrue();
        this._userRepository.HandleAsync(new GetUserQuery(user.Id), Arg.Any<CancellationToken>()).Returns(PersistedUser.From(user));
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>()).Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>()).Returns(AsyncEnumerable.Empty<string>());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, user.Id.Value.ToString()),
            new Claim(OpenIddictConstants.Claims.Subject, user.Id.Value.ToString())], "Cookies"));
        this.SetupMockServices(WithSession(principal));
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest { ClientId = "test-client", GrantType = flow });

        IActionResult result = flow == "authorization" ? await this._controller.Authorize() : await this._controller.Exchange();

        ForbidResult denied = result.ShouldBeOfType<ForbidResult>();
        denied.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription].ShouldBe("The credentials are no longer valid.");
        await this.audit.Received(1).LogAsync(user.Id.Value.ToString(), "Authentication.DisabledAccountDenied", "User", user.Id.Value.ToString(),
            $"Local account is disabled. Flow: {flow}.", Arg.Any<CancellationToken>());
        await using var read = new OpenIdentityStackDbContext(options);
        AuditLogEntry entry = await read.AuditLogEntries.SingleAsync();
        entry.UserId.ShouldBe(user.Id.Value.ToString());
        entry.EntityId.ShouldBe(user.Id.Value.ToString());
        entry.Action.ShouldBe("Authentication.DisabledAccountDenied");
        entry.Details.ShouldBe($"Local account is disabled. Flow: {flow}.");
    }

    [Fact]
    public async Task Authorize_WhenRequestIsNull_ThrowsInvalidOperationException()
    {
        // Arrange
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns((OpenIddictRequest?)null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => this._controller.Authorize());
    }

    [Fact]
    public async Task Authorize_WhenUserNotAuthenticated_RedirectsToLogin()
    {
        // Arrange
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // User not authenticated (default)
        this._controller.HttpContext.Request.Path = "/connect/authorize";
        this._controller.HttpContext.Request.QueryString = new QueryString("?client_id=test-client");

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Contains("/Account/Login", redirect.Url);
        Assert.Contains("returnUrl=", redirect.Url);
    }

    [Fact]
    public async Task Authorize_WithPromptNoneAndNoAuthenticatedUser_ReturnsLoginRequired()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Prompt = "none"
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.Equal(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, Assert.Single(forbid.AuthenticationSchemes));
        Assert.Equal(
            OpenIddictConstants.Errors.LoginRequired,
            forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
    }

    [Fact]
    public async Task Authorize_WhenPromptLoginRequested_ConsumesFreshLoginParametersInReturnUrl()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Prompt = "login",
            MaxAge = 0
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) },
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));
        this._controller.HttpContext.Request.Path = "/connect/authorize";
        this._controller.HttpContext.Request.QueryString = new QueryString(
            "?client_id=test-client&prompt=login&max_age=0&scope=openid&state=abc");

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> redirectQuery =
            QueryHelpers.ParseQuery(new Uri("https://example.test" + redirect.Url).Query);
        string returnUrl = redirectQuery["returnUrl"].Single()!;
        Assert.Contains("client_id=test-client", returnUrl);
        Assert.Contains("scope=openid", returnUrl);
        Assert.DoesNotContain("prompt=login", returnUrl);
        Assert.DoesNotContain("max_age=0", returnUrl);
        Assert.Contains("fresh=true", redirect.Url);
    }

    [Fact]
    public async Task Authorize_WhenMaxAgeHasElapsed_ConsumesMaxAgeBeforeFreshLogin()
    {
        // Arrange – auth_time is whole seconds, so a login one second ago already exceeds max_age=1
        long expiredAuthTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 2;
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            MaxAge = 1
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(OpenIddictConstants.Claims.AuthenticationTime, expiredAuthTime.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
            ],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));
        this._controller.HttpContext.Request.Path = "/connect/authorize";
        this._controller.HttpContext.Request.QueryString = new QueryString(
            "?client_id=test-client&max_age=1&scope=openid&state=max-age-state");

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        string returnUrl = ReturnUrl(redirect);
        Assert.Contains("client_id=test-client", returnUrl);
        Assert.Contains("state=max-age-state", returnUrl);
        Assert.DoesNotContain("max_age", returnUrl);
        Assert.Contains("fresh=true", redirect.Url);
    }

    [Fact]
    public async Task Authorize_WhenRecentAuthenticationSatisfiesMaxAge_DoesNotForceLogin()
    {
        // Arrange
        long authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            MaxAge = 1
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Name, "Test User"),
                new Claim(OpenIddictConstants.Claims.AuthenticationTime, authTime.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
            ],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        Assert.IsType<SignInResult>(result);
    }

    [Fact]
    public async Task Authorize_WhenInvalidSessionForcesFreshLogin_ConsumesMaxAge()
    {
        // Arrange – the session is younger than max_age, but it cannot be used, so login is still fresh
        long authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim("sid", Guid.NewGuid().ToString()),
                new Claim(OpenIddictConstants.Claims.AuthenticationTime, authTime.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
            ],
            "Cookies"));
        this.SetupMockServices(principal);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest
        {
            ClientId = "test-client",
            MaxAge = 1
        });
        this._validateSessionQueryHandler.HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(false, "Session has been revoked"));
        this._controller.HttpContext.Request.Path = "/connect/authorize";
        this._controller.HttpContext.Request.QueryString = new QueryString(
            "?client_id=test-client&max_age=1&scope=openid&state=revoked-session");

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        string returnUrl = ReturnUrl(redirect);
        Assert.Contains("state=revoked-session", returnUrl);
        Assert.DoesNotContain("max_age", returnUrl);
        Assert.Contains("fresh=true", redirect.Url);
    }

    [Fact]
    public async Task Authorize_WithExpiredMaxAgeAndPromptNone_ReturnsLoginRequired()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Prompt = "none",
            MaxAge = 1
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        long expiredAuthTime = DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                new Claim(OpenIddictConstants.Claims.AuthenticationTime, expiredAuthTime.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
            },
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.Equal(
            OpenIddictConstants.Errors.LoginRequired,
            forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
    }

    [Fact]
    public async Task Authorize_WhenUserAuthenticated_ReturnsSignIn()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var sessionId = SessionId.Create();
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "Test User"),
            new Claim(ClaimTypes.Email, "test@example.com"),
            new Claim("session_id", sessionId.Value.ToString())
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        // Setup role and group claims handlers to return empty results
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());

        // Setup scope manager to return empty resources
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
    }

    [Fact]
    public async Task Authorize_WhenSubjectClaimMissing_ThrowsInvalidOperationException()
    {
        // Arrange
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[] { new Claim(ClaimTypes.Name, "Test User") };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => this._controller.Authorize());
    }

    [Fact]
    public async Task Authorize_AddsClientSession_WhenClientIdPresent()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var sessionId = SessionId.Create();
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("session_id", sessionId.Value.ToString())
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        await this._controller.Authorize();

        // Assert
        await this._addClientSessionUseCase.Received(1).ExecuteAsync(
            Arg.Is<AddClientSessionCommand>(c => c!.SessionId == sessionId && c.ClientId == "test-client"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Authorize_DoesNotExposeLegacySessionClaimInTokenDestinations()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var sessionId = SessionId.Create();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("session_id", sessionId.Value.ToString())
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim legacySessionClaim = signIn.Principal!.Claims.Single(c => c.Type == "session_id");
        Assert.False(HasTokenDestinations(legacySessionClaim));
    }

    [Fact]
    public async Task Authorize_AddsRoleClaims_WhenUserHasRoles()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

#pragma warning disable CA1861
        var roleDto = new RoleDto(RoleId.Create().Value, "Admin", "Admin", "Administrator role", true, true, (IReadOnlyList<string>)new[] { "read", "write" });
        this.ReturnEffectiveRoles(roleDto);
#pragma warning restore CA1861
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.Contains(signIn.Principal!.Claims, c => c.Type == OpenIddictConstants.Claims.Role && c.Value == "Admin");
    }

    [Fact]
    public async Task Authorize_DoesNotEmitPlatformRolePermissionsWithoutResourceGrant()
    {
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        var roleDto = new RoleDto(
            RoleId.Create().Value,
            "User Admin",
            "User Admin",
            "User administration",
            IsSystemRole: false,
            IsActive: true,
            Permissions: [Permissions.Users.All]);
        this.ReturnEffectiveRoles(roleDto);
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        IActionResult result = await this._controller.Authorize();

        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        IReadOnlyList<string> permissionClaims = signIn.Principal!.FindAll("permission").Select(claim => claim.Value).ToList();
        permissionClaims.ShouldBeEmpty();
    }

    [Fact]
    public async Task Authorize_DoesNotEmitDynamicRolePermissionsWithoutResourceGrant()
    {
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "orders-api" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        var roleDto = new RoleDto(
            RoleId.Create().Value,
            "Order Reader",
            "Order Reader",
            "Order permissions",
            IsSystemRole: false,
            IsActive: true,
            Permissions: ["orders-api:order:read"]);
        this.ReturnEffectiveRoles(roleDto);
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        IActionResult result = await this._controller.Authorize();

        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        IReadOnlyList<string> permissionClaims = signIn.Principal!.FindAll("permission").Select(claim => claim.Value).ToList();
        permissionClaims.ShouldBeEmpty();
    }

    [Fact]
    public async Task Authorize_DoesNotExpandDynamicWildcardOutsideGrantedResource()
    {
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "orders-api" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        var roleDto = new RoleDto(
            RoleId.Create().Value,
            "Order Admin",
            "Order Admin",
            "Order permissions",
            IsSystemRole: false,
            IsActive: true,
            Permissions: ["orders-api:order:*"]);
        this.ReturnEffectiveRoles(roleDto);
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        IActionResult result = await this._controller.Authorize();

        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        IReadOnlyList<string> permissionClaims = signIn.Principal!.FindAll("permission").Select(claim => claim.Value).ToList();
        permissionClaims.ShouldBeEmpty();
        permissionClaims.ShouldNotContain("orders-api:order:*");
    }

    [Fact]
    public async Task Authorize_DoesNotExpandUnrequestedDynamicWildcard()
    {
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "orders-api" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            "Cookies"));
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        var roleDto = new RoleDto(
            RoleId.Create().Value,
            "Order Admin",
            "Order Admin",
            "Order permissions",
            IsSystemRole: false,
            IsActive: true,
            Permissions: ["orders-api:order:*"]);
        this.ReturnEffectiveRoles(roleDto);
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        SignInResult result = Assert.IsType<SignInResult>(await this._controller.Authorize());
        result.Principal!.FindAll("permission").ShouldBeEmpty();
    }

    [Fact]
    public async Task Authorize_AddsGroupClaimDestinations_WhenTokenTargetBoth()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest { ClientId = "test-client" };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(WithSession(principal));

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)new[]
            {
                new GroupClaimDto("department", "engineering", TokenTarget.Both)
            });
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim claim = signIn.Principal!.Claims.Single(c => c.Type == "department" && c.Value == "engineering");
        Assert.True(claim.Properties.TryGetValue("destinations", out string? destinations));
        Assert.Equal("access_token id_token", destinations);
    }

    #endregion

    #region Exchange Tests

    [Fact]
    public async Task Exchange_RefreshToken_ReprojectsCurrentResourceAuthorityWithinOriginalTokenCeiling()
    {
        var request = new OpenIddictRequest { ClientId = "browser-client", GrantType = OpenIddictConstants.GrantTypes.RefreshToken };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        User tokenUser = this.SetupPersistedTokenUser();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", tokenUser.Id.Value.ToString()),
            new Claim("permission", "orders:invoice:read"),
            new Claim("permission", "orders:invoice:write"),
            new Claim("permissions", "*"),
            new Claim("client_id", "old-client")
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        principal.SetScopes("orders");
        principal.SetResources("https://orders.example.com");
        this.SetupMockServices(principal);
        this.resourcePermissions.ProjectAsync(Arg.Any<ResourceTokenRequest>(), Arg.Any<CancellationToken>()).Returns(
            (Result<ResourceTokenProjection>)new ResourceTokenProjection(["https://orders.example.com"], ["orders:invoice:read"], new Dictionary<Guid, long>()));

        SignInResult result = Assert.IsType<SignInResult>(await this._controller.Exchange());

        result.Principal!.FindAll("permission").Select(static claim => claim.Value).ShouldBe(["orders:invoice:read"]);
        result.Principal.FindAll("permissions").ShouldBeEmpty();
        result.Principal.GetClaim("client_id").ShouldBe("browser-client");
        result.Principal.GetClaim(ResourceTokenActorTypes.ClaimType).ShouldBe(ResourceTokenActorTypes.User);
        await this.resourcePermissions.Received().ProjectAsync(Arg.Is<ResourceTokenRequest>(input => input.ClientId == "browser-client"
            && input.OriginalPermissions!.Count == 2 && input.OriginalPermissions.Contains("orders:invoice:write")
            && input.OriginalAudiences!.Count == 1 && input.OriginalAudiences[0] == "https://orders.example.com"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Exchange_WhenRequestIsNull_ThrowsInvalidOperationException()
    {
        // Arrange
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns((OpenIddictRequest?)null);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => this._controller.Exchange());
    }

    [Fact]
    public async Task Exchange_ClientCredentials_ReturnsSignIn()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.ClientCredentials,
            Scope = "api"
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        object application = new object(); // Mock application object
#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(application));
        this._applicationManager.GetClientIdAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>("test-client"));
        this._applicationManager.GetDisplayNameAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>("Test Client"));
#pragma warning restore CA2012

        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.Contains(signIn.Principal!.Claims, c => c.Type == OpenIddictConstants.Claims.Subject && c.Value == "test-client");
        signIn.Principal.GetClaim(ResourceTokenActorTypes.ClaimType).ShouldBe(ResourceTokenActorTypes.Application);
    }

    [Fact]
    public async Task Exchange_ClientCredentials_WithApiScope_DoesNotManufactureAdminPermission()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.ClientCredentials,
            Scope = "api"
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        object application = new object();
#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(application));
        this._applicationManager.GetClientIdAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>("test-client"));
        this._applicationManager.GetDisplayNameAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>("Test Client"));
#pragma warning restore CA2012

        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.DoesNotContain(signIn.Principal!.Claims, c => c.Type == "permission" || c.Type == "role");
    }

    [Fact]
    public async Task Exchange_ClientCredentials_WithoutDisplayName_OmitsNameClaim()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.ClientCredentials
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        object application = new object();
#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(application));
        this._applicationManager.GetClientIdAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>("test-client"));
        this._applicationManager.GetDisplayNameAsync(application, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<string?>((string?)null));
#pragma warning restore CA2012

        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.DoesNotContain(signIn.Principal!.Claims, c => c.Type == OpenIddictConstants.Claims.Name);
    }

    [Fact]
    public async Task Exchange_ClientCredentials_WhenApplicationMissing_ThrowsInvalidOperationException()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.ClientCredentials
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync("test-client", Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(result: null));
#pragma warning restore CA2012

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => this._controller.Exchange());
    }

    [Fact]
    public async Task Exchange_AuthorizationCode_WhenAuthFails_ReturnsForbid()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.AuthorizationCode
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        this.SetupMockServices(null, authSuccess: false);

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.Contains(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, forbid.AuthenticationSchemes);
    }

    [Fact]
    public async Task Exchange_AuthorizationCode_WhenAuthSucceeds_ReturnsSignIn()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.AuthorizationCode
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        User tokenUser = this.SetupPersistedTokenUser();

        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, tokenUser.Id.Value.ToString()) };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        signIn.Principal!.GetClaim(ResourceTokenActorTypes.ClaimType).ShouldBe(ResourceTokenActorTypes.User);
    }

    [Fact]
    public async Task Authorize_WhenOnlyCookieIssuedUtcIsPresent_DoesNotManufactureAuthenticationTime()
    {
        // Arrange
        var userId = Guid.NewGuid();
        long authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(
            WithSession(principal),
            properties: new AuthenticationProperties
            {
                IssuedUtc = DateTimeOffset.FromUnixTimeSeconds(authTime)
            });

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.DoesNotContain(signIn.Principal!.Claims, claim => claim.Type == OpenIddictConstants.Claims.AuthenticationTime);
    }

    [Fact]
    public async Task Authorize_PersistsRequestedUserInfoClaims_ForAccessTokenProcessing()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        request[OpenIddictConstants.Parameters.Claims] = JsonElement.Parse("""
            {
              "userinfo": {
                "name": { "essential": true }
              }
            }
            """);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "John Doe")
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(principal);

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim requestedClaim = signIn.Principal!.Claims.Single(claim =>
            claim.Type == RequestedUserInfoClaim && claim.Value == OpenIddictConstants.Claims.Name);
        requestedClaim.GetDestinations().ShouldBe([OpenIddictConstants.Destinations.AccessToken]);
    }

    [Fact]
    public async Task Authorize_DoesNotExposeProfileOrEmailClaimsInAccessToken_WithoutScopeOrClaimsRequest()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(OpenIddictConstants.Claims.GivenName, "John"),
            new Claim(ClaimTypes.Email, "john@example.com")
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(principal);

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim givenNameClaim = signIn.Principal!.Claims.Single(claim => claim.Type == OpenIddictConstants.Claims.GivenName);
        Claim emailClaim = signIn.Principal.Claims.Single(claim => claim.Type == OpenIddictConstants.Claims.Email);
        Assert.Empty(givenNameClaim.GetDestinations());
        Assert.Empty(emailClaim.GetDestinations());
    }

    [Fact]
    public async Task Authorize_ExposesRequestedProfileOrEmailClaimsInAccessToken_WithoutScope()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        request[OpenIddictConstants.Parameters.Claims] = JsonElement.Parse("""
            {
              "userinfo": {
                "given_name": { "essential": true },
                "email": { "essential": true }
              }
            }
            """);
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(OpenIddictConstants.Claims.GivenName, "John"),
            new Claim(ClaimTypes.Email, "john@example.com")
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(principal);

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim givenNameClaim = signIn.Principal!.Claims.Single(claim => claim.Type == OpenIddictConstants.Claims.GivenName);
        Claim emailClaim = signIn.Principal.Claims.Single(claim => claim.Type == OpenIddictConstants.Claims.Email);
        givenNameClaim.GetDestinations().ShouldBe([OpenIddictConstants.Destinations.AccessToken]);
        emailClaim.GetDestinations().ShouldBe([OpenIddictConstants.Destinations.AccessToken]);
    }

    [Fact]
    public async Task Authorize_AddsPersistedProfileClaims_ForProfileScope()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = $"{OpenIddictConstants.Scopes.OpenId} {OpenIddictConstants.Scopes.Profile}"
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        IDateTimeProvider dateTimeProvider = Substitute.For<IDateTimeProvider>();
        DateTimeOffset now = new(2026, 5, 18, 9, 0, 0, TimeSpan.Zero);
        dateTimeProvider.UtcNow.Returns(now);
        User persistedUser = User.CreateLocal(
            "john@example.com",
            "John Doe",
            "password-hash",
            dateTimeProvider,
            new UserProfileData(
                GivenName: "John",
                FamilyName: "Doe",
                PreferredUsername: "john.doe",
                Profile: "https://profiles.example.test/john.doe",
                Picture: "https://profiles.example.test/john.doe/avatar.svg",
                Website: "https://profiles.example.test/john.doe",
                Gender: "male",
                Birthdate: "1990-01-15",
                ZoneInfo: "Europe/Amsterdam",
                Locale: "en-NL")).Value;

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, persistedUser.Id.Value.ToString()),
            new Claim(ClaimTypes.Name, "John Doe")
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(principal);

        this._userRepository.HandleAsync(Arg.Any<GetUserQuery>(), Arg.Any<CancellationToken>())
            .Returns(PersistedUser.From(persistedUser));
        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.Equal("John", signIn.Principal!.GetClaim(OpenIddictConstants.Claims.GivenName));
        Assert.Equal("john.doe", signIn.Principal.GetClaim(OpenIddictConstants.Claims.PreferredUsername));
        Assert.Equal("en-NL", signIn.Principal.GetClaim(OpenIddictConstants.Claims.Locale));
        Assert.Equal(
            now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            signIn.Principal.GetClaim(UpdatedAtClaim));

        Claim givenNameClaim = signIn.Principal.Claims.Single(claim => claim.Type == OpenIddictConstants.Claims.GivenName);
        givenNameClaim.GetDestinations().ShouldBe([
            OpenIddictConstants.Destinations.AccessToken,
            OpenIddictConstants.Destinations.IdentityToken
        ]);
    }

    [Fact]
    public async Task Authorize_PersistsSupportedAcrClaim_ForIdentityTokenProcessing()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            Scope = OpenIddictConstants.Scopes.OpenId
        };
        request[OpenIddictConstants.Parameters.AcrValues] = "2 1";
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        Claim[] claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim(ClaimTypes.Name, "John Doe")
        };
        var identity = new ClaimsIdentity(claims, "Cookies");
        var principal = new ClaimsPrincipal(identity);
        this._controller.ControllerContext.HttpContext.User = WithSession(principal);
        this.SetupMockServices(principal);

        this.ReturnEffectiveRoles();
        this._getGroupClaimsForUserQueryHandler.HandleAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<IReadOnlyList<GroupClaimDto>>)Array.Empty<GroupClaimDto>());
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        // Act
        IActionResult result = await this._controller.Authorize();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Claim acrClaim = signIn.Principal!.Claims.Single(claim =>
            claim.Type == AcrClaim && claim.Value == SupportedAcrValue);
        acrClaim.GetDestinations().ShouldBe([OpenIddictConstants.Destinations.IdentityToken]);
    }

    [Fact]
    public async Task Exchange_AuthorizationCode_DoesNotAssignPublicDestinationsToInternalStateClaims()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.AuthorizationCode
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        User tokenUser = this.SetupPersistedTokenUser();

        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, tokenUser.Id.Value.ToString()),
            new Claim("session_id", Guid.NewGuid().ToString()),
            new Claim("oi_tkn_id", "token-id"),
            new Claim("oi_au_id", "authorization-id")
        };

        foreach (Claim claim in claims)
        {
            claim.Properties["destinations"] = "access_token id_token";
        }

        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);
        this._validateSessionQueryHandler.HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(true));

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        foreach (Claim claim in signIn.Principal!.Claims.Where(claim => claim.Type is "session_id" || claim.Type.StartsWith("oi_", StringComparison.Ordinal)))
        {
            Assert.Empty(claim.GetDestinations());
        }
    }

    [Fact]
    public async Task Exchange_AuthorizationCode_DoesNotInferAuthenticationTimeFromTicketRenewal()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.AuthorizationCode
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        User tokenUser = this.SetupPersistedTokenUser();

        long authTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, tokenUser.Id.Value.ToString())
        };

        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.OpenId);
        this.SetupMockServices(
            principal,
            properties: new AuthenticationProperties
            {
                IssuedUtc = DateTimeOffset.FromUnixTimeSeconds(authTime)
            });

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        SignInResult signIn = Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        Assert.DoesNotContain(signIn.Principal!.Claims, claim => claim.Type == OpenIddictConstants.Claims.AuthenticationTime);
    }

    [Theory]
    [InlineData("Revoked")]
    [InlineData("Session not found")]
    public async Task Exchange_RefreshToken_WithInvalidSession_ReturnsForbid(string reason)
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.RefreshToken
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var sessionId = SessionId.Create();
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, Guid.NewGuid().ToString()), new Claim("session_id", sessionId.Value.ToString()) };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        this._validateSessionQueryHandler.HandleAsync(Arg.Is<ValidateSessionQuery>(q => q!.SessionId == sessionId), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(false, reason));

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.Contains(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme, forbid.AuthenticationSchemes);
    }

    [Fact]
    public async Task Exchange_RefreshToken_WithValidSession_ReturnsSignIn()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.RefreshToken
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var sessionId = SessionId.Create();
        User tokenUser = this.SetupPersistedTokenUser();
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, tokenUser.Id.Value.ToString()), new Claim("session_id", sessionId.Value.ToString()) };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        this._validateSessionQueryHandler.HandleAsync(Arg.Is<ValidateSessionQuery>(q => q!.SessionId == sessionId), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(true));

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        Assert.IsType<Microsoft.AspNetCore.Mvc.SignInResult>(result);
        await this._credentialSessionValidator.DidNotReceive().ValidateAsync(Arg.Any<UserId>(), Arg.Any<SessionId>(), Arg.Any<CancellationToken>());
        await this._userRepository.Received(1).HandleAsync(new GetUserQuery(tokenUser.Id), Arg.Any<CancellationToken>());
        await this._validateSessionQueryHandler.Received(1).HandleAsync(
            Arg.Is<ValidateSessionQuery>(query =>
                query.SessionId == sessionId
                && query.Credential!.UserId == tokenUser.Id
                && query.Credential.SecurityVersion == tokenUser.SecurityVersion
                && query.Credential.CanAuthenticate == tokenUser.CanAuthenticate()),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Exchange_RefreshToken_CredentialRejection_ReturnsGenericInvalidGrant()
    {
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.RefreshToken
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);
        User tokenUser = this.SetupPersistedTokenUser();
        var sessionId = SessionId.Create();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, tokenUser.Id.Value.ToString()),
            new Claim("session_id", sessionId.Value.ToString())
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        this.SetupMockServices(principal);
        this._validateSessionQueryHandler.HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(false, "Session has been revoked") { CredentialRejected = true });

        ForbidResult forbid = (await this._controller.Exchange()).ShouldBeOfType<ForbidResult>();

        forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error].ShouldBe(OpenIddictConstants.Errors.InvalidGrant);
        forbid.Properties.Items[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription].ShouldBe("The credentials are no longer valid.");
        await this._credentialSessionValidator.DidNotReceive().ValidateAsync(Arg.Any<UserId>(), Arg.Any<SessionId>(), Arg.Any<CancellationToken>());
        await this._validateSessionQueryHandler.Received(1).HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Authorize_LoadedUser_ChecksTheSessionOnceWithoutReloadingTheCredential()
    {
        User user = this.SetupPersistedTokenUser();
        var sessionId = SessionId.Create();
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(new OpenIddictRequest { ClientId = "test-client" });
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.Value.ToString()),
            new Claim("sid", sessionId.Value.ToString())
        ], "Cookies"));
        this._controller.ControllerContext.HttpContext.User = principal;
        this.SetupMockServices(principal);
        this.ReturnEffectiveRoles();
        this._scopeManager.ListResourcesAsync(Arg.Any<ImmutableArray<string>>(), Arg.Any<CancellationToken>())
            .Returns(AsyncEnumerable.Empty<string>());

        (await this._controller.Authorize()).ShouldBeOfType<SignInResult>();

        await this._credentialSessionValidator.DidNotReceive().ValidateAsync(Arg.Any<UserId>(), Arg.Any<SessionId>(), Arg.Any<CancellationToken>());
        await this._userRepository.Received(1).HandleAsync(new GetUserQuery(user.Id), Arg.Any<CancellationToken>());
        await this._validateSessionQueryHandler.Received(1).HandleAsync(
            Arg.Is<ValidateSessionQuery>(query =>
                query.SessionId == sessionId
                && query.Credential!.UserId == user.Id
                && query.Credential.SecurityVersion == user.SecurityVersion
                && query.Credential.CanAuthenticate == user.CanAuthenticate()),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Exchange_RefreshToken_WithInvalidSessionWithoutReason_UsesDefaultMessage()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.RefreshToken
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        var sessionId = SessionId.Create();
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, Guid.NewGuid().ToString()), new Claim("session_id", sessionId.Value.ToString()) };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        this._validateSessionQueryHandler.HandleAsync(Arg.Is<ValidateSessionQuery>(q => q!.SessionId == sessionId), Arg.Any<CancellationToken>())
            .Returns(new ValidateSessionResult(false, null));

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.NotNull(forbid.Properties);
        Assert.Equal("Session invalid", forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription]);
    }

    [Fact]
    public async Task Exchange_RefreshToken_WithoutSessionClaim_ReturnsInvalidGrant()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = OpenIddictConstants.GrantTypes.RefreshToken
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // No session_id claim
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59") };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal, addSession: false);

        // Act
        IActionResult result = await this._controller.Exchange();

        // Assert - a user refresh token without a session is never valid.
        ForbidResult forbid = Assert.IsType<ForbidResult>(result);
        Assert.Equal(
            OpenIddictConstants.Errors.InvalidGrant,
            forbid.Properties!.Items[OpenIddictServerAspNetCoreConstants.Properties.Error]);
        await this._validateSessionQueryHandler.DidNotReceive().HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Exchange_UnsupportedGrantType_ThrowsInvalidOperationException()
    {
        // Arrange
        var request = new OpenIddictRequest
        {
            ClientId = "test-client",
            GrantType = "unsupported_grant"
        };
        this._requestService.GetRequest(Arg.Any<HttpContext>()).Returns(request);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => this._controller.Exchange());
    }

    #endregion

    #region UserInfo Tests

    [Fact]
    public async Task UserInfo_WhenAuthFails_ReturnsChallenge()
    {
        // Arrange
        this.SetupMockServices(null, authSuccess: false);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        Assert.IsType<ChallengeResult>(result);
    }

    [Fact]
    public async Task UserInfo_WhenAuthSucceeds_ReturnsOkWithSubject()
    {
        // Arrange
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59") };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal(principal.FindFirstValue(OpenIddictConstants.Claims.Subject), claims_result[OpenIddictConstants.Claims.Subject]);
    }

    [Fact]
    public async Task UserInfo_RevisionlessLegacyUserUsesPersistedVerificationEvidence()
    {
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User user = User.CreateLocal("verified@example.test", "Verified", "fixture-hash", clock).Value;
        user.VerifyEmail(clock).IsSuccess.ShouldBeTrue();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, user.Id.Value.ToString()),
            new Claim(OpenIddictConstants.Claims.ClientId, "legacy-human-client"),
            new Claim(OpenIddictConstants.Claims.Email, "stale@example.test")
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        principal.SetScopes(OpenIddictConstants.Scopes.Email);
        this._credentialSessionValidator.ValidateAsync(Arg.Any<UserId>(), Arg.Any<SessionId>(), Arg.Any<CancellationToken>()).Returns(user);
        this.SetupMockServices(principal);

        OkObjectResult result = (await this._controller.UserInfo()).ShouldBeOfType<OkObjectResult>();

        Dictionary<string, object> claims = result.Value.ShouldBeOfType<Dictionary<string, object>>();
        claims[OpenIddictConstants.Claims.Email].ShouldBe(user.Email);
        claims[OpenIddictConstants.Claims.EmailVerified].ShouldBe(true);
        await this._userRepository.DidNotReceive().HandleAsync(Arg.Any<GetUserQuery>(), Arg.Any<CancellationToken>());
        await this._validateSessionQueryHandler.DidNotReceive().HandleAsync(Arg.Any<ValidateSessionQuery>(), Arg.Any<CancellationToken>());
        await this._credentialSessionValidator.Received(1).ValidateAsync(user.Id, Arg.Any<SessionId>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserInfo_RevisionlessUntaggedApplicationWithoutUserCollisionRemainsValid(bool useGuidSubject)
    {
        string clientId = useGuidSubject ? Guid.NewGuid().ToString() : "legacy-machine-client";
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, clientId),
            new Claim(OpenIddictConstants.Claims.ClientId, clientId)
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        object application = new();
#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync(clientId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(application));
#pragma warning restore CA2012
        this.SetupMockServices(principal);

        (await this._controller.UserInfo()).ShouldBeOfType<OkObjectResult>();
        if (!useGuidSubject)
        {
            await this._userRepository.DidNotReceive()
                .HandleAsync(Arg.Any<GetUserQuery>(), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task UserInfo_RevisionlessUntaggedApplicationSubjectMatchingUserFailsClosed()
    {
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User collidingUser = User.CreateLocal("collision@example.test", "Collision", "fixture-hash", clock).Value;
        string clientId = collidingUser.Id.Value.ToString();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, clientId),
            new Claim(OpenIddictConstants.Claims.ClientId, clientId)
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        object application = new();
#pragma warning disable CA2012
        this._applicationManager.FindByClientIdAsync(clientId, Arg.Any<CancellationToken>())
            .Returns(new ValueTask<object?>(application));
#pragma warning restore CA2012
        this._userRepository.HandleAsync(new GetUserQuery(collidingUser.Id), Arg.Any<CancellationToken>()).Returns(PersistedUser.From(collidingUser));
        this.SetupMockServices(principal);

        (await this._controller.UserInfo()).ShouldBeOfType<ChallengeResult>();
        await this._userRepository.Received(1)
            .HandleAsync(new GetUserQuery(collidingUser.Id), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UserInfo_ValidApplicationSubjectIsNeverResolvedAsGuidUser()
    {
        string applicationId = Guid.NewGuid().ToString();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, applicationId),
            new Claim(OpenIddictConstants.Claims.ClientId, applicationId),
            new Claim(TokenSubjectClaims.Kind, TokenSubjectClaims.Application)
        ], OpenIddictServerAspNetCoreDefaults.AuthenticationScheme));
        this.SetupMockServices(principal);

        (await this._controller.UserInfo()).ShouldBeOfType<OkObjectResult>();
        await this._userRepository.DidNotReceive()
            .HandleAsync(Arg.Any<GetUserQuery>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("unexpected")]
    [InlineData("mismatch")]
    [InlineData("revision")]
    public async Task UserInfo_MalformedApplicationSubjectFailsClosed(string malformed)
    {
        string subject = Guid.NewGuid().ToString();
        string clientId = malformed == "mismatch" ? Guid.NewGuid().ToString() : subject;
        var claims = new List<Claim>
        {
            new(OpenIddictConstants.Claims.Subject, subject),
            new(OpenIddictConstants.Claims.ClientId, clientId),
            new(TokenSubjectClaims.Kind, malformed == "unexpected" ? "user" : TokenSubjectClaims.Application)
        };
        if (malformed == "duplicate") { claims.Add(new Claim(TokenSubjectClaims.Kind, TokenSubjectClaims.Application)); }
        if (malformed == "revision") { claims.Add(new Claim(UserCredentialClaims.Revision, Guid.Empty.ToString())); }
        this.SetupMockServices(new ClaimsPrincipal(new ClaimsIdentity(
            claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)));

        (await this._controller.UserInfo()).ShouldBeOfType<ChallengeResult>();
        await this._userRepository.DidNotReceive()
            .HandleAsync(Arg.Any<GetUserQuery>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UserInfo_IncludesNameClaim_WhenPresent()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Name, "John Doe")
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.Profile);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal("John Doe", claims_result[OpenIddictConstants.Claims.Name]);
    }

    [Fact]
    public async Task UserInfo_IncludesRequestedNameClaim_WithoutProfileScope()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Name, "John Doe"),
            new Claim(RequestedUserInfoClaim, OpenIddictConstants.Claims.Name)
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.OpenId);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal("John Doe", claims_result[OpenIddictConstants.Claims.Name]);
    }

    [Fact]
    public async Task UserInfo_IncludesExtendedProfileClaims_WhenProfileScopeGranted()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Name, "John Doe"),
            new Claim(OpenIddictConstants.Claims.GivenName, "John"),
            new Claim(OpenIddictConstants.Claims.FamilyName, "Doe"),
            new Claim(OpenIddictConstants.Claims.PreferredUsername, "john.doe"),
            new Claim(OpenIddictConstants.Claims.Profile, "https://profiles.example.test/john.doe"),
            new Claim(OpenIddictConstants.Claims.Picture, "https://profiles.example.test/john.doe/avatar.svg"),
            new Claim(OpenIddictConstants.Claims.Website, "https://profiles.example.test/john.doe"),
            new Claim(OpenIddictConstants.Claims.Gender, "male"),
            new Claim(OpenIddictConstants.Claims.Birthdate, "1990-01-15"),
            new Claim(OpenIddictConstants.Claims.Zoneinfo, "Europe/Amsterdam"),
            new Claim(OpenIddictConstants.Claims.Locale, "en-NL"),
            new Claim(UpdatedAtClaim, "1716026400", ClaimValueTypes.Integer64)
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.Profile);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal("John", claims_result[OpenIddictConstants.Claims.GivenName]);
        Assert.Equal("Doe", claims_result[OpenIddictConstants.Claims.FamilyName]);
        Assert.Equal("john.doe", claims_result[OpenIddictConstants.Claims.PreferredUsername]);
        Assert.Equal("en-NL", claims_result[OpenIddictConstants.Claims.Locale]);
        Assert.Equal(1716026400L, claims_result[UpdatedAtClaim]);
    }

    [Fact]
    public async Task UserInfo_IncludesEmailClaim_WhenPresent()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Email, "john@example.com")
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.Email);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal("john@example.com", claims_result[OpenIddictConstants.Claims.Email]);
    }

    [Fact]
    public async Task UserInfo_OmitsNameClaim_WhenNotPresent()
    {
        // Arrange
        Claim[] claims = new[] { new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59") };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.False(claims_result.ContainsKey(OpenIddictConstants.Claims.Name));
    }

    [Fact]
    public async Task UserInfo_OmitsNameClaim_WhenProfileScopeWasNotGranted()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Name, "John Doe"),
            new Claim(OpenIddictConstants.Claims.Email, "john@example.com")
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.Email);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.False(claims_result.ContainsKey(OpenIddictConstants.Claims.Name));
        Assert.Equal("john@example.com", claims_result[OpenIddictConstants.Claims.Email]);
    }

    [Fact]
    public async Task UserInfo_OmitsEmailClaims_WhenEmailScopeWasNotGranted()
    {
        // Arrange
        Claim[] claims = new[]
        {
            new Claim(OpenIddictConstants.Claims.Subject, "8584eb76-59b6-4a7b-a24e-815310862c59"),
            new Claim(OpenIddictConstants.Claims.Name, "John Doe"),
            new Claim(OpenIddictConstants.Claims.Email, "john@example.com"),
            new Claim(OpenIddictConstants.Claims.EmailVerified, "true", ClaimValueTypes.Boolean)
        };
        var identity = new ClaimsIdentity(claims, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(OpenIddictConstants.Scopes.Profile);
        this.SetupMockServices(principal);

        // Act
        IActionResult result = await this._controller.UserInfo();

        // Assert
        OkObjectResult ok = Assert.IsType<OkObjectResult>(result);
        Dictionary<string, object> claims_result = Assert.IsType<Dictionary<string, object>>(ok.Value);
        Assert.Equal("John Doe", claims_result[OpenIddictConstants.Claims.Name]);
        Assert.False(claims_result.ContainsKey(OpenIddictConstants.Claims.Email));
        Assert.False(claims_result.ContainsKey(OpenIddictConstants.Claims.EmailVerified));
    }

    private void ReturnEffectiveRoles(params RoleDto[] roles) =>
        this.tokenPermissionSnapshot.GetAsync(Arg.Any<UserId>(), Arg.Any<CancellationToken>())
            .Returns((Result<TokenPermissionSnapshotResult>)new TokenPermissionSnapshotResult(
                roles,
                roles.Where(static role => role.IsActive).SelectMany(static role => role.Permissions).ToArray()));

    #endregion
}
