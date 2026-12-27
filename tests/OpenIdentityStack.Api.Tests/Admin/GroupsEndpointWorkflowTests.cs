using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Groups;
using SharedKernel;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json.Nodes;

namespace OpenIdentityStack.Api.Tests.Admin;
/// <summary>
/// Integration tests for the /api/admin/groups endpoint.
/// </summary>
public sealed class GroupsEndpointWorkflowTests(AppHostFixture fixture) : IAsyncLifetime
{
    private readonly AppHostFixture _fixture = fixture;
    private HttpClient _client = null!;
    private string? _accessToken;

    private HttpClient Client => this._client;

    public async ValueTask InitializeAsync()
    {
        this._client = this._fixture.HttpClient!;
        // Authenticate before running tests
        await this.AuthenticateAsync();
    }

    public ValueTask DisposeAsync()
    {
        // The fixture owns the shared HttpClient instance.
        return ValueTask.CompletedTask;
    }

    private async Task AuthenticateAsync()
    {
        string clientId = Guid.NewGuid().ToString();
        const string clientSecret = "test-secret-123";

        using HttpClient authenticated = await this._fixture.CreateAuthenticatedClientAsync(clientId, clientSecret);
        this._accessToken = authenticated.DefaultRequestHeaders.Authorization!.Parameter;
    }

    private Task<HttpResponseMessage> SendRequestAsync(HttpMethod method, string url, object? content = null) =>
        AdminRequest.SendAsync(this.Client, this._accessToken, method, url, content);

    [Fact]
    public async Task ListGroups_WithPagination_ReturnsPageCountAndLastGroup()
    {
        string prefix = $"group-{Guid.NewGuid():N}";
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        await this._fixture.ExecuteDbContextAsync(async db =>
        {
            db.Groups.AddRange(Enumerable.Range(1, 26).Select(i => Group.Create($"{prefix}-{i:D2}", null, clock).Value));
            await db.SaveChangesAsync();
        });

        string url = $"/api/admin/groups?search={prefix}&pageSize=25";
        using HttpResponseMessage first = await this.SendRequestAsync(HttpMethod.Get, $"{url}&page=1");
        JsonNode? page = await first.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonNode>();
        page.ShouldNotBeNull();
        page["totalCount"].ShouldNotBeNull().GetValue<int>().ShouldBe(26);
        page["totalPages"].ShouldNotBeNull().GetValue<int>().ShouldBe(2);
        page["page"].ShouldNotBeNull().GetValue<int>().ShouldBe(1);
        page["pageSize"].ShouldNotBeNull().GetValue<int>().ShouldBe(25);

        using HttpResponseMessage last = await this.SendRequestAsync(HttpMethod.Get, $"{url}&page=2");
        JsonNode? second = await last.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonNode>();
        second.ShouldNotBeNull();
        JsonNode item = second["items"].ShouldNotBeNull().AsArray().Single().ShouldNotBeNull();
        item["name"].ShouldNotBeNull().GetValue<string>().ShouldBe($"{prefix}-26");
    }

    [Fact]
    public async Task CreateGroup_WithValidRequest_Returns201AndLocation()
    {
        // Arrange
        var command = new
        {
            Name = $"Test Group {Guid.NewGuid()}",
            Description = "A test group",
            Email = $"group-{Guid.NewGuid()}@example.com"
        };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/groups", command);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldNotBeNull();

        JsonNode? content = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        content.ShouldNotBeNull();
        content["id"].ShouldNotBeNull();
    }

    [Fact]
    public async Task GetGroup_ExistingId_Returns200AndGroup()
    {
        // Arrange - Create group
        var command = new
        {
            Name = $"Get Group {Guid.NewGuid()}",
            Description = "Get API test group",
            Email = $"get-group-{Guid.NewGuid()}@example.com"
        };
        HttpResponseMessage createResponse = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/groups", command);
        createResponse.EnsureSuccessStatusCode();
        JsonNode? createdGroup = await createResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        string id = createdGroup?["id"]?.GetValue<string>() ?? throw new InvalidOperationException("ID not returned");

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/groups/{id}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? content = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        content.ShouldNotBeNull();
        content["id"]?.GetValue<string>().ShouldBe(id);
        content["name"]?.GetValue<string>().ShouldBe(command.Name);
    }

    [Fact]
    public async Task UpdateGroup_ExistingId_Returns200AndUpdatedGroup()
    {
        // Arrange - Create group
        var command = new
        {
            Name = $"Update Group {Guid.NewGuid()}",
            Description = "Update API test group",
            Email = $"update-group-{Guid.NewGuid()}@example.com"
        };
        HttpResponseMessage createResponse = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/groups", command);
        createResponse.EnsureSuccessStatusCode();
        JsonNode? createdGroup = await createResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        string id = createdGroup?["id"]?.GetValue<string>() ?? throw new InvalidOperationException("ID not returned");

        var updateCommand = new
        {
            Name = $"Updated Group {Guid.NewGuid()}", // Changed Name
            Description = "Updated description" // Changed Description
        };

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Patch, $"/api/admin/groups/{id}", updateCommand);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? content = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        content.ShouldNotBeNull();
        content["name"]?.GetValue<string>().ShouldBe(updateCommand.Name);
    }

    [Fact]
    public async Task DeleteGroup_ExistingId_Returns204()
    {
        // Arrange
        var command = new
        {
            Name = $"Delete Group {Guid.NewGuid()}",
            Description = "Delete API test group",
            Email = $"delete-group-{Guid.NewGuid()}@example.com"
        };
        HttpResponseMessage createResponse = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/groups", command);
        createResponse.EnsureSuccessStatusCode();
        JsonNode? createdGroup = await createResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        string id = createdGroup?["id"]?.GetValue<string>() ?? throw new InvalidOperationException("ID not returned");

        // Act
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Delete, $"/api/admin/groups/{id}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Verify it's gone
        HttpResponseMessage getResponse = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/groups/{id}");
        getResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddGroupMember_Returns201()
    {
        // Arrange - Create group
        var groupRequest = new
        {
            Name = $"Member Group {Guid.NewGuid()}",
            Description = "Group member test",
            Email = $"member-group-{Guid.NewGuid()}@example.com"
        };
        HttpResponseMessage createGroupResponse = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/groups", groupRequest);
        createGroupResponse.EnsureSuccessStatusCode();
        JsonNode? createdGroup = await createGroupResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        string groupId = createdGroup?["id"]?.GetValue<string>() ?? throw new InvalidOperationException("Group ID not returned");

        // Arrange - Create user
        var userRequest = new
        {
            Email = $"group-member-{Guid.NewGuid():N}@example.com",
            DisplayName = "Group Member",
            Password = "TestPassword123!"
        };
        HttpResponseMessage createUserResponse = await this.SendRequestAsync(HttpMethod.Post, "/api/admin/users", userRequest);
        createUserResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        JsonNode? createdUser = await createUserResponse.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        Guid userId = createdUser?["id"]?.GetValue<Guid>() ?? throw new InvalidOperationException("User ID not returned");

        // Act - userId is part of the URL path, not the request body
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Post, $"/api/admin/groups/{groupId}/members/{userId}", null);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }
}
