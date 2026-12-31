
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenIdentityStack.Api.Tests.Fixtures;

using SharedKernel;
namespace OpenIdentityStack.Api.Tests.Admin;
/// <summary>
/// Integration tests for the /api/admin/sessions endpoint.
/// Verifies API contract compliance for session management operations.
/// </summary>
public sealed class SessionsEndpointWorkflowTests(AppHostFixture fixture) : AdminEndpointTest(fixture, "sessions-contract")
{
    private Task<Guid> CreateUserAsync() =>
        this.Fixture.CreateTestUserAsync($"session-{Guid.NewGuid():N}@example.com", "Session User", "TestPassword123!");

    #region List Sessions

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListSessions_OnlyIncludesDirectoryFieldsWithUsersRead(bool canReadUsers)
    {
        Guid userId = await this.CreateUserAsync();
        await this.Fixture.CreateSessionAsync(userId);
        using HttpClient client = await this.Fixture.CreateAuthenticatedClientAsync($"session-reader-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: canReadUsers ? ["sessions:read", "users:read"] : ["sessions:read"]);
        JsonNode? result = await client.GetFromJsonAsync<JsonNode>($"/api/admin/sessions?userId={userId}");
        JsonNode session = result!["items"]!.AsArray().Single()!;
        session["userId"]!.GetValue<Guid>().ShouldBe(userId);
        (session["userDisplayName"]?.GetValue<string>()).ShouldBe(canReadUsers ? "Session User" : null);
        (session["userEmail"] is not null).ShouldBe(canReadUsers);
    }

    [Fact]
    public async Task ListSessions_Returns200WithPaginatedResponse()
    {
        // Arrange
        Guid userId = await this.CreateUserAsync();
        await this.Fixture.CreateSessionAsync(userId);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/sessions");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["items"].ShouldNotBeNull();
    }

    [Fact]
    public async Task ListSessions_WithPagination_ReturnsRequestedPage()
    {
        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/sessions?page=1&pageSize=2");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["page"]?.GetValue<int>().ShouldBe(1);
        json["pageSize"]?.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task ListSessions_WithStatusFilter_ReturnsFilteredSessions()
    {
        // Arrange
        Guid userId = await this.CreateUserAsync();
        Guid sessionId = await this.Fixture.CreateSessionAsync(userId);
        HttpResponseMessage revoke = await this.SendRequestAsync(HttpMethod.Delete, $"/api/admin/sessions/{sessionId}");
        revoke.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/sessions?status=Revoked");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["items"]?.AsArray().Any(i => string.Equals(i?["status"]?.GetValue<string>(), "Revoked", StringComparison.OrdinalIgnoreCase)).ShouldBeTrue();
    }

    #endregion

    #region Get Session

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSession_OnlyReturnsApplicationsWithApplicationsRead(bool canReadApplications)
    {
        Guid sessionId = await this.Fixture.CreateSessionAsync(await this.CreateUserAsync());
        string clientId = $"session-apps-{Guid.NewGuid():N}";
        using HttpClient client = await this.Fixture.CreateAuthenticatedClientAsync(clientId, "fixture-secret",
            administrativePermissions: canReadApplications ? ["sessions:read", "applications:read"] : ["sessions:read"]);
        string? displayName = null;
        await this.Fixture.ExecuteDbContextAsync(async db =>
        {
            displayName = db.Applications.Single(app => app.ClientId == clientId).DisplayName;
            OpenIdentityStack.Domain.Sessions.UserSession? session = await db.UserSessions.FindAsync(new OpenIdentityStack.Domain.Common.SessionId(sessionId));
            session.ShouldNotBeNull();
            session.AddClientSession(clientId, new DateTimeProvider()).IsSuccess.ShouldBeTrue();
            await db.SaveChangesAsync();
        });
        JsonNode? result = await client.GetFromJsonAsync<JsonNode>($"/api/admin/sessions/{sessionId}");
        result.ShouldNotBeNull();
        result["clientCount"]!.GetValue<int>().ShouldBe(1);
        (result["applications"] is not null).ShouldBe(canReadApplications);
        if (canReadApplications)
        {
            result["applications"]![clientId]!.GetValue<string>().ShouldBe(displayName);
        }
    }

    [Fact]
    public async Task GetSession_WithValidId_Returns200Ok()
    {
        // Arrange
        Guid userId = await this.CreateUserAsync();
        Guid sessionId = await this.Fixture.CreateSessionAsync(userId);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/sessions/{sessionId}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["id"]?.GetValue<Guid>().ShouldBe(sessionId);
    }

    [Fact]
    public async Task GetSession_WithInvalidId_Returns404NotFound()
    {
        // Arrange
        var sessionId = Guid.NewGuid();

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/sessions/{sessionId}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    #endregion

    #region Revoke All User Sessions

    [Fact]
    public async Task RevokeAllUserSessions_ExcludeCurrentSession_PreservesCurrent()
    {
        // Arrange
        Guid userId = await this.CreateUserAsync();
        Guid keepSession = await this.Fixture.CreateSessionAsync(userId);
        await this.Fixture.CreateSessionAsync(userId);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Delete, $"/api/admin/users/{userId}/sessions?excludeSessionId={keepSession}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        HttpResponseMessage get = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/sessions/{keepSession}");
        get.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await get.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json?["status"]?.GetValue<string>().ShouldBe("Active");
    }

    [Fact]
    public async Task RevokeAllUserSessions_WithNonExistentUser_Returns404NotFound()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Delete, $"/api/admin/users/{userId}/sessions");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    #endregion

    #region Session Item Response Schema

    [Fact]
    public async Task SessionItem_HasRequiredFields()
    {
        // Arrange
        Guid userId = await this.CreateUserAsync();
        await this.Fixture.CreateSessionAsync(userId);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/sessions?pageSize=1");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        JsonNode? item = json?["items"]?.AsArray().FirstOrDefault();
        item.ShouldNotBeNull();
        item?["id"].ShouldNotBeNull();
        item?["userId"].ShouldNotBeNull();
        item?["status"].ShouldNotBeNull();
    }

    #endregion

    #region Authentication and Authorization

    [Fact]
    public async Task Sessions_WithoutAuth_Returns401Unauthorized()
    {
        // Act
        using HttpClient anonymous = this.Fixture.CreateClient();
        using HttpResponseMessage response = await anonymous.GetAsync("/api/admin/sessions");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Sessions_WithoutPermission_Returns403Forbidden()
    {
        // Arrange
        string clientId = $"sessions-limited-{Guid.NewGuid():N}";
        const string clientSecret = "test-secret-123";
        using HttpClient limited = await this.Fixture.CreateAuthenticatedClientAsync(clientId, clientSecret, administrativePermissions: ["users:read"]);
        using HttpResponseMessage response = await limited.GetAsync("/api/admin/sessions");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    #endregion
}
