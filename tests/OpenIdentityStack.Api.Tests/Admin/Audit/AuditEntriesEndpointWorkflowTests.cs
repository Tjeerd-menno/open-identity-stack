using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Infrastructure.Audit;

namespace OpenIdentityStack.Api.Tests.Admin.Audit;

public sealed class AuditEntriesEndpointWorkflowTests(AppHostFixture fixture) : AdminEndpointTest(fixture, "audit-contract")
{
    [Fact]
    public async Task ListAuditEntries_Returns200WithPaginatedResponseAndStateFields()
    {
        string entityId = $"orders-web-{Guid.NewGuid():N}";
        Guid entryId = await this.SeedAuditEntryAsync(
            "admin-user",
            "Application.Created",
            "Application",
            entityId,
            new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
            "Created application",
            null,
            "{\"status\":\"Active\"}");

        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, $"/api/admin/audit-entries?page=1&pageSize=10&entityType=Application&entityId={entityId}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<JsonNode>();
        json.ShouldNotBeNull();
        json["page"]?.GetValue<int>().ShouldBe(1);
        json["pageSize"]?.GetValue<int>().ShouldBe(10);
        json["totalCount"]?.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        JsonNode? item = json["items"]?.AsArray().FirstOrDefault(i => i?["id"]?.GetValue<Guid>() == entryId);
        item.ShouldNotBeNull();
        item?["details"]?.GetValue<string>().ShouldBe("Created application");
        item?.AsObject().ContainsKey("beforeState").ShouldBeTrue();
        item?["afterState"]?.GetValue<string>().ShouldBe("{\"status\":\"Active\"}");
    }

    [Fact]
    public async Task ListAuditEntries_WithFiltersAndSearch_ReturnsMatchingEntries()
    {
        await this.SeedAuditEntryAsync(
            "admin-filter",
            "Application.Updated",
            "Application",
            "orders-web",
            new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
            "Changed redirect URL",
            "{\"redirect\":\"old\"}",
            "{\"redirect\":\"new\"}");
        await this.SeedAuditEntryAsync(
            "admin-filter",
            "Role.Updated",
            "Role",
            "admin",
            new DateTimeOffset(2026, 6, 1, 13, 0, 0, TimeSpan.Zero),
            "Changed role",
            null,
            null);

        const string url = "/api/admin/audit-entries?userId=admin-filter&action=Application.Updated&entityType=Application&entityId=orders-web&search=redirect&from=2026-06-01T00:00:00Z&to=2026-06-02T00:00:00Z";
        HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, url);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonNode? json = await response.Content.ReadFromJsonAsync<JsonNode>();
        json.ShouldNotBeNull();
        JsonArray? items = json["items"]?.AsArray();
        items.ShouldNotBeNull();
        items.All(i => i?["entityId"]?.GetValue<string>() == "orders-web").ShouldBeTrue();
    }

    [Fact]
    public async Task ListAuditActions_ReturnsDistinctRecordedKeys()
    {
        string action = $"Example.{Guid.NewGuid():N}";
        await this.SeedAuditEntryAsync("admin", action, "Application", "one", DateTimeOffset.UtcNow, null, null, null);
        await this.SeedAuditEntryAsync("admin", action, "Application", "two", DateTimeOffset.UtcNow, null, null, null);

        using HttpResponseMessage response = await this.SendRequestAsync(HttpMethod.Get, "/api/admin/audit-entries/actions");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string[] actions = (await response.Content.ReadFromJsonAsync<string[]>())!;
        actions.Count(key => key == action).ShouldBe(1);
    }

    [Fact]
    public async Task ListAuditEntries_WithoutAuth_Returns401Unauthorized()
    {
        using HttpClient anonymous = this.Fixture.CreateClient();
        using HttpResponseMessage response = await anonymous.GetAsync("/api/admin/audit-entries");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ListAuditEntries_WithoutAuditReadPermission_Returns403Forbidden()
    {
        string clientId = $"audit-limited-{Guid.NewGuid():N}";
        const string clientSecret = "test-secret-123";
        using HttpClient limited = await this.Fixture.CreateAuthenticatedClientAsync(clientId, clientSecret, administrativePermissions: ["users:read"]);
        using HttpResponseMessage response = await limited.GetAsync("/api/admin/audit-entries");
        using HttpResponseMessage actions = await limited.GetAsync("/api/admin/audit-entries/actions");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        actions.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private async Task<Guid> SeedAuditEntryAsync(
        string userId,
        string action,
        string entityType,
        string entityId,
        DateTimeOffset timestamp,
        string? details,
        string? beforeState,
        string? afterState)
    {
        var id = Guid.NewGuid();
        await this.Fixture.ExecuteDbContextAsync(async dbContext =>
        {
            dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                Id = id,
                UserId = userId,
                Action = action,
                EntityType = entityType,
                EntityId = entityId,
                Timestamp = timestamp,
                Details = details,
                BeforeState = beforeState,
                AfterState = afterState
            });
            await dbContext.SaveChangesAsync();
        });

        return id;
    }
}
