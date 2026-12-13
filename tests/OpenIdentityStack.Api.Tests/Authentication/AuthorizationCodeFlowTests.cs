using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Infrastructure.Audit;

namespace OpenIdentityStack.Api.Tests.Authentication;

/// <summary>
/// Integration tests for the authorization code flow with PKCE.
/// Uses WebApplicationFactory test infrastructure.
/// 
/// NOTE: Some tests are skipped because the authorization endpoint needs proper
/// test client registration for full OIDC flow testing.
/// </summary>
[Collection("AppHost")]
public sealed class AuthorizationCodeFlowTests
{
    private readonly AppHostFixture _fixture;

    public AuthorizationCodeFlowTests(AppHostFixture fixture)
    {
        this._fixture = fixture;
    }

    #region Discovery Endpoint

    [Theory]
    [InlineData(false, "access_denied")]
    [InlineData(true, "invalid_target")]
    public async Task Authorize_ResourceDenied_RedirectsWithProtocolErrorAndOriginalState(bool unknownResource, string expectedError)
    {
        string clientId = $"resource-denied-{Guid.NewGuid():N}";
        string email = $"resource-denied-{Guid.NewGuid():N}@example.test";
        const string password = "Password123!@#";
        const string redirectUri = "https://localhost/callback";
        const string state = "resource-denial-state";
        await this._fixture.CreateTestUserAsync(email, "Resource user", password);
        await this._fixture.CreateServiceAccountAsync(clientId, "test-secret", ["openid", "ois.admin"],
            allowedGrantTypes: ["authorization_code"], redirectUris: [redirectUri]);
        await this._fixture.ExecuteDbContextAsync(async db =>
        {
            if (!await db.ProtectedResources.AnyAsync(value => value.Id == Domain.Resources.ProtectedResource.AdministrativeResourceId))
            {
                db.ProtectedResources.Add(Domain.Resources.ProtectedResource.CreateAdministrative());
            }
            Domain.Applications.Application application = await db.Applications.SingleAsync(value => value.ClientId == clientId);
            db.ClientResourceGrants.RemoveRange(await db.ClientResourceGrants.Where(value => value.ClientApplicationId == application.Id).ToListAsync());
            await db.SaveChangesAsync();
        });
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        var parameters = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri,
            ["scope"] = "openid ois.admin", ["state"] = state,
            ["code_challenge"] = GenerateCodeChallenge(GenerateCodeVerifier()), ["code_challenge_method"] = "S256"
        };
        if (unknownResource) { parameters["resource"] = "https://unknown.example.com/api"; }
        string query = await new FormUrlEncodedContent(parameters).ReadAsStringAsync();
        using HttpResponseMessage loginPage = await client.GetAsync("/Account/Login");
        using HttpResponseMessage login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password, ["RememberMe"] = "false",
            ["returnUrl"] = "/connect/authorize?" + query,
            ["__RequestVerificationToken"] = ExtractAntiForgeryToken(await loginPage.Content.ReadAsStringAsync())
        }));
        using HttpResponseMessage callback = await client.GetAsync(login.Headers.Location);

        callback.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callback.Headers.Location!.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> response = QueryHelpers.ParseQuery(callback.Headers.Location.Query);
        response["error"].Single().ShouldBe(expectedError);
        response["state"].Single().ShouldBe(state);
        response.ContainsKey("code").ShouldBeFalse();
    }

    [Fact]
    public async Task Discovery_ReturnsOpenIdConfiguration()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/.well-known/openid-configuration");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("issuer");
        content.ShouldContain("authorization_endpoint");
        content.ShouldContain("token_endpoint");
        content.ShouldContain("userinfo_endpoint");
    }

    [Fact]
    public async Task Discovery_ContainsRequiredEndpoints()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/.well-known/openid-configuration");
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();

        // Assert
        json!["issuer"].ShouldNotBeNull();
        json["authorization_endpoint"].ShouldNotBeNull();
        json["token_endpoint"].ShouldNotBeNull();
        json["jwks_uri"].ShouldNotBeNull();
    }

    [Fact]
    public async Task Discovery_ListsSupportedGrantTypes()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/.well-known/openid-configuration");
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();

        // Assert
        JsonArray? grantTypes = json!["grant_types_supported"]?.AsArray();
        grantTypes.ShouldNotBeNull();
        grantTypes.Select(g => g!.GetValue<string>()).ShouldContain("authorization_code");
        grantTypes.Select(g => g!.GetValue<string>()).ShouldContain("client_credentials");
    }

    #endregion

    #region Authorization Endpoint

    [Fact]
    public async Task ExplicitConsent_RequiresDecisionBeforeIssuingAuthorizationCode()
    {
        string clientId = $"consent-{Guid.NewGuid():N}";
        string email = $"consent-{Guid.NewGuid():N}@example.test";
        const string password = "Password123!@#";
        const string redirectUri = "https://localhost/callback";
        Guid userId = await this._fixture.CreateTestUserAsync(email, "Consent user", password);
        await this._fixture.CreateServiceAccountAsync(clientId, "test-secret", ["openid", "profile", "email"],
            allowedGrantTypes: ["authorization_code"], redirectUris: [redirectUri]);
        string codeVerifier = GenerateCodeVerifier();
        await this._fixture.ExecuteDbContextAsync(async db =>
        {
            OpenIddictEntityFrameworkCoreApplication application = await db.Set<OpenIddictEntityFrameworkCoreApplication>()
                .SingleAsync(value => value.ClientId == clientId);
            application.ConsentType = OpenIddictConstants.ConsentTypes.Explicit;
            await db.SaveChangesAsync();
        });

        string query = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri,
            ["scope"] = "openid profile", ["state"] = "consent-state",
            ["code_challenge"] = GenerateCodeChallenge(codeVerifier),
            ["code_challenge_method"] = "S256"
        }).ReadAsStringAsync();
        string authorizeUrl = "/connect/authorize?" + query;
        using HttpClient browser = this._fixture.CreateClient(allowAutoRedirect: false);
        HttpResponseMessage start = await browser.GetAsync(authorizeUrl);
        string loginPage = await browser.GetStringAsync(start.Headers.Location);
        HttpResponseMessage login = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password,
            ["returnUrl"] = QueryHelpers.ParseQuery(GetQuery(start.Headers.Location!))["returnUrl"].Single()!,
            ["__RequestVerificationToken"] = ExtractAntiForgeryToken(loginPage)
        }));

        HttpResponseMessage prompt = await browser.GetAsync(login.Headers.Location);
        prompt.StatusCode.ShouldBe(HttpStatusCode.OK);
        string consentPage = await prompt.Content.ReadAsStringAsync();
        consentPage.ShouldContain("Review access request");
        HttpResponseMessage silent = await browser.GetAsync(authorizeUrl + "&prompt=none");
        silent.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        QueryHelpers.ParseQuery(silent.Headers.Location!.Query)["error"].Single().ShouldBe("consent_required");
        string consentTicket = Regex.Match(consentPage, "name=\"consent_ticket\" value=\"([^\"]+)\"").Groups[1].Value;
        consentTicket.ShouldNotBeNullOrWhiteSpace();
        string antiforgery = ExtractAntiForgeryToken(consentPage);
        var decision = QueryHelpers.ParseQuery(query)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Single()!, StringComparer.Ordinal);
        decision["consent_ticket"] = consentTicket;
        decision["consent_action"] = "deny";
        decision["__RequestVerificationToken"] = antiforgery;

        var withoutAntiforgery = new Dictionary<string, string>(decision, StringComparer.Ordinal);
        withoutAntiforgery.Remove("__RequestVerificationToken");
        HttpResponseMessage forgedDecision = await browser.PostAsync("/connect/authorize", new FormUrlEncodedContent(withoutAntiforgery));
        forgedDecision.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        HttpResponseMessage denial = await browser.PostAsync("/connect/authorize", new FormUrlEncodedContent(decision));
        denial.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        QueryHelpers.ParseQuery(denial.Headers.Location!.Query)["error"].Single().ShouldBe("access_denied");

        HttpResponseMessage secondPrompt = await browser.GetAsync(authorizeUrl);
        secondPrompt.StatusCode.ShouldBe(HttpStatusCode.OK);
        string secondPage = await secondPrompt.Content.ReadAsStringAsync();
        decision["consent_ticket"] = Regex.Match(secondPage, "name=\"consent_ticket\" value=\"([^\"]+)\"").Groups[1].Value;
        decision["consent_action"] = "approve";
        decision["__RequestVerificationToken"] = ExtractAntiForgeryToken(secondPage);

        HttpResponseMessage approval = await browser.PostAsync("/connect/authorize", new FormUrlEncodedContent(decision));
        approval.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        approval.Headers.Location!.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);
        string authorizationCode = QueryHelpers.ParseQuery(approval.Headers.Location.Query)["code"].Single()!;
        authorizationCode.ShouldNotBeNullOrWhiteSpace();

        HttpResponseMessage previouslyApprovedSilent = await browser.GetAsync(authorizeUrl + "&prompt=none");
        previouslyApprovedSilent.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        previouslyApprovedSilent.Headers.Location!.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);
        QueryHelpers.ParseQuery(previouslyApprovedSilent.Headers.Location.Query)["code"].Single().ShouldNotBeNullOrWhiteSpace();

        HttpResponseMessage forcedConsent = await browser.GetAsync(authorizeUrl + "&prompt=consent");
        forcedConsent.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await forcedConsent.Content.ReadAsStringAsync()).ShouldContain("Review access request");

        var expandedRequest = QueryHelpers.ParseQuery(query)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Single()!, StringComparer.Ordinal);
        expandedRequest["scope"] = "openid profile email";
        string expandedQuery = await new FormUrlEncodedContent(expandedRequest).ReadAsStringAsync();
        HttpResponseMessage expandedSilent = await browser.GetAsync("/connect/authorize?" + expandedQuery + "&prompt=none");
        expandedSilent.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        QueryHelpers.ParseQuery(expandedSilent.Headers.Location!.Query)["error"].Single().ShouldBe("consent_required");

        HttpResponseMessage tokenResponse = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = "test-secret",
            ["code"] = authorizationCode,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = redirectUri
        }));
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        await this._fixture.ExecuteDbContextAsync(async db =>
        {
            OpenIddictEntityFrameworkCoreAuthorization consentAuthorization = await db.Set<OpenIddictEntityFrameworkCoreAuthorization>()
                .SingleAsync(value => value.Subject == userId.ToString());
            var userTokens = await db.Set<OpenIddictEntityFrameworkCoreToken>()
                .Where(value => value.Subject == userId.ToString())
                .Select(value => new
                {
                    value.Type,
                    AuthorizationId = EF.Property<string?>(value, "AuthorizationId")
                })
                .ToListAsync();
            string? accessTokenAuthorizationId = userTokens
                .Single(value => value.Type?.EndsWith("access_token", StringComparison.Ordinal) == true)
                .AuthorizationId;
            accessTokenAuthorizationId.ShouldBe(consentAuthorization.Id);
        });

        await this._fixture.ExecuteDbContextAsync(async db =>
        {
            List<AuditLogEntry> consentAudit = await db.Set<AuditLogEntry>()
                .Where(entry => entry.Action == "Consent.Denied" || entry.Action == "Consent.Approved")
                .ToListAsync();
            consentAudit.Count.ShouldBe(2);
            consentAudit.All(entry => entry.UserId == userId.ToString()).ShouldBeTrue();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdministrativeDisablement_BlocksExistingCookieAndOutstandingGrant(bool refresh)
    {
        string clientId = $"disablement-{Guid.NewGuid():N}";
        const string clientSecret = "test-secret-123!";
        const string redirectUri = "https://localhost/callback";
        string email = $"disablement-{Guid.NewGuid():N}@example.test";
        const string password = "Password123!@#";
        Guid userId = await this._fixture.CreateTestUserAsync(email, "Disablement User", password);
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret,
            allowedScopes: ["openid", "offline_access"],
            allowedGrantTypes: ["authorization_code", "refresh_token"], redirectUris: [redirectUri]);
        string verifier = GenerateCodeVerifier();
        string query = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["redirect_uri"] = redirectUri,
            ["scope"] = "openid offline_access", ["state"] = "disablement-state",
            ["code_challenge"] = GenerateCodeChallenge(verifier), ["code_challenge_method"] = "S256"
        }).ReadAsStringAsync();
        string authorizeUrl = "/connect/authorize?" + query;
        using HttpClient browser = this._fixture.CreateClient(allowAutoRedirect: false);
        HttpResponseMessage start = await browser.GetAsync(authorizeUrl);
        Uri loginUri = start.Headers.Location!;
        string loginPage = await browser.GetStringAsync(loginUri);
        HttpResponseMessage login = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password,
            ["returnUrl"] = QueryHelpers.ParseQuery(GetQuery(loginUri))["returnUrl"].Single()!,
            ["__RequestVerificationToken"] = ExtractAntiForgeryToken(loginPage)
        }));
        login.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        HttpResponseMessage authorization = await browser.GetAsync(login.Headers.Location);
        authorization.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string code = QueryHelpers.ParseQuery(authorization.Headers.Location!.Query)["code"].Single()!;
        var grant = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = clientId,
            ["client_secret"] = clientSecret, ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = redirectUri
        };
        if (refresh)
        {
            HttpResponseMessage tokenResponse = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(grant));
            tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
            JsonNode? tokens = await tokenResponse.Content.ReadFromJsonAsync<JsonNode>();
            grant = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = clientId, ["client_secret"] = clientSecret,
                ["refresh_token"] = tokens!["refresh_token"]!.GetValue<string>()
            };
        }

        using HttpClient administrator = await this._fixture.CreateAuthenticatedClientAsync($"disable-admin-{Guid.NewGuid():N}", "test-secret");
        HttpResponseMessage disable = await administrator.PostAsJsonAsync($"/api/admin/users/{userId}/disable", new { Reason = "Administrative decision" });
        disable.IsSuccessStatusCode.ShouldBeTrue();

        HttpResponseMessage exchange = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(grant));
        exchange.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        JsonNode? error = await exchange.Content.ReadFromJsonAsync<JsonNode>();
        error!["error"]!.GetValue<string>().ShouldBe("invalid_grant");
        error["error_description"]!.GetValue<string>().ShouldBe("The credentials are no longer valid.");
        HttpResponseMessage cookieReuse = await browser.GetAsync(authorizeUrl);
        cookieReuse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        cookieReuse.Headers.Location!.ToString().ShouldContain("/Account/Login");

        HttpResponseMessage enable = await administrator.PostAsync($"/api/admin/users/{userId}/enable", null);
        enable.IsSuccessStatusCode.ShouldBeTrue();
        HttpResponseMessage authorizedAgain = await browser.GetAsync(authorizeUrl);
        authorizedAgain.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        authorizedAgain.Headers.Location!.ToString().ShouldContain("/Account/Login");
        // Re-enablement does not resurrect a rejected cookie; prove local control again.
        string freshLoginPage = await browser.GetStringAsync(authorizedAgain.Headers.Location);
        HttpResponseMessage freshLogin = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password, ["returnUrl"] = authorizeUrl,
            ["__RequestVerificationToken"] = ExtractAntiForgeryToken(freshLoginPage)
        }));
        HttpResponseMessage freshAuthorization = await browser.GetAsync(freshLogin.Headers.Location);
        QueryHelpers.ParseQuery(freshAuthorization.Headers.Location!.Query)["code"].Single().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Authorize_WithoutAuthentication_RedirectsToLogin()
    {
        // Arrange - Register an authorization code client first
        string testClientId = $"auth-test-{Guid.NewGuid():N}";
        await this._fixture.CreateServiceAccountAsync(
            testClientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);
        
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        // Act
        HttpResponseMessage response = await client.GetAsync($"/connect/authorize?response_type=code&client_id={testClientId}&redirect_uri=https://localhost/callback&scope=openid&code_challenge={codeChallenge}&code_challenge_method=S256");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location?.ToString().ShouldContain("/Account/Login");
    }

    [Fact]
    public async Task Authorize_RedirectPreservesReturnUrl()
    {
        // Arrange - Register an authorization code client first
        string testClientId = $"auth-test-{Guid.NewGuid():N}";
        await this._fixture.CreateServiceAccountAsync(
            testClientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);
        
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        // Act
        HttpResponseMessage response = await client.GetAsync($"/connect/authorize?response_type=code&client_id={testClientId}&redirect_uri=https://localhost/callback&scope=openid&code_challenge={codeChallenge}&code_challenge_method=S256");

        // Assert
        response.Headers.Location.ShouldNotBeNull();
        string location = response.Headers.Location.ToString();
        location.ShouldContain("returnUrl");;
    }

    [Fact]
    public async Task Authorize_WithPlainCodeChallengeMethod_IsRejected()
    {
        // Arrange - advertising S256 only would be worse than the status quo if
        // "plain" were still silently honoured, so the reject path is the real guard.
        string testClientId = $"plain-pkce-{Guid.NewGuid():N}";
        await this._fixture.CreateServiceAccountAsync(
            testClientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        string codeVerifier = GenerateCodeVerifier();

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        // Act - with "plain" the challenge is the verifier itself
        HttpResponseMessage response = await client.GetAsync(
            $"/connect/authorize?response_type=code&client_id={testClientId}&redirect_uri=https://localhost/callback&scope=openid&code_challenge={codeVerifier}&code_challenge_method=plain");

        // Assert - rejected without ever reaching the login page. The client_id and
        // redirect_uri are both valid, so per OIDC Core §3.1.2.6 the rejection is handed
        // back to the RP as an error redirect rather than a 400 page (see #330).
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldNotBeNull();
        response.Headers.Location.GetLeftPart(UriPartial.Path).ShouldBe("https://localhost/callback");

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query =
            QueryHelpers.ParseQuery(response.Headers.Location.Query);

        query["error"].Single().ShouldBe("invalid_request");
    }

    [Fact]
    public async Task Authorize_WithUnsupportedRequestObject_RedirectsBackWithRequestNotSupportedError()
    {
        // Arrange
        string clientId = $"request-object-{Guid.NewGuid():N}";
        const string redirectUri = "https://localhost/callback";
        const string state = "request-object-state";

        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        string requestObject = CreateUnsignedRequestObject(clientId, redirectUri, state);
        string authorizeUrl =
            $"/connect/authorize?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&request={Uri.EscapeDataString(requestObject)}" +
            "&response_type=code&scope=openid";

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldNotBeNull();
        response.Headers.Location.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> query =
            QueryHelpers.ParseQuery(response.Headers.Location.Query);

        query["error"].Single().ShouldBe("request_not_supported");
        query["state"].Single().ShouldBe(state);
    }

    [Fact]
    public async Task Authorize_WithFormPostOnlyInsideRequestObject_PostsRequestNotSupported()
    {
        // Arrange – response_mode is not repeated on the query; the suite listens for a form POST
        string clientId = $"request-object-form-{Guid.NewGuid():N}";
        const string redirectUri = "https://localhost/callback";
        const string state = "form-post-request-object";

        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string requestObject = CreateUnsignedRequestObject(clientId, redirectUri, state, "form_post");
        string authorizeUrl =
            $"/connect/authorize?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
            $"&request={Uri.EscapeDataString(requestObject)}" +
            "&response_type=code&scope=openid";

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        QueryHelpers.ParseQuery(response.RequestMessage!.RequestUri!.Query).ShouldNotContainKey("response_mode");
        await AssertFormPostErrorAsync(response, redirectUri, "request_not_supported", state);
    }

    [Fact]
    public async Task Authorize_WithFormPostResponseMode_PostsValidationErrors()
    {
        // Arrange – plain PKCE is rejected before login, and the error must still be posted
        string clientId = $"form-post-invalid-{Guid.NewGuid():N}";
        const string redirectUri = "https://localhost/callback";
        const string state = "form-post-invalid";
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string authorizeUrl =
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=openid" +
            $"&code_challenge={GenerateCodeVerifier()}&code_challenge_method=plain" +
            "&response_mode=form_post&state=" + state;

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        await AssertFormPostErrorAsync(response, redirectUri, "invalid_request", state);
    }

    [Fact]
    public async Task Authorize_WithFormPostAndPromptNone_PostsLoginRequired()
    {
        // Arrange – a controller challenge is a different error path from request validation
        string clientId = $"form-post-login-{Guid.NewGuid():N}";
        const string redirectUri = "https://localhost/callback";
        const string state = "form-post-login";
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        string codeVerifier = GenerateCodeVerifier();
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string authorizeUrl =
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=openid" +
            $"&code_challenge={GenerateCodeChallenge(codeVerifier)}&code_challenge_method=S256" +
            "&prompt=none&response_mode=form_post&state=" + state;

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        await AssertFormPostErrorAsync(response, redirectUri, "login_required", state);
    }

    [Fact]
    public async Task Authorize_WithUnregisteredRedirectUri_RendersHtmlErrorPage()
    {
        // Arrange
        string clientId = $"unregistered-redirect-{Guid.NewGuid():N}";
        const string redirectUri = "https://unregistered.example/callback";
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string authorizeUrl =
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=openid&state=unregistered-state";

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        await AssertLocalAuthorizationErrorPageAsync(
            response,
            "invalid_request",
            "redirect_uri is not registered for this client.",
            redirectUri,
            "unregistered-state");
    }

    [Fact]
    public async Task Authorize_WithRequestObjectRedirectUri_RendersHtmlErrorPageWithoutRedirecting()
    {
        // Arrange – the suite sends an unregistered outer redirect_uri and another inside the object
        string clientId = $"request-object-redirect-{Guid.NewGuid():N}";
        const string outerUri = "https://unregistered.example/outer";
        const string objectUri = "https://evil.example/from-request-object";
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string requestObject = CreateUnsignedRequestObject(clientId, objectUri, "object-state");
        string authorizeUrl =
            $"/connect/authorize?client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(outerUri)}" +
            $"&request={Uri.EscapeDataString(requestObject)}" +
            "&response_type=code&scope=openid";

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        await AssertLocalAuthorizationErrorPageAsync(
            response,
            "request_not_supported",
            "The request parameter is not supported.",
            outerUri,
            objectUri,
            "object-state");
    }

    [Fact]
    public async Task Authorize_WithUnknownClientId_RendersHtmlErrorPage()
    {
        // Arrange
        string clientId = $"unknown-client-{Guid.NewGuid():N}";
        const string redirectUri = "https://evil.example/callback";
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string authorizeUrl =
            $"/connect/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=openid&state=unknown-client-state";

        // Act
        HttpResponseMessage response = await client.GetAsync(authorizeUrl);

        // Assert
        await AssertLocalAuthorizationErrorPageAsync(
            response,
            "invalid_request",
            "The client identifier is unknown.",
            clientId,
            redirectUri,
            "unknown-client-state");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("login", null)]
    [InlineData(null, 0L)]
    [InlineData("login", 0L)]
    public async Task Authorize_WithAuthenticatedSession_IncludesSessionStateInCallbackRedirect(string? prompt, long? maxAge)
    {
        // Arrange
        string clientId = $"session-state-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        string redirectUri = "https://localhost/callback";
        string email = $"session-state-{Guid.NewGuid():N}@example.test";
        string password = "Password123!@#";

        await this._fixture.CreateTestUserAsync(email, "Session State User", password);
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            clientSecret,
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        string authorizeQuery = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid",
            ["state"] = "session-state-123",
            ["nonce"] = "session-state-nonce",
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        }).ReadAsStringAsync();

        if (prompt is not null) { authorizeQuery += "&prompt=" + Uri.EscapeDataString(prompt); }
        if (maxAge is not null) { authorizeQuery += "&max_age=" + maxAge.Value.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        // A single local password submission must complete the authorization request.
        HttpResponseMessage authorizeResponse = await client.GetAsync("/connect/authorize?" + authorizeQuery);
        authorizeResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        authorizeResponse.Headers.Location.ShouldNotBeNull();

        HttpResponseMessage loginPageResponse = await client.GetAsync(authorizeResponse.Headers.Location);
        loginPageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        string loginPage = await loginPageResponse.Content.ReadAsStringAsync();
        string antiForgeryToken = ExtractAntiForgeryToken(loginPage);

        HttpResponseMessage loginResponse = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password,
            ["RememberMe"] = "false",
            ["returnUrl"] = QueryHelpers.ParseQuery(GetQuery(authorizeResponse.Headers.Location))["returnUrl"].Single()!,
            ["__RequestVerificationToken"] = antiForgeryToken
        }));
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        HttpResponseMessage callbackResponse = await client.GetAsync(loginResponse.Headers.Location);
        callbackResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location.ShouldNotBeNull();

        // Assert
        callbackResponse.Headers.Location.IsAbsoluteUri.ShouldBeTrue("one local login must complete authorization without another login redirect");
        callbackResponse.Headers.Location.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);

        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> callbackQuery =
            QueryHelpers.ParseQuery(callbackResponse.Headers.Location.Query);

        callbackQuery.ShouldContainKey("session_state");
        callbackQuery["session_state"].Single().ShouldNotBeNullOrWhiteSpace();
    }

    #endregion

    #region Login Endpoint

    [Fact]
    public async Task Login_Get_ReturnsLoginPage()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/Account/Login");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string content = await response.Content.ReadAsStringAsync();
        // The response should contain a form for login
        content.ShouldContain("form");
    }

    #endregion

    #region Token Endpoint

    [Fact]
    public async Task AuthorizationCodeFlow_WithMaxAge_IncludesNumericAuthTimeInIdToken()
    {
        // Arrange
        string clientId = $"max-age-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        string redirectUri = "https://localhost/callback";
        string email = $"max-age-{Guid.NewGuid():N}@example.test";
        string password = "Password123!@#";

        await this._fixture.CreateTestUserAsync(email, "Max Age User", password);
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            clientSecret,
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        string authorizeQuery = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid",
            ["state"] = "state-123",
            ["nonce"] = "nonce-123",
            ["max_age"] = "300",
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        }).ReadAsStringAsync();
        string authorizeUrl = "/connect/authorize?" + authorizeQuery;

        // Act
        HttpResponseMessage authorizeResponse = await client.GetAsync(authorizeUrl);
        authorizeResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        authorizeResponse.Headers.Location.ShouldNotBeNull();
        Uri loginUri = authorizeResponse.Headers.Location;

        HttpResponseMessage loginPageResponse = await client.GetAsync(loginUri);
        loginPageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        string loginPage = await loginPageResponse.Content.ReadAsStringAsync();
        string antiForgeryToken = ExtractAntiForgeryToken(loginPage);

        HttpResponseMessage loginResponse = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password,
            ["RememberMe"] = "false",
            ["returnUrl"] = QueryHelpers.ParseQuery(GetQuery(loginUri))["returnUrl"].Single()!,
            ["__RequestVerificationToken"] = antiForgeryToken
        }));
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);

        HttpResponseMessage callbackResponse = await client.GetAsync(loginResponse.Headers.Location);
        callbackResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location.ShouldNotBeNull();
        Uri callbackUri = callbackResponse.Headers.Location;
        string code = QueryHelpers.ParseQuery(callbackUri.Query)["code"].Single()!;

        HttpResponseMessage tokenResponse = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret
        }));

        // Assert
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? tokenJson = await tokenResponse.Content.ReadFromJsonAsync<JsonNode>();
        string idToken = tokenJson?["id_token"]?.GetValue<string>() ?? throw new InvalidOperationException("ID token not returned.");
        JsonNode payload = ReadJwtPayload(idToken);

        payload["auth_time"].ShouldNotBeNull();
        payload["auth_time"]!.GetValue<JsonElement>().ValueKind.ShouldBe(JsonValueKind.Number);
        payload["auth_time"]!.GetValue<long>().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task AuthorizationCodeFlow_WithMaxAgeOne_CompletesAfterFreshLoginAndKeepsAuthTime()
    {
        // Arrange
        string clientId = $"max-age-one-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        string redirectUri = "https://localhost/callback";
        string email = $"max-age-one-{Guid.NewGuid():N}@example.test";
        string password = "Password123!@#";

        await this._fixture.CreateTestUserAsync(email, "Max Age One User", password);
        await this._fixture.CreateServiceAccountAsync(
            clientId,
            clientSecret,
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: [redirectUri]);

        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);
        long beforeLogin = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);
        string authorizeQuery = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = "openid",
            ["state"] = "max-age-one",
            ["nonce"] = "max-age-one-nonce",
            ["max_age"] = "1",
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        }).ReadAsStringAsync();

        // Act
        HttpResponseMessage authorizeResponse = await client.GetAsync("/connect/authorize?" + authorizeQuery);
        authorizeResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        authorizeResponse.Headers.Location.ShouldNotBeNull();
        string returnUrl = QueryHelpers.ParseQuery(GetQuery(authorizeResponse.Headers.Location))["returnUrl"].Single()!;
        returnUrl.ShouldNotContain("max_age");

        HttpResponseMessage loginPageResponse = await client.GetAsync(authorizeResponse.Headers.Location);
        loginPageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        string antiForgeryToken = ExtractAntiForgeryToken(await loginPageResponse.Content.ReadAsStringAsync());

        HttpResponseMessage loginResponse = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password,
            ["RememberMe"] = "false",
            ["returnUrl"] = returnUrl,
            ["__RequestVerificationToken"] = antiForgeryToken
        }));
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        loginResponse.Headers.Location.ShouldNotBeNull();

        HttpResponseMessage callbackResponse = await client.GetAsync(loginResponse.Headers.Location);
        callbackResponse.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        callbackResponse.Headers.Location.ShouldNotBeNull();
        callbackResponse.Headers.Location.GetLeftPart(UriPartial.Path).ShouldBe(redirectUri);
        string code = QueryHelpers.ParseQuery(callbackResponse.Headers.Location.Query)["code"].Single()!;

        HttpResponseMessage tokenResponse = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret
        }));

        // Assert – auth_time stays the unix second of this login, not a value rewritten to satisfy max_age
        tokenResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? tokenJson = await tokenResponse.Content.ReadFromJsonAsync<JsonNode>();
        string idToken = tokenJson?["id_token"]?.GetValue<string>() ?? throw new InvalidOperationException("ID token not returned.");
        JsonNode payload = ReadJwtPayload(idToken);
        payload["auth_time"]!.GetValue<JsonElement>().ValueKind.ShouldBe(JsonValueKind.Number);
        long authTime = payload["auth_time"]!.GetValue<long>();
        long afterLogin = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        authTime.ShouldBeInRange(beforeLogin, afterLogin);
    }

    [Fact]
    public async Task Token_WithInvalidGrant_ReturnsError()
    {
        // Arrange - Register an authorization code client first
        string testClientId = $"token-test-{Guid.NewGuid():N}";
        await this._fixture.CreateServiceAccountAsync(
            testClientId,
            "test-secret",
            allowedScopes: ["openid"],
            allowedGrantTypes: ["authorization_code"],
            redirectUris: ["https://localhost/callback"]);

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = "invalid_code",
            ["redirect_uri"] = "https://localhost/callback",
            ["code_verifier"] = GenerateCodeVerifier(),
            ["client_id"] = testClientId
        }));

        // Assert - OpenIddict returns 401 for invalid authorization codes
        // (400 for missing parameters, 401 for invalid credentials/codes)
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("error");
    }

    [Fact]
    public async Task Token_WithMissingCode_ReturnsError()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = "https://localhost/callback",
            ["code_verifier"] = GenerateCodeVerifier(),
            ["client_id"] = "test-client"
        }));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    #endregion

    #region PKCE Contract Tests

    [Fact]
    public void CodeVerifier_MeetsRFC7636Requirements()
    {
        // RFC 7636 Section 4.1: code_verifier is 43-128 characters
        string codeVerifier = GenerateCodeVerifier();
        
        codeVerifier.Length.ShouldBeGreaterThanOrEqualTo(43);
        codeVerifier.Length.ShouldBeLessThanOrEqualTo(128);
    }

    [Fact]
    public void CodeChallenge_IsDerivedFromVerifier()
    {
        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);

        // Challenge should be different from verifier
        codeChallenge.ShouldNotBe(codeVerifier);

        // Challenge should be consistent for same verifier
        string codeChallenge2 = GenerateCodeChallenge(codeVerifier);
        codeChallenge2.ShouldBe(codeChallenge);
    }

    [Fact]
    public void CodeChallenge_IsBase64UrlEncoded()
    {
        string codeVerifier = GenerateCodeVerifier();
        string codeChallenge = GenerateCodeChallenge(codeVerifier);

        // Should not contain + or / (base64 chars replaced in URL encoding)
        codeChallenge.ShouldNotContain("+");
        codeChallenge.ShouldNotContain("/");
        
        // Should not end with = (padding removed)
        codeChallenge.ShouldNotEndWith("=");
    }

    #endregion

    #region Logout Endpoint

    [Fact]
    public async Task Logout_ReturnsRedirect()
    {
        // Arrange
        using HttpClient client = this._fixture.CreateClient(allowAutoRedirect: false);

        // Act
        HttpResponseMessage response = await client.GetAsync("/connect/logout");

        // Assert
        // Logout should redirect to home or specified URI
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.Redirect, HttpStatusCode.OK);
    }

    #endregion

    #region UserInfo Endpoint

    [Fact]
    public async Task UserInfo_WithoutToken_ReturnsUnauthorized()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/connect/userinfo");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UserInfo_WithServiceAccountToken_ReturnsOkForExplicitApplicationSubject()
    {
        // Arrange
        string clientId = $"userinfo-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        HttpClient client = await this._fixture.CreateAuthenticatedClientAsync(clientId, clientSecret);

        // Act
        HttpResponseMessage response = await client.GetAsync("/connect/userinfo");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    #endregion

    #region PKCE Helpers

    private static string GenerateCodeVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(bytes);
    }

    private static string GenerateCodeChallenge(string codeVerifier)
    {
        byte[] bytes = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string ExtractAntiForgeryToken(string html)
    {
        Match match = Regex.Match(
            html,
            "<input[^>]+name=\"__RequestVerificationToken\"[^>]+value=\"(?<value>[^\"]+)\"",
            RegexOptions.IgnoreCase);

        match.Success.ShouldBeTrue("The login form should render an anti-forgery token.");
        return WebUtility.HtmlDecode(match.Groups["value"].Value);
    }

    private static string GetQuery(Uri uri)
    {
        if (uri.IsAbsoluteUri)
        {
            return uri.Query;
        }

        int queryStart = uri.OriginalString.IndexOf('?', StringComparison.Ordinal);
        return queryStart < 0 ? string.Empty : uri.OriginalString[queryStart..];
    }

    private static JsonNode ReadJwtPayload(string token)
    {
        string[] parts = token.Split('.');
        parts.Length.ShouldBeGreaterThanOrEqualTo(2);

        byte[] payloadBytes = WebEncoders.Base64UrlDecode(parts[1]);
        return JsonNode.Parse(Encoding.UTF8.GetString(payloadBytes)) ?? throw new InvalidOperationException("The JWT payload could not be parsed.");
    }

    private static async Task AssertLocalAuthorizationErrorPageAsync(
        HttpResponseMessage response,
        string error,
        string description,
        params string[] absent)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Headers.Location.ShouldBeNull();
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        response.Content.Headers.ContentType.CharSet.ShouldBe("utf-8");
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("The request was rejected.");
        body.ShouldContain($"{error}: {description}");
        body.ShouldNotContain("<form");
        foreach (string value in absent)
        {
            body.ShouldNotContain(value);
        }
    }

    private static async Task AssertFormPostErrorAsync(
        HttpResponseMessage response,
        string redirectUri,
        string error,
        string state)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.Location.ShouldBeNull();
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/html");
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("method=\"post\"");
        body.ShouldContain($"action=\"{redirectUri}\"");
        body.ShouldContain("name=\"error\"");
        body.ShouldContain($"value=\"{error}\"");
        body.ShouldContain("name=\"state\"");
        body.ShouldContain($"value=\"{state}\"");
        body.ShouldNotContain($"{redirectUri}?");
    }

    private static string CreateUnsignedRequestObject(
        string clientId,
        string redirectUri,
        string state,
        string? responseMode = null)
    {
        static string Encode(object value)
        {
            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value);
            return WebEncoders.Base64UrlEncode(jsonBytes);
        }

        string header = Encode(new { alg = "none" });
        var payload = new Dictionary<string, string>
        {
            ["scope"] = "openid",
            ["response_type"] = "code",
            ["redirect_uri"] = redirectUri,
            ["state"] = state,
            ["nonce"] = "nonce-request-object",
            ["client_id"] = clientId
        };
        if (responseMode is not null)
        {
            payload["response_mode"] = responseMode;
        }

        return $"{header}.{Encode(payload)}.";
    }

    #endregion
}
