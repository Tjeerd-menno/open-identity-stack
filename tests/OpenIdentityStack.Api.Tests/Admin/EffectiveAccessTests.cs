using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using SharedKernel;
using Client = OpenIdentityStack.Domain.Applications.Application;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class EffectiveAccessTests(AppHostFixture fixture)
{
    private static readonly string[] Reads = ["applications:read", "users:read", "groups:read", "roles:read", "application-permissions:read"];

    [Fact]
    public async Task InventoryAndExport_RequireEveryReadAndAuditDeniedExports()
    {
        var id = Guid.NewGuid();
        string path = $"/api/admin/applications/resources/{id}/effective-access";
        foreach (string missing in Reads)
        {
            using HttpClient client = await fixture.CreateAuthenticatedClientAsync($"gate-{Guid.NewGuid():N}", "fixture-secret",
                administrativePermissions: Reads.Where(p => p != missing).ToArray());
            using HttpResponseMessage response = await client.GetAsync(path + "?permission=users:read");
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await response.Content.ReadAsStringAsync()).ShouldNotContain("totalCount");
            (await client.PostAsync(path + "/export?permission=users:read&revision=old", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        await fixture.ExecuteDbContextAsync(async db =>
            (await db.AuditLogEntries.CountAsync(e => e.EntityId == id.ToString() && e.Action == "EffectiveAccess.ExportDenied")).ShouldBe(5));
    }

    [Fact]
    public async Task Inventory_MatchesExplorerAndRejectsStaleReportsAfterWithdrawal()
    {
        string ns = "inv-" + Guid.NewGuid().ToString("N")[..10];
        string permission = ns + ":orders:read";
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        ProtectedResource resource = ProtectedResource.Create("urn:" + ns, ns, "Orders", [ns]).Value;
        Client app = Client.Create(ns + "-web", "Web", null, ApplicationProfile.Web, OAuthClientType.Confidential,
            ["authorization_code"], [ns], ["https://example.test/return"], [], true, false, clock).Value;
        Role role = Role.Create(ns + "-reader", null).Value;
        role.SetPermissions([ns + ":orders:*"]);
        Role inactive = Role.Create(ns + "-inactive", null).Value;
        inactive.SetPermissions([permission]);
        inactive.Disable().IsSuccess.ShouldBeTrue();
        User NewUser(string name) => User.CreateFederated($"{name}-{ns}@example.test", name, clock).Value;
        User alice = NewUser("Alice");
        User bob = NewUser("Bob");
        User disabled = NewUser("Disabled");
        disabled.Disable("Suspended", clock).IsSuccess.ShouldBeTrue();
        User excluded = NewUser("Excluded");
        Group group = Group.Create(ns, null, clock).Value;
        group.AddMapping(MappingType.Role, role.Name, null, TokenTarget.AccessToken, clock).IsSuccess.ShouldBeTrue();
        group.AddMember(alice.Id, alice.Id, clock).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(app, resource, role, inactive, alice, bob, disabled, excluded, group,
                RegisteredApplication.Register(ns, "Orders", null, "operator", OwnerType.User,
                    [("orders:read", "Read", null, null), ("orders:write", "Write", null, null)], "operator", clock).Value,
                ClientResourceGrant.Create(app.Id, resource.Id, [permission], []).Value,
                RoleAssignment.Create(alice.Id, role.Id, clock.UtcNow, 60).Value,
                RoleAssignment.ForUser(disabled.Id, role.Id).Value, RoleAssignment.ForUser(excluded.Id, inactive.Id).Value);
            await db.SaveChangesAsync();
            string? approval = (await DirectoryAccess.ResolveAsync(db, group, default)).Fingerprint;
            foreach (string source in (string[])["login", "sync"])
            {
                var directory = new DirectoryGroup
                {
                    Source = ns + "-" + source, DisplayName = "Finance", ExternalId = "finance",
                    FromLogin = source == "login", LocalId = group.Id, ApprovedAccess = approval
                };
                directory.Members.Add(new() { UserId = alice.Id });
                directory.Members.Add(new() { UserId = bob.Id });
                DirectoryAccess.Reconcile(directory);
                db.Add(directory);
            }
            await db.SaveChangesAsync();
        });

        using HttpClient client = await fixture.CreateAuthenticatedClientAsync(ns + "-admin", "fixture-secret", administrativePermissions: Reads);
        string path = $"/api/admin/applications/resources/{resource.Id}/effective-access";
        string query = $"?permission={permission}&applicationId={app.Id.Value}";
        async Task<EffectiveAccessReport> Read(string suffix) => (await client.GetFromJsonAsync<EffectiveAccessReport>(path + query + suffix))!;
        (await client.GetAsync(path + query + "&page=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        EffectiveAccessReport first = await Read("&pageSize=1");
        first.TotalCount.ShouldBe(2);
        EffectiveAccessReport last = await Read("&pageSize=1&page=2&revision=" + first.Revision);
        last.Items.Single().PrincipalId.ShouldNotBe(first.Items.Single().PrincipalId);
        EffectivePrincipal person = (await Read("&expiry=temporary")).Items.Single();
        person.PrincipalId.ShouldBe(alice.Id.Value);
        person.Paths.Select(p => p.Source).ShouldBe(["direct", "manual", "oidc", "scim"]);
        person.Paths.Where(p => p.Directory is not null).Select(p => p.DirectoryGroupId).Distinct().Count().ShouldBe(2);
        (await Read("&principalType=machine")).TotalCount.ShouldBe(0);
        (await client.GetFromJsonAsync<EffectiveAccessReport>(path + $"?permission={ns}:orders:write"))!.TotalCount.ShouldBe(0);
        (await client.GetFromJsonAsync<EffectiveAccessReport>(path + $"?permission={permission}&applicationId={Guid.NewGuid()}"))!.Blocker.ShouldNotBeNull();
        foreach (User user in new[] { alice, bob })
        {
            AccessExplanation explanation = (await client.GetFromJsonAsync<AccessExplanation>(
                $"/api/admin/applications/{app.Id.Value}/resources/{resource.Id}/access-explanation?userId={user.Id.Value}"))!;
            explanation.Permissions.Where(p => p.Included).Select(p => p.Permission).ShouldBe([permission]);
        }

        string export = path + "/export" + query + "&revision=" + first.Revision;
        using HttpResponseMessage download = await client.PostAsync(export, null);
        (await download.Content.ReadFromJsonAsync<EffectiveAccessReport>())!.Items.Count.ShouldBe(2);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(e => e.EntityId == resource.Id.ToString() && e.Action == "EffectiveAccess.Exported")).ShouldBeTrue();
            await db.DirectoryContributions.Where(c => c.GroupId == group.Id &&
                db.DirectoryGroups.Any(g => g.Id == c.ExternalGroupId && g.FromLogin)).ExecuteDeleteAsync();
        });
        (await client.PostAsync(export, null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.GetAsync(path + query + "&revision=" + first.Revision)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Read("&source=oidc")).Items.ShouldBeEmpty();
        (await Read("&source=scim")).TotalCount.ShouldBe(2);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            await db.DirectoryContributions.Where(c => c.GroupId == group.Id).ExecuteDeleteAsync();
        });
        (await Read("")).Items.Single().Paths.Select(p => p.Source).ShouldBe(["direct", "manual"]);
    }
}
