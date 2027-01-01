using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Admin.Client;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class ConfigurationRevisionTests(AppHostFixture fixture)
{
    [Fact]
    public async Task Application_OnlyOneWriterWinsAndLegacyWritesInvalidateTheRevision()
    {
        using HttpClient client = await fixture.CreateAuthenticatedClientAsync($"deployment-{Guid.NewGuid():N}", "fixture-secret");
        var api = new AdminClient(client);
        string clientId = $"web-{Guid.NewGuid():N}";
        ApplicationSummary app = (await api.CreateApplicationAsync(new(clientId, "Orders", "Web", "Confidential",
            ["authorization_code"], ["openid"], ["https://example.test/old"], [], true, true, "Unmanaged"))).RequireValue();
        string path = $"/api/admin/applications/{app.Id}";
        (await client.PostAsJsonAsync(path + "/credentials/client-secrets", new { description = "Keep", revokeExisting = false })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(path + "/credentials/certificates", new
        {
            thumbprint = $"THUMB{Guid.NewGuid():N}", subject = "CN=web.example.test", description = "Keep", expiresAt = DateTimeOffset.UtcNow.AddDays(10)
        })).EnsureSuccessStatusCode();
        JsonNode? credentials = await client.GetFromJsonAsync<JsonNode>(path + "/credentials");
        ApplicationDetails current = (await api.GetApplicationAsync(app.Id)).RequireValue();
        var change = new UpdateApplication(current.Revision!.Value, clientId, "Updated", "Web", "Confidential",
            ["authorization_code"], ["openid"], ["https://example.test/new"], [], true, true);
        foreach (UpdateApplication invalid in new[] { change with { ClientId = "other" }, change with { Profile = "Native" },
            change with { ClientType = "Public" }, change with { RedirectUris = [] } })
        {
            (await api.UpdateApplicationAsync(app.Id, invalid)).Status.ShouldBe(HttpStatusCode.BadRequest);
        }
        JsonObject missing = System.Text.Json.JsonSerializer.SerializeToNode(change, System.Text.Json.JsonSerializerOptions.Web)!.AsObject();
        missing.Remove("expectedRevision");
        (await client.PutAsJsonAsync(path + "/configuration", missing)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        AdminResult<ApplicationDetails>[] attempts = await Task.WhenAll(api.UpdateApplicationAsync(app.Id, change),
            api.UpdateApplicationAsync(app.Id, change with { DisplayName = "Other" }));
        attempts.Count(a => a.Status == HttpStatusCode.OK).ShouldBe(1);
        attempts.Count(a => a.Status == HttpStatusCode.Conflict).ShouldBe(1);
        ApplicationDetails updated = (await api.GetApplicationAsync(app.Id)).RequireValue();
        updated.RedirectUris.ShouldBe(change.RedirectUris);
        updated.Revision.ShouldBe(current.Revision + 1);
        updated.Revision.ShouldBe(attempts.Single(a => a.Status == HttpStatusCode.OK).RequireValue().Revision);
        (await client.GetFromJsonAsync<JsonNode>(path))!["description"]!.GetValue<string>().ShouldBe("Unmanaged");
        JsonNode.DeepEquals(credentials, await client.GetFromJsonAsync<JsonNode>(path + "/credentials")).ShouldBeTrue();

        (await client.PatchAsJsonAsync(path, new { displayName = "Management Web", description = "Edited" })).EnsureSuccessStatusCode();
        (await api.UpdateApplicationAsync(app.Id, change with { ExpectedRevision = updated.Revision!.Value })).Status.ShouldBe(HttpStatusCode.Conflict);
        ApplicationDetails edited = (await api.GetApplicationAsync(app.Id)).RequireValue();
        edited.DisplayName.ShouldBe("Management Web");
        using HttpClient denied = await fixture.CreateAuthenticatedClientAsync($"reader-{Guid.NewGuid():N}", "fixture-secret", administrativePermissions: ["applications:read"]);
        (await new AdminClient(denied).UpdateApplicationAsync(app.Id, change with { ExpectedRevision = edited.Revision!.Value })).Status.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db => (await db.AuditLogEntries.AnyAsync(e =>
            e.Action == "Configuration.Denied" && e.EntityId == app.Id.ToString() && e.Details == "HTTP 403")).ShouldBeTrue());
        (await api.GetApplicationAsync(app.Id)).RequireValue().Revision.ShouldBe(edited.Revision);
    }
}
