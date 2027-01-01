using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using SharedKernel;
using Client = OpenIdentityStack.Domain.Applications.Application;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class AccessReviewTests(AppHostFixture fixture)
{
    private const string Root = "/api/admin/access-reviews";

    private async Task<(Guid Id, HttpClient Client)> SignInAsync(params string[] permissions)
    {
        string email = $"review-{Guid.NewGuid():N}@example.test";
        const string password = "Test-Review1!Password";
        Guid id = await fixture.CreateTestUserAsync(email, "Reviewer", password);
        Role role = Role.Create($"admin-{id:N}", null).Value;
        role.SetPermissions(permissions);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, RoleAssignment.ForUser(new UserId(id), role.Id).Value);
            await db.SaveChangesAsync();
        });
        return (id, (await HumanAdministrativeSession.SignInAsync(fixture, email, password, permissions)).Client);
    }

    private static async Task<ReviewSummary> CreateAsync(HttpClient client, string scope, Guid targetId, Guid? reviewerId)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(Root, new CreateReview(scope, targetId, DateTimeOffset.UtcNow.AddDays(7), reviewerId, 30));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ReviewSummary>())!;
    }

    [Fact]
    public async Task LaunchOnce_PreservesSnapshot_AndAuditsDeniedRequests()
    {
        (Guid reviewer, HttpClient client) = await this.SignInAsync("*");
        using HttpClient machine = await fixture.CreateAuthenticatedClientAsync($"robot-{Guid.NewGuid():N}", "fixture-secret", administrativePermissions: ["*"]);
        Guid target = await fixture.CreateTestRoleAsync($"review-{Guid.NewGuid():N}");
        await fixture.AssignRoleToUserAsync(reviewer, target);
        (await client.PostAsJsonAsync(Root, new CreateReview("role", target, DateTimeOffset.UtcNow, null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(Root, new CreateReview("group", target, DateTimeOffset.UtcNow.AddDays(1), null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        ReviewSummary draft = await CreateAsync(client, "role", target, null);
        string path = $"{Root}/{draft.Id}";
        var version = new ReviewVersion(draft.Revision);
        (await machine.PostAsJsonAsync(path + "/launch", version)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.GetFromJsonAsync<ReviewPage>(path))!.Review.State.ShouldBe("draft");
        HttpResponseMessage[] launches = await Task.WhenAll(client.PostAsJsonAsync(path + "/launch", version), client.PostAsJsonAsync(path + "/launch", version));
        launches.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        launches.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(1);
        ReviewPage page = (await client.GetFromJsonAsync<ReviewPage>(path))!;
        page.Review.Unassigned.ShouldBe(1);
        page.Review.NextRun.ShouldBe(page.Review.OpenedAt + 30 * 86400);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.RoleAssignments.Remove(await db.RoleAssignments.SingleAsync(a => a.RoleId == new RoleId(target)));
            await db.SaveChangesAsync();
        });
        ReviewReport report = (await client.GetFromJsonAsync<ReviewReport>(path + "/evidence"))!;
        report.Items.Single().Id.ShouldBe(page.Items.Single().Id);
        report.Items.Single().Snapshot.PrincipalId.ShouldBe(reviewer);
        report.Events.Count(e => e.Action == "AccessReview.Opened").ShouldBe(1);
        report.Events.Count(e => e.Action == "AccessReview.Denied").ShouldBe(2);
    }

    [Fact]
    public async Task MachineGrant_RemovalStopsNewTokens_AndRetryCannotDeleteReplacement()
    {
        (Guid reviewer, HttpClient admin) = await this.SignInAsync("*");
        string ns = "orders-" + Guid.NewGuid().ToString("N")[..10];
        string client = ns + "-machine";
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        await fixture.CreateServiceAccountAsync(client, "fixture-secret", [ns]);
        Guid target = Guid.Empty;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            target = (await db.Applications.SingleAsync(a => a.ClientId == client)).Id.Value;
            db.RegisteredApplications.Add(RegisteredApplication.Register(ns, "Orders", null, reviewer.ToString(), OwnerType.User,
                [("invoice:read", "Read", null, null), ("invoice:write", "Write", null, null)], "operator", clock).Value);
            await db.SaveChangesAsync();
        });
        using HttpResponseMessage create = await admin.PostAsJsonAsync("/api/admin/applications/resources",
            new ResourceConfiguration("urn:" + ns, ns, "Orders", [ns]));
        ProtectedResourceDto resource = (await create.Content.ReadFromJsonAsync<ProtectedResourceDto>())!;
        string grant = $"/api/admin/applications/{target}/resource-grants/{resource.Id}";
        var permissions = new ClientResourceGrantConfiguration([], [ns + ":invoice:read", ns + ":invoice:write"]);
        (await admin.PutAsJsonAsync(grant, permissions)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fixture.GetAccessTokenAsync(client, "fixture-secret", ns)).ShouldNotBeNullOrEmpty();
        ReviewSummary draft = await CreateAsync(admin, "application", target, reviewer);
        string path = $"{Root}/{draft.Id}";
        (await admin.PostAsJsonAsync(path + "/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ReviewRow row = (await admin.GetFromJsonAsync<ReviewPage>(path))!.Items.Single();
        row.Snapshot.Permissions.Length.ShouldBe(2);
        string decision = $"{Root}/inbox/{draft.Id}/items/{row.Id}/decision";
        (await admin.PostAsJsonAsync(decision, new ReviewDecision(0, "revoke", "Retired"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAccessTokenAsync(client, "fixture-secret", ns)).ShouldNotBeNullOrEmpty();
        admin.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        string apply = $"{path}/items/{row.Id}/apply";
        (await admin.PostAsJsonAsync(apply, new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using HttpResponseMessage denied = await fixture.CreateClient().PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = client, ["client_secret"] = "fixture-secret", ["scope"] = ns
        }));
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync(grant, permissions)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync(apply, new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fixture.GetAccessTokenAsync(client, "fixture-secret", ns)).ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task MultiPageReview_RejectsReplacedGrantAndPreservesCancelledEvidence()
    {
        (Guid reviewer, HttpClient admin) = await this.SignInAsync("*");
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        Role role = Role.Create($"team-{Guid.NewGuid():N}", null).Value;
        role.SetPermissions(["users:read"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.Roles.Add(role);
            for (int i = 0; i < 26; i++)
            {
                User user = User.CreateFederated($"{Guid.NewGuid():N}@example.test", "Operator " + i, clock).Value;
                db.AddRange(user, RoleAssignment.ForUser(user.Id, role.Id).Value);
            }
            await db.SaveChangesAsync();
        });
        ReviewSummary draft = await CreateAsync(admin, "role", role.Id.Value, reviewer);
        string path = $"{Root}/{draft.Id}";
        (await admin.PostAsJsonAsync(path + "/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ReviewPage first = (await admin.GetFromJsonAsync<ReviewPage>(path))!;
        first.Items.Length.ShouldBe(25);
        ReviewRow row = (await admin.GetFromJsonAsync<ReviewPage>(path + "?page=2"))!.Items.Single();
        string decision = $"{Root}/inbox/{draft.Id}/items/{row.Id}/decision";
        (await admin.PostAsJsonAsync(decision, new ReviewDecision(0, "revoke", "Retired"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var userId = new UserId(row.Snapshot.PrincipalId);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.RoleAssignments.Remove(await db.RoleAssignments.SingleAsync(a => a.RoleId == role.Id && a.UserId == userId));
            await db.SaveChangesAsync();
            db.RoleAssignments.Add(RoleAssignment.ForUser(userId, role.Id).Value);
            await db.SaveChangesAsync();
        });
        admin.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await admin.PostAsJsonAsync($"{path}/items/{row.Id}/apply", new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ReviewSummary progress = (await admin.GetFromJsonAsync<ReviewPage>(path))!.Review;
        progress.Counts["failed"].ShouldBe(1);
        (await admin.PostAsJsonAsync(path + "/complete", new ReviewVersion(progress.Revision))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync(path + "/cancel", new ReviewVersion(progress.Revision))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsJsonAsync(decision, new ReviewDecision(0, "retain", "Cancelled"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ReviewReport report = (await admin.GetFromJsonAsync<ReviewReport>(path + "/evidence"))!;
        report.Review.Counts.Values.Sum().ShouldBe(first.Total);
        report.Items.Length.ShouldBe(26);
        report.Items.Single(i => i.Id == row.Id).Status.ShouldBe("failed");
        await fixture.ExecuteDbContextAsync(async db => (await db.RoleAssignments.CountAsync(a => a.RoleId == role.Id)).ShouldBe(26));
    }

    [Fact]
    public async Task ApplicationOwner_LosesScopeOnTransfer_AndSynchronizedItemsRequireReconciliation()
    {
        (Guid coordinator, HttpClient admin) = await this.SignInAsync("*");
        (Guid ownerId, HttpClient owner) = await this.SignInAsync("applications:read", "users:read", "groups:read", "roles:read", "application-permissions:read");
        string ns = "shop-" + Guid.NewGuid().ToString("N")[..10];
        string permission = ns + ":orders:read";
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        ProtectedResource resource = ProtectedResource.Create("urn:" + ns, ns, "Orders", [ns]).Value;
        Client App(string name) => Client.Create(ns + name, name, null, ApplicationProfile.Web, OAuthClientType.Confidential,
            ["authorization_code"], [ns], ["https://example.test/return"], [], true, false, clock).Value;
        Client app = App("-one");
        Client alternate = App("-two");
        Role role = Role.Create(ns + "-reader", null).Value;
        role.SetPermissions([permission]);
        User user = User.CreateFederated($"{ns}@example.test", "Operator", clock).Value;
        Group group = Group.Create(ns, null, clock).Value;
        group.AddMapping(MappingType.Role, role.Name, null, TokenTarget.AccessToken, clock).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(app, alternate, resource, role, user, group,
                RegisteredApplication.Register(ns, "Orders", null, ownerId.ToString(), OwnerType.User,
                    [("orders:read", "Read", null, null)], "operator", clock).Value,
                ClientResourceGrant.Create(app.Id, resource.Id, [permission], []).Value,
                ClientResourceGrant.Create(alternate.Id, resource.Id, [permission], []).Value);
            await db.SaveChangesAsync();
            var directory = new DirectoryGroup
            {
                Source = ns, DisplayName = "Finance", ExternalId = "finance", LocalId = group.Id,
                ApprovedAccess = (await DirectoryAccess.ResolveAsync(db, group, default)).Fingerprint
            };
            directory.Members.Add(new() { UserId = user.Id });
            DirectoryAccess.Reconcile(directory);
            db.Add(directory);
            await db.SaveChangesAsync();
        });
        ReviewSummary draft = await CreateAsync(admin, "application", app.Id.Value, ownerId);
        string path = $"{Root}/{draft.Id}";
        string inbox = $"{Root}/inbox/{draft.Id}";
        (await owner.PostAsJsonAsync(path + "/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync(path + "/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ReviewRow row = (await owner.GetFromJsonAsync<ReviewPage>(inbox))!.Items.Single();
        row.Snapshot.Source.ShouldBe("scim");
        row.Snapshot.Effects.Length.ShouldBe(2);
        (await owner.GetAsync(path + "/evidence")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            RegisteredApplication registry = await db.RegisteredApplications.SingleAsync(a => a.ApplicationIdentifier == ns);
            registry.TransferOwnership(coordinator.ToString(), OwnerType.User, "operator", clock).IsSuccess.ShouldBeTrue();
            await db.SaveChangesAsync();
        });
        (await owner.GetAsync(inbox)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await owner.GetAsync($"{inbox}/items/{row.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.GetFromJsonAsync<ReviewPage>(path))!.Review.Unassigned.ShouldBe(1);
        (await admin.PostAsJsonAsync($"{path}/items/{row.Id}/assign", new ReviewAssignment(0, coordinator))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.PostAsJsonAsync($"{inbox}/items/{row.Id}/decision", new ReviewDecision(1, "revoke", "No longer in Finance"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string apply = $"{path}/items/{row.Id}/apply";
        (await admin.PostAsJsonAsync(apply, new ReviewVersion(2))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ReviewSummary groupDraft = await CreateAsync(admin, "group", group.Id.Value, coordinator);
        (await admin.PostAsJsonAsync($"{Root}/{groupDraft.Id}/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ReviewRow member = (await admin.GetFromJsonAsync<ReviewPage>($"{Root}/{groupDraft.Id}"))!.Items.Single();
        member.Snapshot.AssignmentId.ShouldBe(row.Snapshot.AssignmentId);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            DirectoryGroup source = await db.DirectoryGroups.Include(g => g.Members).Include(g => g.Contributions).SingleAsync(g => g.Source == ns);
            source.Members.Clear();
            DirectoryAccess.Reconcile(source);
            await db.SaveChangesAsync();
        });
        (await admin.PostAsJsonAsync(apply, new ReviewVersion(2))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await admin.GetFromJsonAsync<ReviewPage>(path))!.Items.Single().Status.ShouldBe("resolved");
        (await admin.PostAsJsonAsync($"{Root}/inbox/{groupDraft.Id}/items/{member.Id}/decision", new ReviewDecision(0, "retain", "Stale"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Decisions_AreScopedAndIdempotent_AndRemovalPreservesIndependentAccess()
    {
        (Guid reviewer, HttpClient client) = await this.SignInAsync("*");
        (Guid other, HttpClient second) = await this.SignInAsync("*");
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        Role role = Role.Create($"orders-{Guid.NewGuid():N}", null).Value;
        role.SetPermissions(["users:read", "roles:read"]);
        User user = User.CreateFederated($"{Guid.NewGuid():N}@example.test", "Operator", clock).Value;
        Group group = Group.Create($"team-{Guid.NewGuid():N}", null, clock).Value;
        group.AddMapping(MappingType.Role, role.Name, null, TokenTarget.AccessToken, clock).IsSuccess.ShouldBeTrue();
        group.AddMember(user.Id, user.Id, clock).IsSuccess.ShouldBeTrue();
        RoleAssignment temporary = RoleAssignment.Create(user.Id, role.Id, clock.UtcNow, 60).Value;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, user, group, temporary);
            await db.SaveChangesAsync();
        });
        ReviewSummary draft = await CreateAsync(client, "role", role.Id.Value, reviewer);
        string path = $"{Root}/{draft.Id}";
        string inbox = $"{Root}/inbox/{draft.Id}";
        (await client.PostAsJsonAsync(path + "/launch", new ReviewVersion(0))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ReviewPage page = (await client.GetFromJsonAsync<ReviewPage>(inbox))!;
        page.Total.ShouldBe(2);
        ReviewRow direct = page.Items.Single(i => i.Snapshot.Source == "direct");
        ReviewRow manual = page.Items.Single(i => i.Snapshot.Source == "manual");
        manual.Snapshot.Permissions.Length.ShouldBe(2);
        manual.Snapshot.Retained.Length.ShouldBe(2);
        string decision = $"{inbox}/items/{manual.Id}/decision";
        var revoke = new ReviewDecision(0, "revoke", "=retire team access");
        (await second.PostAsJsonAsync(decision, revoke)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync($"{path}/items/{direct.Id}/assign", new ReviewAssignment(0, other))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<ReviewPage>(inbox))!.Total.ShouldBe(1);
        (await second.GetFromJsonAsync<ReviewPage>(inbox))!.Total.ShouldBe(1);
        (await client.GetAsync($"{inbox}/items/{direct.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await second.PostAsJsonAsync($"{inbox}/items/{direct.Id}/decision", new ReviewDecision(1, "retain", "Time limited"))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(decision, revoke)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(decision, revoke)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(decision, revoke with { Decision = "retain" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        string apply = $"{path}/items/{manual.Id}/apply";
        (await client.PostAsJsonAsync(apply, new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db => (await db.Set<GroupMembership>().AnyAsync(m => m.GroupId == group.Id)).ShouldBeTrue());
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await client.PostAsJsonAsync(apply, new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(apply, new ReviewVersion(1))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Set<GroupMembership>().AnyAsync(m => m.GroupId == group.Id)).ShouldBeFalse();
            (await db.RoleAssignments.SingleAsync(a => a.RoleId == role.Id)).ExpiresAtUnixSeconds.ShouldBe(temporary.ExpiresAtUnixSeconds);
        });
        ReviewSummary progress = (await client.GetFromJsonAsync<ReviewPage>(path))!.Review;
        (await client.PostAsJsonAsync(path + "/complete", new ReviewVersion(progress.Revision))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(decision, revoke)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        ReviewReport report = (await client.GetFromJsonAsync<ReviewReport>(path + "/evidence"))!;
        report.Review.Counts["resolved"].ShouldBe(1);
        report.Review.Counts["retained"].ShouldBe(1);
        report.Items.Single(i => i.Id == manual.Id).Outcome!.ShouldContain("users:read");
        report.Events.Count(e => e.Action == "AccessReview.Decided").ShouldBe(2);
    }
}
