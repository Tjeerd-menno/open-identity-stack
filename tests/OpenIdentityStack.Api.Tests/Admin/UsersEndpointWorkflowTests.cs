
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenIdentityStack.Api.Tests.Fixtures;

using SharedKernel;
namespace OpenIdentityStack.Api.Tests.Admin;
/// <summary>
/// Integration tests for the Admin Users API endpoints.
/// These tests verify the HTTP workflow against the in-process API test host.
/// Currently skipped pending authentication infrastructure fixes.
/// </summary>
public sealed class UsersEndpointWorkflowTests(AppHostFixture fixture) : IAsyncLifetime
{
    private readonly AppHostFixture _fixture = fixture;
    private HttpClient _client = null!;
    private string? _accessToken;

    private HttpClient Client => this._client;

    public async ValueTask InitializeAsync()
    {
        this._client = this._fixture.HttpClient!;
        await this.AuthenticateAsync();
    }

    public ValueTask DisposeAsync()
    {
        // Don't dispose the shared HttpClient from the fixture
        return ValueTask.CompletedTask;
    }

    private async Task AuthenticateAsync()
    {
        string clientId = $"users-contract-{Guid.NewGuid():N}";
        const string clientSecret = "test-secret-123";

        using HttpClient authenticated = await this._fixture.CreateAuthenticatedClientAsync(clientId, clientSecret);
        this._accessToken = authenticated.DefaultRequestHeaders.Authorization!.Parameter;
    }

    private async Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string url, object? content = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(this._accessToken))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", this._accessToken);
        }

        if (content != null)
        {
            request.Content = JsonContent.Create(content);
        }

        return await this.Client.SendAsync(request);
    }

    private async Task<(Guid UserId, string Email)> CreateUserAsync(string? email = null, bool verify = false)
    {
        string userEmail = email ?? $"user-{Guid.NewGuid():N}@example.com";
        var request = new
        {
            Email = userEmail,
            DisplayName = "Test User",
            Password = "TestPassword123!"
        };

        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/users", request);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        Guid id = json?["id"]?.GetValue<Guid>() ?? throw new InvalidOperationException("User ID not returned.");

        if (verify)
        {
            await this._fixture.VerifyUserAsync(id);
        }

        return (id, userEmail);
    }

    [Fact]
    public async Task CreateUser_WithValidRequest_Returns201Created()
    {
        // Arrange
        var request = new
        {
            Email = $"user-{Guid.NewGuid():N}@example.com",
            DisplayName = "Contract User",
            Password = "TestPassword123!"
        };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/users", request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldNotBeNull();
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["id"]?.GetValue<Guid>().ShouldNotBe(Guid.Empty);
        json["email"]?.GetValue<string>().ShouldBe(request.Email);
    }

    [Fact]
    public async Task CreateUser_WithInvalidEmail_Returns400BadRequest()
    {
        // Arrange
        var request = new
        {
            Email = "not-an-email",
            DisplayName = "Invalid Email User",
            Password = "TestPassword123!"
        };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/users", request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateUser_WithMissingEmail_Returns400BadRequest()
    {
        // Arrange
        var request = new
        {
            DisplayName = "Missing Email User",
            Password = "TestPassword123!"
        };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/users", request);;

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetUser_WithValidId_Returns200Ok()
    {
        // Arrange
        (Guid userId, string? email) = await this.CreateUserAsync();

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/users/{userId}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["id"]?.GetValue<Guid>().ShouldBe(userId);
        json["email"]?.GetValue<string>().ShouldBe(email);
    }

    [Fact]
    public async Task GetUser_WithInvalidId_Returns404NotFound()
    {
        // Arrange
        var id = Guid.NewGuid();

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/users/{id}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ListUsers_Returns200WithPaginatedResponse()
    {
        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/users");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["items"].ShouldNotBeNull();
    }

    [Fact]
    public async Task ListUsers_WithPagination_ReturnsRequestedPage()
    {
        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/users?page=1&pageSize=2");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        json.ShouldNotBeNull();
        json["page"]?.GetValue<int>().ShouldBe(1);
        json["pageSize"]?.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task UpdateUser_WithValidRequest_ReturnsUserIdAndUpdateTime()
    {
        // Arrange
        (Guid userId, string _) = await this.CreateUserAsync();
        var update = new { DisplayName = "Updated Name" };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Put, $"/api/admin/users/{userId}", update);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");
        JsonNode? receipt = await response.Content.ReadFromJsonAsync<JsonNode>();
        receipt.ShouldNotBeNull();
        receipt["userId"]!.GetValue<Guid>().ShouldBe(userId);
        receipt["updatedAt"]!.GetValue<DateTimeOffset>().ShouldNotBe(default);
    }

    [Fact]
    public async Task UpdateUser_WithAddressAndPhone_RoundTripsThroughTheApi()
    {
        // Arrange
        (Guid userId, string _) = await this.CreateUserAsync();
        var update = new
        {
            Profile = new
            {
                Address = new
                {
                    Formatted = "Keizersgracht 1\n1015 CJ Amsterdam\nNetherlands",
                    StreetAddress = "Keizersgracht 1",
                    Locality = "Amsterdam",
                    Region = "Noord-Holland",
                    PostalCode = "1015 CJ",
                    Country = "NL",
                },
                PhoneNumber = "+31612345678",
                PhoneNumberVerified = false,
            },
        };

        // Act
        HttpResponseMessage updateResponse =
            await this.SendRequestAsync(HttpMethod.Put, $"/api/admin/users/{userId}", update);

        // Assert
        updateResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage getResponse =
            await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/users/{userId}");
        getResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonNode? json = await getResponse.Content.ReadFromJsonAsync<JsonNode>();
        json.ShouldNotBeNull();

        JsonNode profile = json!["profile"].ShouldNotBeNull();
        profile["phoneNumber"]!.GetValue<string>().ShouldBe("+31612345678");
        profile["phoneNumberVerified"]!.GetValue<bool>().ShouldBeFalse();

        // address is the codebase's first structured profile value, so the nested
        // shape is what a regression would most likely flatten or drop.
        JsonNode address = profile["address"].ShouldNotBeNull();
        address["streetAddress"]!.GetValue<string>().ShouldBe("Keizersgracht 1");
        address["locality"]!.GetValue<string>().ShouldBe("Amsterdam");
        address["region"]!.GetValue<string>().ShouldBe("Noord-Holland");
        address["postalCode"]!.GetValue<string>().ShouldBe("1015 CJ");
        address["country"]!.GetValue<string>().ShouldBe("NL");
        address["formatted"]!.GetValue<string>().ShouldContain("Keizersgracht 1");
    }

    [Fact]
    public async Task CreateUser_WithAssertedPhoneVerification_Returns400()
    {
        HttpResponseMessage response = await this.SendRequestAsync(
            HttpMethod.Post,
            "/api/admin/users",
            new
            {
                Email = $"phone-{Guid.NewGuid():N}@example.com",
                DisplayName = "Phone User",
                Password = "TestPassword123!",
                Profile = new { PhoneNumber = "+31612345678", PhoneNumberVerified = true },
            });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task UpdateUser_WithAssertedPhoneVerification_Returns400AndPreservesProfile()
    {
        (Guid userId, string _) = await this.CreateUserAsync();

        HttpResponseMessage response = await this.SendRequestAsync(
            HttpMethod.Put,
            $"/api/admin/users/{userId}",
            new { Profile = new { PhoneNumber = "+31612345678", PhoneNumberVerified = true } });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        HttpResponseMessage getResponse = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/users/{userId}");
        JsonNode? json = await getResponse.Content.ReadFromJsonAsync<JsonNode>();
        JsonNode profile = json!["profile"].ShouldNotBeNull();
        profile["phoneNumber"].ShouldBeNull();
        profile["phoneNumberVerified"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task UpdateUser_ChangingThePhoneNumber_KeepsUnverifiedStatus()
    {
        // Arrange
        (Guid userId, string _) = await this.CreateUserAsync();
        await this.SendRequestAsync(
            HttpMethod.Put,
            $"/api/admin/users/{userId}",
            new { Profile = new { PhoneNumber = "+31612345678" } });

        // Act - a new number, with the caller saying nothing about verification
        HttpResponseMessage response = await this.SendRequestAsync(
            HttpMethod.Put,
            $"/api/admin/users/{userId}",
            new { Profile = new { PhoneNumber = "+32499999999" } });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage getResponse =
            await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/users/{userId}");
        JsonNode? json = await getResponse.Content.ReadFromJsonAsync<JsonNode>();

        JsonNode profile = json!["profile"].ShouldNotBeNull();
        profile["phoneNumber"]!.GetValue<string>().ShouldBe("+32499999999");
        profile["phoneNumberVerified"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task DisableUser_WithValidId_Returns200Ok()
    {
        // Arrange - Create verified user (only Active users can be disabled)
        (Guid userId, string _) = await this.CreateUserAsync(verify: true);
        var request = new { Reason = "Test disable" };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, $"/api/admin/users/{userId}/disable", request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EnableUser_WithValidId_Returns200Ok()
    {
        // Arrange - Create verified user (only Active users can be disabled, then re-enabled)
        (Guid userId, string _) = await this.CreateUserAsync(verify: true);
        var request = new { Reason = "Test disable" };
        HttpResponseMessage disableResponse = await this.SendRequestAsync(HttpMethod.Post, $"/api/admin/users/{userId}/disable", request);
        disableResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, $"/api/admin/users/{userId}/enable");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ResetPassword_WithValidRequest_Returns200Ok()
    {
        // Arrange
        (Guid userId, string? email) = await this.CreateUserAsync();
        var request = new { NewPassword = "NewPassword123!" };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, $"/api/admin/users/{userId}/reset-password", request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await this._fixture.ValidateUserCredentialsAsync(email, request.NewPassword);
    }

    [Fact]
    public async Task DeleteUser_WithValidId_Returns204NoContent()
    {
        // Arrange
        (Guid userId, string _) = await this.CreateUserAsync();

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Delete, $"/api/admin/users/{userId}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AdminEndpoints_WithoutAuthentication_Returns401Unauthorized()
    {
        // Act
        HttpResponseMessage response = await this.Client.GetAsync("/api/admin/users");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
