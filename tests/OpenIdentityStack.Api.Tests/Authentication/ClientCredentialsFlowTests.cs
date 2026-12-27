
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Authentication;
/// <summary>
/// Integration tests for the OAuth 2.0 client credentials flow.
/// These tests verify that service accounts can obtain access tokens
/// using client_id and client_secret authentication.
/// Uses WebApplicationFactory test infrastructure.
/// </summary>
[Collection("AppHost")]
public sealed class ClientCredentialsFlowTests
{
    private readonly AppHostFixture _fixture;

    public ClientCredentialsFlowTests(AppHostFixture fixture)
    {
        this._fixture = fixture;
    }

    [Fact]
    public async Task ClientCredentials_WithValidCredentials_ReturnsAccessToken()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret);
        await this._fixture.GrantBusinessResourceFixtureAccessAsync(clientId);

        // Act
        string token = await this._fixture.GetAccessTokenAsync(clientId, clientSecret);

        // Assert
        token.ShouldNotBeNullOrEmpty();
        
        var handler = new JwtSecurityTokenHandler();
        JwtSecurityToken jwt = handler.ReadJwtToken(token);
        jwt.Subject.ShouldBe(clientId);
    }

    [Fact]
    public async Task ClientCredentials_WithInvalidClientId_ReturnsUnauthorized()
    {
        // Arrange
        string clientId = "nonexistent-client-id";
        string clientSecret = "any-secret";

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["scope"] = "api"
        }));

        // Assert - OpenIddict returns Unauthorized for invalid client credentials
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("invalid_client");
    }

    [Fact]
    public async Task ClientCredentials_WithInvalidSecret_ReturnsUnauthorized()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "correct-secret-123!";
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret);

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = "wrong-secret",
            ["scope"] = "api"
        }));

        // Assert - OpenIddict returns Unauthorized for invalid client credentials
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("invalid_client");
    }

    [Fact]
    public async Task ClientCredentials_WithRequestedScopes_ReturnsTokenWithScopes()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        var allowedScopes = new List<string> { "api", "read", "write" };
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret, allowedScopes);
        await this._fixture.GrantBusinessResourceFixtureAccessAsync(clientId);
        await this._fixture.GrantBusinessResourceFixtureAccessAsync(clientId, "read");

        // Act
        string token = await this._fixture.GetAccessTokenAsync(clientId, clientSecret, "api read");

        // Assert
        token.ShouldNotBeNullOrEmpty();
        
        var handler = new JwtSecurityTokenHandler();
        JwtSecurityToken jwt = handler.ReadJwtToken(token);
        Claim? scopeClaim = jwt.Claims.FirstOrDefault(c => c.Type == "scope");
        scopeClaim.ShouldNotBeNull();
        scopeClaim.Value.ShouldContain("api");
        scopeClaim.Value.ShouldContain("read");
        scopeClaim.Value.ShouldNotContain("write");
    }

    [Fact]
    public async Task ClientCredentials_WithUnauthorizedScope_ReturnsError()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret, ["api"]); // Only api scope allowed

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["scope"] = "admin-scope-not-allowed"
        }));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("invalid_scope");
    }

    [Fact]
    public async Task ClientCredentials_WithMissingClientId_ReturnsBadRequest()
    {
        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_secret"] = "any-secret",
            ["scope"] = "api"
        }));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string content = await response.Content.ReadAsStringAsync();
        content.ShouldContain("invalid_request");
    }

    [Fact]
    public async Task ClientCredentials_WithMissingSecret_ReturnsBadRequest()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret);

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["scope"] = "api"
        }));

        // Assert - OpenIddict returns 400 for missing credentials
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ClientCredentials_TokenContainsExpectedClaims()
    {
        // Arrange
        string clientId = $"test-client-{Guid.NewGuid():N}";
        string clientSecret = "test-secret-123!";
        await this._fixture.CreateServiceAccountAsync(clientId, clientSecret);
        await this._fixture.GrantBusinessResourceFixtureAccessAsync(clientId);

        // Act
        string token = await this._fixture.GetAccessTokenAsync(clientId, clientSecret);

        // Assert
        var handler = new JwtSecurityTokenHandler();
        JwtSecurityToken jwt = handler.ReadJwtToken(token);
        
        jwt.Subject.ShouldBe(clientId);
        jwt.Claims.ShouldContain(c => c.Type == "scope");
        jwt.Issuer.ShouldNotBeNullOrEmpty();
        jwt.ValidTo.ShouldBeGreaterThan(DateTime.UtcNow);
    }
}
