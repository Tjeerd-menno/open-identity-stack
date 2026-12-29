using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenIdentityStack.Admin.Client;

internal static class ProtocolJourneys
{
    private const string Core = "urn:ietf:params:scim:schemas:core:2.0:";
    private const string Messages = "urn:ietf:params:scim:api:messages:2.0:";
    private const string Media = "application/scim+json";

    public static async Task RunAsync(HttpClient http, string inventorySecret, string directorySecret, string onboardingSecret)
    {
        await AuthenticateAsync(http, "inventory", inventorySecret, "ois.admin");
        var admin = new AdminClient(http);
        var first = (await admin.ListApplicationsAsync(1, 1)).RequireValue();
        var second = (await admin.ListApplicationsAsync(2, 1)).RequireValue();
        var app = first.Items.Single();
        if (app.Id == second.Items.Single().Id || (await admin.GetApplicationAsync(app.Id)).RequireValue().ClientId != app.ClientId)
            throw new InvalidOperationException("Admin client paging or detail mismatch.");
        var denied = await admin.CreateApplicationAsync(new("forbidden-worker", "Denied worker", "MachineToMachine",
            "Confidential", ["client_credentials"], ["orders"], [], [], false, false));
        if (denied.Problem?.Failure != AdminFailure.Forbidden)
            throw new InvalidOperationException("Read-only client must receive a typed denial.");
        Console.WriteLine("Passed packaged Admin client paging, detail lookup and write denial.");

        if (OperatingSystem.IsLinux())
            await ConfigurationJourney.RunAsync(http.BaseAddress!, http.DefaultRequestHeaders.Authorization!.Parameter!);

        await InvitationsAsync(http, onboardingSecret);
        await AuthenticateAsync(http, "directory", directorySecret, "ois.scim");
        if ((await admin.ListApplicationsAsync()).Problem?.Failure is not (AdminFailure.Forbidden or AdminFailure.Unauthorized))
            throw new InvalidOperationException("Provisioning client received administrative access.");
        await DirectoryAsync(http);
    }

    private static async Task InvitationsAsync(HttpClient http, string secret)
    {
        const string users = "api/admin/users/";
        var invitation = new { email = "invitee@example.test", displayName = "Invitee" };
        using var denied = await http.PostAsJsonAsync(users + "invitations", invitation);
        if (denied.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Inventory client could invite.");

        await AuthenticateAsync(http, "onboarding", secret, "ois.admin");
        using var created = await http.PostAsJsonAsync(users + "invitations", invitation);
        created.EnsureSuccessStatusCode();
        var pending = await created.Content.ReadFromJsonAsync<JsonObject>();
        if (pending!["state"]!.ToString() != "Pending" || pending["expiresAt"] is null)
            throw new InvalidOperationException("Missing pending invitation.");
        string user = users + pending["id"]!.ToString();
        using var duplicate = await http.PostAsJsonAsync(users + "invitations", invitation);
        if (duplicate.StatusCode != HttpStatusCode.Conflict) throw new InvalidOperationException("Duplicate invitation accepted.");
        using var cancel = await http.PostAsync(user + "/invitations/cancel", null);
        cancel.EnsureSuccessStatusCode();
        var status = await http.GetFromJsonAsync<JsonObject>(user + "/onboarding");
        var account = await http.GetFromJsonAsync<JsonObject>(user);
        if (status!["state"]!.ToString() != "Cancelled" || status["expiresAt"] != null ||
            account!["status"]!.ToString() != "PendingVerification")
            throw new InvalidOperationException("Cancellation must leave the account inactive with no outstanding link.");
        Console.WriteLine("Passed invitation authorization, duplicate rejection and cancellation.");
    }

    private static async Task AuthenticateAsync(HttpClient http, string client, string secret, string scope)
    {
        http.DefaultRequestHeaders.Authorization = null;
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client, ["client_secret"] = secret, ["scope"] = scope
        });
        using var response = await http.PostAsync("connect/token", form);
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<JsonObject>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!["access_token"]!.GetValue<string>());
    }

    private static async Task DirectoryAsync(HttpClient http)
    {
        async Task<JsonNode> SendAsync(HttpMethod method, string path, HttpStatusCode expected, object? body = null)
        {
            using var request = new HttpRequestMessage(method, "scim/v2/" + path);
            if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, Media);
            using var response = await http.SendAsync(request);
            if (response.StatusCode != expected || response.Content.Headers.ContentType?.MediaType != Media)
                throw new InvalidOperationException($"Unexpected SCIM response for {method} {path}: {response.StatusCode}");
            return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
        }

        static object Patch(string path, object value) => new
        {
            schemas = new[] { Messages + "PatchOp" }, Operations = new[] { new { op = "replace", path, value } }
        };

        var discovery = await SendAsync(HttpMethod.Get, "ServiceProviderConfig", HttpStatusCode.OK);
        if (!discovery["patch"]!["supported"]!.GetValue<bool>()) throw new InvalidOperationException("Missing PATCH support.");
        var user = new { schemas = new[] { Core + "User" }, externalId = "staff-1", userName = "staff@example.test", active = true };
        var created = await SendAsync(HttpMethod.Post, "Users", HttpStatusCode.Created, user);
        string id = created["id"]!.GetValue<string>();
        var duplicate = await SendAsync(HttpMethod.Post, "Users", HttpStatusCode.Conflict, user);
        var match = await SendAsync(HttpMethod.Get, "Users?filter=" + Uri.EscapeDataString("externalId eq \"staff-1\""), HttpStatusCode.OK);
        if (duplicate["scimType"]!.ToString() != "uniqueness" || match["Resources"]!.AsArray().Single()!["id"]!.ToString() != id)
            throw new InvalidOperationException("A provisioning retry must resolve to one stable user.");

        var group = await SendAsync(HttpMethod.Post, "Groups", HttpStatusCode.Created,
            new { schemas = new[] { Core + "Group" }, externalId = "staff", displayName = "Staff" });
        string path = "Groups/" + group["id"];
        foreach (bool member in new[] { true, true, false })
        {
            var members = member ? new[] { new { value = id } } : [];
            await SendAsync(HttpMethod.Patch, path, HttpStatusCode.OK, Patch("members", members));
            var stored = await SendAsync(HttpMethod.Get, path, HttpStatusCode.OK);
            var actual = stored["members"]!.AsArray().Select(m => m!["value"]!.ToString());
            if (!actual.SequenceEqual(members.Select(m => m.value))) throw new InvalidOperationException("Incorrect group membership.");
        }
        foreach (bool active in new[] { false, false, true })
        {
            await SendAsync(HttpMethod.Patch, "Users/" + id, HttpStatusCode.OK, Patch("active", active));
            var stored = await SendAsync(HttpMethod.Get, "Users/" + id, HttpStatusCode.OK);
            if (stored["active"]!.GetValue<bool>() != active || stored["id"]!.ToString() != id)
                throw new InvalidOperationException("Incorrect provisioned user state.");
        }
        Console.WriteLine("Passed SCIM discovery, source isolation from Admin, retry, membership and deactivation lifecycle.");
    }
}
