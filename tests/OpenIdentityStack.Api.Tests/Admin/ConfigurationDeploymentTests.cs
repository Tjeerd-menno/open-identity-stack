using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Regex = System.Text.RegularExpressions.Regex;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Validation;
using OpenIdentityStack.TestSupport;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Admin.Client;
using OpenIdentityStack.Api.Admin.Responses;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;
using Cli = OpenIdentityStack.Configuration.Cli;
using Role = OpenIdentityStack.Domain.Roles.Role;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class ConfigurationDeploymentTests(ITestOutputHelper log)
{
    private static readonly string[] rights =
    [
        "applications:read", "applications:write", "application-permissions:read",
        "application-permissions:write", "roles:read", "roles:write", "roles:assign", "groups:read", "users:read",
        "groups:write", "providers:read", "providers:write",
        OpenIdentityStack.Application.Authorization.Permissions.Applications.ManageCredentials
    ];

    [Fact]
    public async Task Sample_DeploysToTwoCleanInstallations_ThenDetectsAndReconcilesDrift()
    {
        string first = await ExerciseAsync(interrupt: false);
        string second = await ExerciseAsync(interrupt: true);
        second.ShouldBe(first);
    }

    private async Task<string> ExerciseAsync(bool interrupt)
    {
        await using var fixture = new AppHostFixture($"config-{Guid.NewGuid():N}");
        await fixture.InitializeAsync();
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"operator-{Guid.NewGuid():N}@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Deployment operator", password));
        Role role = Role.Create("fixture-deployer", "Deployment operator", null).Value;
        role.SetPermissions(rights);
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        Group owner = Group.Create("Fixture owners", null, clock).Value;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            Role retired = Role.Create("retired-reader", "Retired reader", null).Value;
            retired.Disable().IsSuccess.ShouldBeTrue();
            db.AddRange(owner, role, retired, RoleAssignment.ForUser(user, role.Id).Value);
            await db.SaveChangesAsync();
        });
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, password, rights);
        using HttpClient client = session.Client;
        HttpClient actor = client;
        string manifest = RepositoryFiles.PathTo("contracts", "configuration", "examples", "identity.yaml");
        string group = owner.Id.Value.ToString();
        DirectoryInfo temp = Directory.CreateTempSubdirectory("ois-");
        try
        {
            async Task<string> RunAsync(int expected, params string[] args)
            {
                using var output = new StringWriter(CultureInfo.InvariantCulture);
                using var error = new StringWriter(CultureInfo.InvariantCulture);
                int status = await Cli.Program.RunAsync(["config", .. args], output, error, actor, TestContext.Current.CancellationToken);
                string text = output.ToString();
                foreach (string value in new[] { password, session.ClientSecret, session.RefreshToken, actor.DefaultRequestHeaders.Authorization!.Parameter! })
                {
                    (text + error).Contains(value, StringComparison.Ordinal).ShouldBeFalse();
                }
                status.ShouldBe(expected, error.ToString() + text);
                return text;
            }

            string retiredManifest = Path.Combine(temp.FullName, "retired.yaml");
            await File.WriteAllTextAsync(retiredManifest, (await File.ReadAllTextAsync(manifest))
                .Replace("orders-reader", "retired-reader", StringComparison.Ordinal));
            string retiredPlan = Path.Combine(temp.FullName, "retired.json");
            (await RunAsync(0, "plan", retiredManifest, "--owner-group", group, "--out", retiredPlan))
                .ShouldContain("protected role/retired-reader");
            await RunAsync(1, "apply", retiredManifest, "--owner-group", group, "--plan", retiredPlan);
            await fixture.ExecuteDbContextAsync(async db => (await db.RegisteredApplications.AnyAsync()).ShouldBeFalse());

            string first = Path.Combine(temp.FullName, "first.json");
            await RunAsync(0, "plan", manifest, "--owner-group", group, "--out", first);
            if (interrupt)
            {
                using HttpClient machine = await fixture.CreateAuthenticatedClientAsync("fixture-machine",
                    $"Aa1!{Guid.NewGuid():N}", administrativePermissions: ["application-permissions:write",
                        "application-permissions:read", "applications:read", "roles:read"]);
                actor = machine;
                string denied = await RunAsync(1, "apply", manifest, "--owner-group", group, "--plan", first);
                denied.ShouldContain("failed namespace/orders 403");
                await fixture.ExecuteDbContextAsync(async db =>
                {
                    (await db.RegisteredApplications.AnyAsync()).ShouldBeFalse();
                    (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "CreateApplicationPermissionManifest"
                        && entry.Details == "Denied")).ShouldBeTrue();
                });

                HumanAdministrativeSession limited = await HumanAdministrativeSession.SignInAsync(fixture, email, password,
                    rights.Where(p => p != "roles:write").ToArray());
                using HttpClient limitedClient = limited.Client;
                actor = limitedClient;
                string partial = await RunAsync(1, "apply", manifest, "--owner-group", group, "--plan", first);
                partial.ShouldContain("applied resource/orders.api");
                partial.ShouldContain("failed role/orders-reader 403");
                partial.ShouldContain("pending application/orders-worker");
                actor = client;
                first = Path.Combine(temp.FullName, "resume.json");
                await RunAsync(0, "plan", manifest, "--owner-group", group, "--out", first);
            }
            string result = await RunAsync(0, "apply", manifest, "--owner-group", group, "--plan", first);
            if (interrupt) { result.ShouldContain("skipped namespace/orders"); }
            result.ShouldContain("applied grant/orders-worker/orders.api");
            string exported = await RunAsync(0, "export");
            exported.ShouldBe(await RunAsync(0, "export"));
            Cli.Document.Json(Cli.Document.Parse(exported, false)).ShouldBe(Cli.Document.Json(Cli.Document.Parse(await File.ReadAllTextAsync(manifest), true)));
            string repeat = Path.Combine(temp.FullName, "repeat.json");
            await RunAsync(0, "plan", manifest, "--out", repeat);
            string unchanged = await RunAsync(0, "apply", manifest, "--plan", repeat);
            unchanged.ShouldNotContain("applied");
            unchanged.ShouldContain("skipped grant/orders-worker/orders.api");

            var api = new AdminClient(client);
            Guid worker = (await api.ListApplicationsAsync()).RequireValue().Items.Single(a => a.ClientId == "orders-worker").Id;
            if (!interrupt)
            {
                await VerifyAuthorizationAsync(fixture, client, worker, Cli.Document.Parse(exported, false));
            }
            ResourceGrant grant = (await api.ListGrantsAsync(worker)).RequireValue().Single();
            // Change only the revision. The reviewed plan must still become stale.
            grant = (await api.ConfigureGrantAsync(worker, grant.ResourceId,
                new(grant.DelegatedPermissions, grant.ApplicationPermissions, grant.Revision))).RequireValue();
            await RunAsync(1, "apply", manifest, "--plan", repeat);
            (await api.ConfigureGrantAsync(worker, grant.ResourceId, new([], ["orders:order:read"], grant.Revision))).RequireValue();
            string drift = await RunAsync(2, "diff", manifest);
            drift.ShouldContain("update grant/orders-worker/orders.api");
            drift.ShouldContain("- application orders:order:read");
            drift.ShouldContain("+ application orders:order:process");
            log.WriteLine(drift);
            await RunAsync(1, "apply", manifest, "--plan", repeat, "--confirm-reductions");
            string repair = Path.Combine(temp.FullName, "repair.json");
            await RunAsync(0, "plan", manifest, "--out", repair);
            await RunAsync(1, "apply", manifest, "--plan", repair);
            await RunAsync(0, "apply", manifest, "--plan", repair, "--confirm-reductions");
            await RunAsync(0, "diff", manifest);
            (await RunAsync(0, "export")).ShouldBe(exported);
            await fixture.ExecuteDbContextAsync(async db =>
                (await db.AuditLogEntries.CountAsync(row => row.Action == "ClientResourceGrantChanged")).ShouldBe(5));
            Cli.Manifest revoke = Cli.Document.Parse(exported, false);
            revoke.Grants[1] = revoke.Grants[1] with { ApplicationPermissions = [], Revoke = true };
            string file = Path.Combine(temp.FullName, "revoke.json");
            string review = Path.Combine(temp.FullName, "revoke-plan.json");
            await File.WriteAllTextAsync(file, Cli.Document.Json(revoke));
            await RunAsync(0, "plan", file, "--out", review);
            await RunAsync(1, "apply", file, "--plan", review);
            await RunAsync(0, "apply", file, "--plan", review, "--confirm-reductions");
            (await api.ListGrantsAsync(worker)).RequireValue().ShouldBeEmpty();
            await RunAsync(0, "diff", file);

            Group support = Group.Create("Support", "Old", clock).Value;
            support.AddMapping(MappingType.Role, "orders-reader", null, TokenTarget.AccessToken, clock).IsSuccess.ShouldBeTrue();
            var member = new UserId(await fixture.CreateTestUserAsync($"member-{Guid.NewGuid():N}@example.test", "Group member", password));
            support.AddMember(member, user, clock).IsSuccess.ShouldBeTrue();
            Role alternate = Role.Create("alternate-reader", "Alternate reader", null).Value;
            alternate.SetPermissions(["orders:order:read"]);
            UpstreamProvider provider = UpstreamProvider.Create("workforce", "Old", "https://issuer.example.test", "internal-provider-client").Value;
            provider.SetClientSecret("private-test-value");
            await fixture.ExecuteDbContextAsync(async db =>
            {
                db.AddRange(support, provider, alternate, RoleAssignment.ForUser(member, alternate.Id).Value);
                await db.SaveChangesAsync();
            });
            string metadata = RepositoryFiles.PathTo("contracts", "configuration", "examples", "metadata.yaml");
            string labels = Path.Combine(temp.FullName, "labels.json");
            await RunAsync(0, "plan", metadata, "--out", labels);
            await RunAsync(0, "apply", metadata, "--plan", labels);
            await RunAsync(0, "diff", metadata);
            (await api.UpdateProviderLabelAsync(provider.Id.Value, new(provider.Name, "Stale", 0))).Status.ShouldBe(HttpStatusCode.Conflict);
            (await api.UpdateGroupDescriptionAsync(support.Id.Value, new(support.Name, "Stale", 0))).Status.ShouldBe(HttpStatusCode.Conflict);
            (await client.PutAsJsonAsync($"/api/admin/providers/{provider.Id.Value}/configuration", new
            {
                name = provider.Name, displayName = "Bypass", expectedRevision = 1, trustEmailVerification = true
            })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            string portable = await RunAsync(0, "export", "--include-metadata");
            portable.ShouldContain("Employee sign-in");
            portable.ShouldContain("Customer support team");
            portable.ShouldNotContain("private-test-value");
            portable.ShouldNotContain("internal-provider-client");
            portable.ShouldNotContain("issuer.example.test");
            portable.ShouldNotContain(email);

            OpenIdentityStack.Admin.Client.Role reader = (await api.ListRolesAsync()).RequireValue().Items.Single(r => r.Name == "orders-reader");
            long revision = reader.Revision!.Value;
            var invalid = new UpdateRole(revision, reader.Name, "Must roll back", ["orders:order:read", "orders:order:missing"]);
            (await api.UpdateRoleAsync(reader.Id, invalid)).Status.ShouldBe(HttpStatusCode.BadRequest);
            (await api.UpdateRoleAsync(reader.Id, invalid with { Permissions = ["*"] })).Status.ShouldBe(HttpStatusCode.Forbidden);
            await fixture.ExecuteDbContextAsync(async db =>
            {
                Role current = await db.Roles.SingleAsync(r => r.Name == reader.Name);
                current.DisplayName.ShouldBe(reader.DisplayName);
                current.Revision.ShouldBe(revision);
                (await db.AuditLogEntries.AnyAsync(e => e.Action == "Configuration.Denied" && e.EntityId == reader.Id.ToString())).ShouldBeTrue();
                db.RoleAssignments.Add(RoleAssignment.ForUser(user, current.Id).Value);
                await db.SaveChangesAsync();
            });
            string overlay = Path.Combine(temp.FullName, "overlay.yaml");
            string environment = interrupt ? "production" : "staging";
            await File.WriteAllTextAsync(overlay, $"""
                roles:
                  - name: orders-reader
                    displayName: Reviewed role
                    permissions: []
                applications:
                  - clientId: orders-spa
                    redirectUris: ["https://{environment}.example.test/callback"]
                """);
            string staged = Path.Combine(temp.FullName, "staged.json");
            string preview = await RunAsync(0, "plan", manifest, "--overlay", overlay, "--out", staged);
            preview.ShouldContain("changed principals 1, retained 1");
            preview.ShouldContain("orders-spa/orders.api");
            await RunAsync(1, "apply", manifest, "--overlay", overlay, "--plan", staged);
            (await client.PostAsJsonAsync($"/api/admin/roles/{reader.Id}/permissions", new { permission = "orders:order:process" })).EnsureSuccessStatusCode();
            (await api.UpdateRoleAsync(reader.Id, invalid with { Permissions = [] })).Status.ShouldBe(HttpStatusCode.Conflict);
            await RunAsync(1, "apply", manifest, "--overlay", overlay, "--plan", staged, "--confirm-reductions");
            Guid spa = (await api.ListApplicationsAsync()).RequireValue().Items.Single(a => a.ClientId == "orders-spa").Id;
            (await api.GetApplicationAsync(spa)).RequireValue().RedirectUris.Single().ShouldBe("https://portal.example.test/callback");
            string fresh = Path.Combine(temp.FullName, "fresh.json");
            await RunAsync(0, "plan", manifest, "--overlay", overlay, "--out", fresh);
            await RunAsync(0, "apply", manifest, "--overlay", overlay, "--plan", fresh, "--confirm-reductions");
            await RunAsync(0, "diff", manifest, "--overlay", overlay);
            (await api.GetApplicationAsync(spa)).RequireValue().RedirectUris.Single().ShouldBe($"https://{environment}.example.test/callback");
            UserRolesResponse? assigned = await client.GetFromJsonAsync<UserRolesResponse>($"/api/admin/users/{user.Value}/roles");
            long assignedRevision = assigned!.Roles.Single(r => r.Id == reader.Id).Revision;
            assignedRevision.ShouldBeGreaterThan(revision);
            await fixture.ExecuteDbContextAsync(async db =>
            {
                Role current = await db.Roles.SingleAsync(r => r.Name == reader.Name);
                current.Revision.ShouldBe(assignedRevision);
                (await db.Groups.Include(g => g.Mappings).SingleAsync(g => g.Id == support.Id)).Mappings.Single().Target.ShouldBe(reader.Name);
                current.Permissions.ShouldBeEmpty();
                current.DisplayName.ShouldBe("Reviewed role");
                (await db.RoleAssignments.AnyAsync(a => a.RoleId == current.Id && a.UserId == user)).ShouldBeTrue();
            });
            return portable;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static async Task VerifyAuthorizationAsync(AppHostFixture fixture, HttpClient browser, Guid worker, Cli.Manifest manifest)
    {
        string Example(string file) => RepositoryFiles.ReadAllText("contracts", "configuration", "examples", file);
        var suite = Cli.AuthorizationSuite.Parse(Example("authorization.yaml"), true, manifest);
        var predicted = Cli.AuthorizationReport.Evaluate(manifest, suite);
        predicted.Failed.ShouldBe(0);
        Cli.Manifest widened = Cli.Document.Parse(Example("identity.yaml"), true, Example("widened.yaml"), true);
        var incorrect = Cli.AuthorizationReport.Evaluate(widened, suite);
        incorrect.Failed.ShouldBe(2);
        Guid reader = (await new AdminClient(browser).ListRolesAsync()).RequireValue().Items.Single(r => r.Name == "orders-reader").Id;
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"reader-{Guid.NewGuid():N}@example.test";
        Guid user = await fixture.CreateTestUserAsync(email, "Orders reader", password);
        await fixture.AssignRoleToUserAsync(user, reader);
        using HttpResponseMessage credentials = await browser.PostAsJsonAsync($"/api/admin/applications/{worker}/credentials/client-secrets",
            new { description = "Offline comparison", revokeExisting = true });
        credentials.EnsureSuccessStatusCode();
        string secret = (await credentials.Content.ReadFromJsonAsync<JsonObject>())!["clientSecret"]!.GetValue<string>();
        using HttpClient client = fixture.CreateClient(allowAutoRedirect: false);
        string machine = await fixture.GetAccessTokenAsync("orders-worker", secret, "orders.api");
        string delegated = await GetReaderTokenAsync(client, email, password);
        using IServiceScope scope = fixture.CreateScope();
        OpenIddictValidationService validation = scope.ServiceProvider.GetRequiredService<OpenIddictValidationService>();
        foreach (Cli.CaseResult test in predicted.Cases)
        {
            System.Security.Claims.ClaimsPrincipal principal = await validation.ValidateAccessTokenAsync(test.Principal == "machine" ? machine : delegated);
            string[] issued = principal.FindAll("permission").Select(c => c.Value).Order(StringComparer.Ordinal).ToArray();
            issued.ShouldBe(test.Permissions);
            issued.ShouldNotBe(incorrect.Cases.Single(c => c.Name == test.Name).Permissions);
        }
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.RoleAssignments.Remove(await db.RoleAssignments.SingleAsync(a => a.UserId == new UserId(user)));
            await db.SaveChangesAsync();
        });
    }

    private static async Task<string> GetReaderTokenAsync(HttpClient client, string email, string password)
    {
        static string Field(string page, string name) =>
            WebUtility.HtmlDecode(Regex.Match(page, $"name=\"{name}\"[^>]+value=\"([^\"]+)\"").Groups[1].Value);
        string verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        const string redirect = "https://portal.example.test/callback";
        var request = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = "orders-spa", ["redirect_uri"] = redirect,
            ["scope"] = "openid orders.api", ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        string loginPage = await client.GetStringAsync("/Account/Login");
        using HttpResponseMessage login = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password, ["__RequestVerificationToken"] = Field(loginPage, "__RequestVerificationToken"),
            ["returnUrl"] = "/connect/authorize?" + await new FormUrlEncodedContent(request).ReadAsStringAsync()
        }));
        login.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string consent = await client.GetStringAsync(login.Headers.Location);
        request["consent_action"] = "approve";
        request["consent_ticket"] = Field(consent, "consent_ticket");
        request["__RequestVerificationToken"] = Field(consent, "__RequestVerificationToken");
        using HttpResponseMessage approved = await client.PostAsync("/connect/authorize", new FormUrlEncodedContent(request));
        approved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string code = QueryHelpers.ParseQuery(approved.Headers.Location!.Query)["code"].Single()!;
        using HttpResponseMessage token = await client.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "orders-spa", ["redirect_uri"] = redirect,
            ["code"] = code, ["code_verifier"] = verifier
        }));
        token.EnsureSuccessStatusCode();
        return (await token.Content.ReadFromJsonAsync<JsonObject>())!["access_token"]!.GetValue<string>();
    }
}
