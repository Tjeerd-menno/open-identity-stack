using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenIdentityStack.Api.Tests.Authentication;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using System.Security.Cryptography;
using static OpenIdentityStack.Api.Tests.Authentication.CredentialTerminationSequenceTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;
using SharedKernel;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenIdentityStack.Api.Tests.Provisioning;

public sealed class ScimLifecycleTests
{
    private const string Root = "/scim/v2/";
    private const string Core = "urn:ietf:params:scim:schemas:core:2.0:";
    private const string Message = "urn:ietf:params:scim:api:messages:2.0:";
    private const string Secret = "synthetic-client-secret";
    private const string Media = "application/scim+json";

    private static async Task<JsonNode> SendAsync(HttpClient client, HttpMethod method, string path, HttpStatusCode expected, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Root + path);
        if (body is not null) { request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, Media); }
        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(expected, text);
        response.Headers.Contains("X-Correlation-ID").ShouldBeTrue();
        if (expected == HttpStatusCode.NoContent) { return new JsonObject(); }
        response.Content.Headers.ContentType!.MediaType.ShouldBe(Media);
        JsonNode result = JsonNode.Parse(text)!;
        if (!response.IsSuccessStatusCode)
        {
            result["schemas"]![0]!.GetValue<string>().ShouldBe(Message + "Error");
            result["status"]!.GetValue<string>().ShouldBe(((int)expected).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (expected == HttpStatusCode.Created)
        {
            response.Headers.Location!.AbsoluteUri.ShouldBe(result["meta"]!["location"]!.GetValue<string>());
        }
        return result;
    }

    private static object Patch(params object[] changes) => new { schemas = new[] { Message + "PatchOp" }, Operations = changes };
    private static object Replace(string path, object value) => new { op = "Replace", path, value };

    private static async Task AuthenticateAsync(HttpClient client, string name)
    {
        using HttpResponseMessage response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = name, ["client_secret"] = Secret, ["scope"] = "ois.scim"
        }));
        response.EnsureSuccessStatusCode();
        JsonNode token = (await response.Content.ReadFromJsonAsync<JsonNode>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token["access_token"]!.GetValue<string>());
    }

    private static async Task CheckGroupUpdatesAsync(HttpClient client, string firstId, string memberId)
    {
        JsonNode extra = await SendAsync(client, HttpMethod.Post, "Groups", HttpStatusCode.Created,
            new { schemas = new[] { Core + "Group" }, externalId = "review", displayName = "Review" });
        string secondId = extra["id"]!.GetValue<string>();
        var seen = new HashSet<string>();
        for (int index = 1; index <= 2; index++)
        {
            JsonNode page = await SendAsync(client, HttpMethod.Get, $"Groups?startIndex={index}&count=1", HttpStatusCode.OK);
            page["totalResults"]!.GetValue<int>().ShouldBe(2);
            page["startIndex"]!.GetValue<int>().ShouldBe(index);
            seen.Add(page["Resources"]!.AsArray().Single()!["id"]!.GetValue<string>()).ShouldBeTrue();
        }
        seen.SetEquals([firstId, secondId]).ShouldBeTrue();

        // Both changes must survive if both writers succeed. Retry only an explicit conflict.
        string path = "Groups/" + secondId;
        object[] edits = [Patch(Replace("displayName", "Reviewers")),
            Patch(new { op = "Add", path = "members", value = new[] { new { value = memberId } } })];
        async Task<HttpStatusCode> UpdateAsync(object edit)
        {
            using var content = new StringContent(JsonSerializer.Serialize(edit), Encoding.UTF8, Media);
            using HttpResponseMessage response = await client.PatchAsync(Root + path, content);
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                JsonNode error = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                error["detail"]!.GetValue<string>().ShouldContain("retry");
            }
            else { response.StatusCode.ShouldBe(HttpStatusCode.OK); }
            return response.StatusCode;
        }
        HttpStatusCode[] outcomes = await Task.WhenAll(edits.Select(UpdateAsync));
        outcomes.ShouldContain(HttpStatusCode.OK);
        for (int i = 0; i < edits.Length; i++)
        {
            if (outcomes[i] == HttpStatusCode.Conflict)
            {
                await SendAsync(client, HttpMethod.Get, path, HttpStatusCode.OK);
                await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.OK, edits[i]);
            }
        }
        JsonNode updated = await SendAsync(client, HttpMethod.Get, path, HttpStatusCode.OK);
        updated["id"]!.GetValue<string>().ShouldBe(secondId);
        updated["displayName"]!.GetValue<string>().ShouldBe("Reviewers");
        updated["members"]!.AsArray().Single()!["value"]!.GetValue<string>().ShouldBe(memberId);
        await SendAsync(client, HttpMethod.Delete, path, HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task EntraCompatibleLifecycle()
    {
        await using var fixture = new AppHostFixture($"directory-{Guid.NewGuid():N}");
        await fixture.InitializeAsync();
        string[] names = ["north", "south", "reader", "unconfigured"];
        foreach (string name in names) { await fixture.CreateServiceAccountAsync(name, Secret, ["ois.scim"]); }
        const string upstream = "https://issuer.staff.example.test";
        UpstreamProvider provider = UpstreamProvider.Create("staff", "Staff", upstream, "staff-application").Value;
        var config = new Dictionary<string, string?>
        {
            ["Provisioning:Sources:0:ProviderId"] = provider.Id.Value.ToString(),
            ["Provisioning:Sources:0:Issuer"] = upstream,
            ["Provisioning:Sources:3:Id"] = "logins",
            ["Provisioning:Sources:3:ProviderId"] = provider.Id.Value.ToString(),
            ["Provisioning:Sources:3:Issuer"] = upstream,
            ["Provisioning:Sources:3:GroupClaim"] = "groups"
        };
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.UpstreamProviders.Add(provider);
            db.RegisteredApplications.Add(RegisteredApplication.Register("scim", "Provisioning", null, "fixture", OwnerType.User,
                [("users:read", "Find users", null, null), ("users:write", "Provision users", null, null),
                 ("groups:read", "Find groups", null, null), ("groups:write", "Provision groups", null, null)], "fixture", clock).Value);
            ProtectedResource resource = ProtectedResource.Create("urn:ois:scim", "ois.scim", "Provisioning", ["scim"]).Value;
            db.ProtectedResources.Add(resource);
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                Domain.Applications.Application app = await db.Applications.SingleAsync(x => x.ClientId == name);
                if (name != "unconfigured")
                {
                    config[$"Provisioning:Sources:{i}:Id"] = name;
                    config[$"Provisioning:Sources:{i}:ApplicationId"] = app.Id.Value.ToString();
                }
                db.ClientResourceGrants.Add(ClientResourceGrant.Create(app.Id, resource.Id, [], name == "reader" ? ["scim:users:read"]
                    : ["scim:users:read", "scim:users:write", "scim:groups:read", "scim:groups:write"]).Value);
            }
            await db.SaveChangesAsync();
        });
        using var rsa = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(rsa) { KeyId = "test-issuer" };
        var issuer = new FederatedAdministrativeSignInTests.TestIssuer(signingKey, "test");
        using var backchannel = new HttpClient(issuer);
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, settings) => settings.AddInMemoryCollection(config));
            builder.ConfigureTestServices(services => services.PostConfigure<OpenIdConnectOptions>(provider.Name, options =>
            {
                var metadata = new OpenIdConnectConfiguration
                {
                    Issuer = upstream, AuthorizationEndpoint = upstream + "/authorize",
                    TokenEndpoint = upstream + "/token", UserInfoEndpoint = upstream + "/userinfo"
                };
                metadata.SigningKeys.Add(new RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = signingKey.KeyId });
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                options.Backchannel = backchannel;
            }));
        });
        HttpClient Browser() => host.CreateClient(new() { BaseAddress = new Uri("https://issuer.example.com"), AllowAutoRedirect = false });
        async Task LoginAsync(HttpClient browser, bool success)
        {
            using HttpResponseMessage challenge = await browser.GetAsync("/Account/ExternalLogin?provider=staff&returnUrl=%2Fwelcome");
            Dictionary<string, Microsoft.Extensions.Primitives.StringValues> parameters = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
            issuer.Nonce = parameters["nonce"].Single()!;
            using HttpResponseMessage callback = await browser.PostAsync(parameters["redirect_uri"].Single(),
                new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = "upstream-code", ["state"] = parameters["state"].Single()! }));
            using HttpResponseMessage login = await browser.GetAsync(callback.Headers.Location);
            login.StatusCode.ShouldBe(HttpStatusCode.Redirect);
            if (success) { login.Headers.Location!.OriginalString.ShouldBe("/welcome"); }
            else { login.Headers.Location!.OriginalString.ShouldContain("external_auth_failed"); }
        }
        using HttpClient client = host.CreateClient(new() { BaseAddress = new Uri("https://issuer.example.com") });
        await SendAsync(client, HttpMethod.Get, "Schemas", HttpStatusCode.Unauthorized);
        await AuthenticateAsync(client, "unconfigured");
        await SendAsync(client, HttpMethod.Get, "Schemas", HttpStatusCode.Forbidden);
        await AuthenticateAsync(client, "reader");
        await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Forbidden);
        await AuthenticateAsync(client, "north");
        JsonNode discovery = await SendAsync(client, HttpMethod.Get, "ServiceProviderConfig", HttpStatusCode.OK);
        discovery["bulk"]!["supported"]!.GetValue<bool>().ShouldBeFalse();
        discovery["sort"]!["supported"]!.GetValue<bool>().ShouldBeFalse();
        foreach (string route in new[] { "Schemas", "ResourceTypes" })
        {
            (await SendAsync(client, HttpMethod.Get, route, HttpStatusCode.OK))["Resources"]!.AsArray().Count.ShouldBe(2);
        }
        const string lookup = "Users?filter=userName%20eq%20%22alex@example.test%22";
        (await SendAsync(client, HttpMethod.Get, lookup, HttpStatusCode.OK))["totalResults"]!.GetValue<int>().ShouldBe(0);
        (await SendAsync(client, HttpMethod.Get, "Users?filter=unsupported", HttpStatusCode.BadRequest))["scimType"]!.GetValue<string>().ShouldBe("invalidFilter");
        var user = new { schemas = new[] { Core + "User" }, externalId = "operator", userName = "alex@example.test", active = true };
        JsonNode created = await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Created, user);
        string id = created["id"]!.GetValue<string>();
        string path = "Users/" + id;
        created.ToJsonString().ShouldNotContain("password");
        (await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Conflict, user))["scimType"]!.GetValue<string>().ShouldBe("uniqueness");
        (await SendAsync(client, HttpMethod.Get, lookup, HttpStatusCode.OK))["Resources"]![0]!["id"]!.GetValue<string>().ShouldBe(id);
        await AuthenticateAsync(client, "south");
        JsonNode foreign = await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Created,
            new { schemas = new[] { Core + "User" }, externalId = "operator", userName = "outside@example.test" });
        string foreignId = foreign["id"]!.GetValue<string>();
        foreignId.ShouldNotBe(id);
        await SendAsync(client, HttpMethod.Get, path, HttpStatusCode.NotFound);
        await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.NotFound, Patch(Replace("active", false)));
        await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Conflict, user);
        await AuthenticateAsync(client, "north");
        await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.BadRequest, Patch(Replace("active", false), Replace("password", "ignored")));
        (await SendAsync(client, HttpMethod.Get, path, HttpStatusCode.OK))["active"]!.GetValue<bool>().ShouldBeTrue();
        var subject = new UserId(Guid.Parse(id));
        Guid profileRevision = Guid.Empty;
        await fixture.ExecuteDbContextAsync(async db =>
            profileRevision = (await db.Users.FindAsync(subject))!.ProfileRevision);
        await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.OK, Patch(Replace("userName", "new-name"), Replace("displayName", "Alex")));
        await fixture.ExecuteDbContextAsync(async db =>
            (await db.Users.FindAsync(subject))!.ProfileRevision.ShouldNotBe(profileRevision));
        var group = new { schemas = new[] { Core + "Group" }, externalId = "staff", displayName = "Team" };
        string groupPath = "Groups/" + (await SendAsync(client, HttpMethod.Post, "Groups", HttpStatusCode.Created, group))["id"]!.GetValue<string>();
        var add = new { op = "Add", path = "members", value = new[] { new { value = id } } };
        await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.BadRequest,
            Patch(add, new { op = "add", path = "members", value = new[] { new { value = foreignId } } }));
        await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.BadRequest, Patch(add, Replace("members", new[] { new { value = Guid.NewGuid() } })));
        (await SendAsync(client, HttpMethod.Get, groupPath, HttpStatusCode.OK))["members"]!.AsArray().Count.ShouldBe(0);
        (await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.OK, Patch(add, add, Replace("displayName", "Team 2"))))["members"]!.AsArray().Count.ShouldBe(1);
        (await SendAsync(client, HttpMethod.Get, "Groups?filter=displayName%20eq%20%22Team%202%22&excludedAttributes=members", HttpStatusCode.OK))
            ["Resources"]![0]!["members"].ShouldBeNull();
        using HttpClient browser = Browser();
        issuer.AdditionalClaims["groups"] = new[] { "engineering" };
        await LoginAsync(browser, true);
        var uid = new UserId(Guid.Parse(id));
        async Task<bool> HasRoleAsync()
        {
            using IServiceScope scope = host.Services.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<IGetUserEffectiveRolesQueryHandler>().HandleAsync(uid))
                .Value.Any(x => x.Name == "directory-reader");
        }
        (await HasRoleAsync()).ShouldBeFalse();
        const string adminEmail = "reviewer@example.test";
        const string password = "Password123!@#";
        Guid adminId = await fixture.CreateTestUserAsync(adminEmail, "Reviewer", password);
        Group local = Group.Create("North operations", null, clock).Value;
        Group protectedGroup = Group.Create("Control", null, clock).Value;
        Guid loginGroup = Guid.Empty;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            Role authority = Role.Create("fixture-reviewer", "Reviewer", null).Value;
            authority.SetPermissions(["*"]);
            Role reader = Role.Create("directory-reader", "Reader", null).Value;
            reader.SetPermissions(["users:read"]);
            db.Roles.AddRange(authority, reader);
            db.RoleAssignments.Add(RoleAssignment.Create(new UserId(adminId), authority.Id, DateTimeOffset.UtcNow).Value);
            local.AddMapping(MappingType.Role, reader.Name, null, TokenTarget.AccessToken, clock);
            protectedGroup.AddMapping(MappingType.Role, authority.Id.Value.ToString(), null, TokenTarget.AccessToken, clock);
            db.Groups.AddRange(local, protectedGroup);
            loginGroup = (await db.DirectoryGroups.SingleAsync(x => x.Source == "logins")).Id;
            await db.SaveChangesAsync();
        });
        await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Conflict,
            new { schemas = new[] { Core + "User" }, externalId = "other", userName = adminEmail });
        using HttpClient reviewer = Browser();
        await HumanAdministrativeSession.SignInAsync(fixture, adminEmail, password, ["*"], reviewer);
        reviewer.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        string mapping = "/api/admin/provisioning/" + groupPath.Split('/')[1];
        async Task<JsonNode> PreviewAsync(string url, Guid? target)
        {
            using HttpResponseMessage response = await reviewer.PostAsJsonAsync(url + "/preview", new { localGroupId = target });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<JsonNode>())!;
        }
        async Task ApplyAsync(string url, JsonNode preview, Guid? target, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using HttpResponseMessage response = await reviewer.PostAsJsonAsync(url + "/apply", new { localGroupId = target, revision = preview["revision"]!.GetValue<string>() });
            response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync());
        }
        JsonNode inventory = (await reviewer.GetFromJsonAsync<JsonNode>("/api/admin/provisioning"))!;
        inventory["groups"]!.AsArray().Count.ShouldBe(2);
        JsonNode blocked = await PreviewAsync(mapping, protectedGroup.Id.Value);
        blocked["conflict"]!.ToString().ShouldContain("Unrestricted");
        await ApplyAsync(mapping, blocked, protectedGroup.Id.Value, HttpStatusCode.Conflict);
        JsonNode plan = await PreviewAsync(mapping, local.Id.Value);
        plan["changes"]![0]!["added"]![0]!.GetValue<string>().ShouldBe("users:read");
        (await HasRoleAsync()).ShouldBeFalse();
        using HttpClient machine = await fixture.CreateAuthenticatedClientAsync("robot", Secret);
        (await machine.PostAsJsonAsync(mapping + "/apply", new { localGroupId = local.Id.Value })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using HttpClient partial = await fixture.CreateAuthenticatedClientAsync("partial", Secret, administrativePermissions: ["users:read"]);
        using HttpResponseMessage forbidden = await partial.PostAsJsonAsync(mapping + "/apply", new { localGroupId = local.Id.Value });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        string deniedId = forbidden.Headers.GetValues("X-Correlation-ID").Single();
        JsonNode denial = (await reviewer.GetFromJsonAsync<JsonNode>("/api/admin/provisioning/history?source=north&correlation=" + deniedId))!;
        denial["events"]!.AsArray().Count.ShouldBe(1);
        await ApplyAsync(mapping, plan, local.Id.Value);
        (await HasRoleAsync()).ShouldBeTrue();
        await ApplyAsync(mapping, plan, local.Id.Value, HttpStatusCode.Conflict);

        // A second source can use the same external ID and name without inheriting the mapping.
        using HttpClient south = Browser();
        await AuthenticateAsync(south, "south");
        JsonNode twin = await SendAsync(south, HttpMethod.Post, "Groups", HttpStatusCode.Created,
            new { schemas = new[] { Core + "Group" }, externalId = "staff", displayName = "Team 2" });
        string northId = groupPath.Split('/')[1];
        string southId = twin["id"]!.GetValue<string>();
        southId.ShouldNotBe(northId);
        await SendAsync(south, HttpMethod.Get, groupPath, HttpStatusCode.NotFound);
        async Task CheckMappingAsync(string northName)
        {
            JsonNode current = (await reviewer.GetFromJsonAsync<JsonNode>("/api/admin/provisioning"))!;
            JsonArray groups = current["groups"]!.AsArray();
            JsonNode northGroup = groups.Single(g => g!["id"]!.ToString() == northId)!;
            JsonNode southGroup = groups.Single(g => g!["id"]!.ToString() == southId)!;
            northGroup["source"]!.ToString().ShouldBe("north");
            northGroup["displayName"]!.ToString().ShouldBe(northName);
            northGroup["localGroupId"]!.GetValue<Guid>().ShouldBe(local.Id.Value);
            southGroup["source"]!.ToString().ShouldBe("south");
            southGroup["displayName"]!.ToString().ShouldBe("Team 2");
            southGroup["localGroupId"].ShouldBeNull();
            (await HasRoleAsync()).ShouldBeTrue();
        }
        await CheckMappingAsync("Team 2");
        await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.OK, Patch(Replace("displayName", "Renamed team")));
        await CheckMappingAsync("Renamed team");
        await CheckGroupUpdatesAsync(client, northId, id);

        // A direct wildcard covers the narrower directory grant in both directions.
        Role wildcard = Role.Create("direct-users", "Direct", null).Value;
        wildcard.SetPermissions(["users:*"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.Roles.Add(wildcard);
            db.RoleAssignments.Add(RoleAssignment.ForUser(uid, wildcard.Id).Value);
            await db.SaveChangesAsync();
        });
        JsonNode coveredRemoval = await PreviewAsync(mapping, null);
        coveredRemoval["changes"]![0]!["removed"]!.AsArray().ShouldBeEmpty();
        coveredRemoval["changes"]![0]!["retained"]!.AsArray().Select(key => key!.ToString()).ShouldContain("users:read");
        await ApplyAsync(mapping, coveredRemoval, null);
        JsonNode coveredAddition = await PreviewAsync(mapping, local.Id.Value);
        coveredAddition["changes"]![0]!["added"]!.AsArray().ShouldBeEmpty();
        coveredAddition["changes"]![0]!["retained"]!.AsArray().Select(key => key!.ToString()).ShouldContain("users:read");
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.RoleAssignments.Remove(await db.RoleAssignments.SingleAsync(a => a.UserId == uid && a.RoleId == wildcard.Id));
            await db.SaveChangesAsync();
        });
        await ApplyAsync(mapping, coveredAddition, local.Id.Value, HttpStatusCode.Conflict);
        await ApplyAsync(mapping, await PreviewAsync(mapping, local.Id.Value), local.Id.Value);
        // Simulate drift without editing the directory's authoritative membership.
        await fixture.ExecuteDbContextAsync(async db => { await db.DirectoryContributions.ExecuteDeleteAsync(); });
        (await HasRoleAsync()).ShouldBeFalse();
        await ApplyAsync(mapping, await PreviewAsync(mapping, local.Id.Value), local.Id.Value);
        (await HasRoleAsync()).ShouldBeTrue();
        string loginMapping = "/api/admin/provisioning/" + loginGroup;
        await ApplyAsync(loginMapping, await PreviewAsync(loginMapping, local.Id.Value), local.Id.Value);
        using (HttpClient repeat = Browser()) { await LoginAsync(repeat, true); }
        // Only the login mapping is reapproved after a role change. Removing the
        // stale SCIM mapping must preserve both currently granted permissions.
        await fixture.ExecuteDbContextAsync(async db =>
        {
            Role reader = await db.Roles.SingleAsync(r => r.Name == "directory-reader");
            reader.SetPermissions(["users:read", "users:write"]);
            await db.SaveChangesAsync();
        });
        (await HasRoleAsync()).ShouldBeFalse();
        await ApplyAsync(loginMapping, await PreviewAsync(loginMapping, local.Id.Value), local.Id.Value);
        JsonNode staleRemoval = await PreviewAsync(mapping, null);
        staleRemoval["changes"]![0]!["removed"]!.AsArray().ShouldBeEmpty();
        staleRemoval["changes"]![0]!["retained"]!.AsArray().Count.ShouldBe(2);
        JsonNode liveRemoval = await PreviewAsync(loginMapping, null);
        liveRemoval["changes"]![0]!["removed"]!.AsArray().Count.ShouldBe(2);
        await ApplyAsync(mapping, staleRemoval, null);
        (await HasRoleAsync()).ShouldBeTrue();
        await ApplyAsync(mapping, await PreviewAsync(mapping, local.Id.Value), local.Id.Value);
        issuer.AdditionalClaims["hasgroups"] = true;
        using (HttpClient incomplete = Browser()) { await LoginAsync(incomplete, false); }
        issuer.AdditionalClaims.Clear();
        using (HttpClient missing = Browser()) { await LoginAsync(missing, false); }
        await fixture.ExecuteDbContextAsync(async db => (await db.DirectoryContributions.CountAsync()).ShouldBe(2));
        issuer.AdditionalClaims["groups"] = Array.Empty<string>();
        using (HttpClient empty = Browser()) { await LoginAsync(empty, true); }
        await fixture.ExecuteDbContextAsync(async db => (await db.DirectoryContributions.CountAsync()).ShouldBe(1));
        (await HasRoleAsync()).ShouldBeTrue();
        JsonNode history = (await reviewer.GetFromJsonAsync<JsonNode>("/api/admin/provisioning/history?source=logins"))!;
        history["events"]!.AsArray().Any(x => x!["status"]!.GetValue<int>() == 403).ShouldBeTrue();
        history.ToJsonString().ShouldNotContain(Secret);
        const string rp = "interactive-client";
        const string rpSecret = "sequence-client-secret";
        await fixture.CreateServiceAccountAsync(rp, rpSecret, ["openid", "offline_access"],
            ["authorization_code", "refresh_token"], ["https://localhost/callback"]);
        (string code, string verifier) = await ObtainCodeAsync(browser, rp);
        using HttpResponseMessage exchange = await ExchangeCodeAsync(browser, rp, code, verifier);
        exchange.EnsureSuccessStatusCode();
        JsonNode tokens = (await exchange.Content.ReadFromJsonAsync<JsonNode>())!;
        string access = tokens["access_token"]!.GetValue<string>();
        string refresh = tokens["refresh_token"]!.GetValue<string>();
        using HttpClient bearer = Browser();
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        (await bearer.GetAsync("/connect/userinfo")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.OK, Patch(new { op = "Remove", path = $"members[value eq \"{id}\"]" }));
        (await SendAsync(client, HttpMethod.Get, groupPath, HttpStatusCode.OK))["members"]!.AsArray().Count.ShouldBe(0);
        (await HasRoleAsync()).ShouldBeFalse();
        await SendAsync(client, HttpMethod.Patch, groupPath, HttpStatusCode.OK, Patch(add));
        await fixture.ExecuteDbContextAsync(async db =>
        {
            Group manual = await db.Groups.Include(x => x.Memberships).SingleAsync(x => x.Id == local.Id);
            manual.AddMember(uid, new UserId(adminId), clock);
            await db.SaveChangesAsync();
        });
        JsonNode disable = await PreviewAsync(mapping, null);
        disable["changes"]![0]!["retained"]![0]!.GetValue<string>().ShouldBe("users:read");
        await ApplyAsync(mapping, disable, null);
        await SendAsync(client, HttpMethod.Delete, groupPath, HttpStatusCode.NoContent);
        (await HasRoleAsync()).ShouldBeTrue();
        Guid session = await fixture.CreateSessionAsync(Guid.Parse(id));
        foreach (bool active in new[] { false, false, true })
        {
            await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.OK, Patch(Replace("active", active)));
            if (!active)
            {
                (await reviewer.PostAsJsonAsync($"/api/admin/users/{id}/enable", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                using HttpClient disabled = Browser();
                await LoginAsync(disabled, false);
                (await bearer.GetAsync("/connect/userinfo")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            }
            await fixture.ExecuteDbContextAsync(async db =>
            {
                (await db.UserSessions.SingleAsync(x => x.Id == new Domain.Common.SessionId(session))).Status.ShouldBe(SessionStatus.Revoked);
                (await db.DirectoryUsers.Include(x => x.Account).SingleAsync(x => x.UserId == uid)).Account.CanAuthenticate().ShouldBe(active);
            });
        }
        (await bearer.GetAsync("/connect/userinfo")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using HttpResponseMessage introspection = await browser.PostAsync("/connect/introspect", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = rp, ["client_secret"] = rpSecret, ["token"] = access
        }));
        (await introspection.Content.ReadFromJsonAsync<JsonNode>())!["active"]!.GetValue<bool>().ShouldBeFalse();
        using HttpResponseMessage refreshed = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = rp, ["client_secret"] = rpSecret, ["grant_type"] = "refresh_token", ["refresh_token"] = refresh
        }));
        refreshed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage silent = await browser.GetAsync(await BuildAuthorizeUrlAsync(rp, "none"));
        QueryHelpers.ParseQuery(silent.Headers.Location!.Query)["error"].ToString().ShouldBe("login_required");
        await fixture.DisableUserAsync(Guid.Parse(id));
        await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.OK, Patch(Replace("active", false)));
        await SendAsync(client, HttpMethod.Patch, path, HttpStatusCode.OK, Patch(Replace("active", true)));
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.DirectoryUsers.Include(x => x.Account).SingleAsync(x => x.UserId == uid)).Account.Status.ShouldBe(UserStatus.Disabled);
            (await db.AuditLogEntries.AnyAsync(e => e.Action == "Provisioning.Denied" && e.EntityId == "north")).ShouldBeTrue();
        });
        (await reviewer.DeleteAsync("/api/admin/users/" + id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        JsonNode second = await SendAsync(client, HttpMethod.Post, "Users", HttpStatusCode.Created,
            new { schemas = new[] { Core + "User" }, externalId = "second", userName = "second@example.test" });
        JsonNode firstPage = await SendAsync(client, HttpMethod.Get, "Users?startIndex=1&count=1", HttpStatusCode.OK);
        JsonNode secondPage = await SendAsync(client, HttpMethod.Get, "Users?startIndex=2&count=1", HttpStatusCode.OK);
        firstPage["totalResults"]!.GetValue<int>().ShouldBe(2);
        new[] { firstPage["Resources"]![0]!["id"]!.ToString(), secondPage["Resources"]![0]!["id"]!.ToString() }
            .Order(StringComparer.Ordinal).ShouldBe(new[] { id, second["id"]!.ToString() }.Order(StringComparer.Ordinal));
        var concurrent = new { schemas = new[] { Core + "User" }, externalId = "racing", userName = "racing@example.test" };
        HttpResponseMessage[] outcomes = await Task.WhenAll(client.PostAsJsonAsync(Root + "Users", concurrent), client.PostAsJsonAsync(Root + "Users", concurrent));
        try
        {
            outcomes.Count(x => x.StatusCode == HttpStatusCode.Created).ShouldBe(1);
            outcomes.Count(x => x.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        }
        finally { foreach (HttpResponseMessage outcome in outcomes) { outcome.Dispose(); } }
        await SendAsync(client, HttpMethod.Delete, path, HttpStatusCode.NoContent);
        await SendAsync(client, HttpMethod.Get, path, HttpStatusCode.NotFound);
        (await SendAsync(client, HttpMethod.Put, path, HttpStatusCode.OK, user))["id"]!.GetValue<string>().ShouldBe(id);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Applications.SingleAsync(x => x.ClientId == "north")).Disable(clock);
            await db.SaveChangesAsync();
        });
        await SendAsync(client, HttpMethod.Get, "ResourceTypes", HttpStatusCode.Forbidden);
    }
}
