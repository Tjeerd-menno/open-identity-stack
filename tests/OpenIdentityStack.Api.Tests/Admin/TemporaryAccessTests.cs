using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class TemporaryAccessTests(AppHostFixture fixture)
{
    [Fact]
    public async Task HealthCenter_PagesCredentialsAndGrantsIndependently()
    {
        const string path = "/api/admin/identity-health";
        using HttpClient client = await fixture.CreateAuthenticatedClientAsync($"metrics-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["system:metrics", "users:read", "roles:read", "applications:read"]);
        using IServiceScope scope = fixture.CreateScope();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        var owner = new UserId(await fixture.CreateTestUserAsync($"{Guid.NewGuid():N}@example.test", "Operator", $"Aa1!{Guid.NewGuid():N}"));
        Domain.Applications.Application app = Domain.Applications.Application.CreateMachineToMachine(
            $"health-{Guid.NewGuid():N}", "Health", null, ["api"], clock).Value;
        DateTimeOffset now = clock.UtcNow;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            for (int i = 0; i < 21; i++)
            {
                app.AddSecret(Guid.NewGuid().ToString("N"), null, now.AddDays(1), clock).IsSuccess.ShouldBeTrue();
                Role role = Role.Create($"health-{Guid.NewGuid():N}", "Health reviewer", null).Value;
                db.AddRange(role, RoleAssignment.Create(owner, role.Id, now, 60).Value);
            }
            db.Applications.Add(app);
            await db.SaveChangesAsync();
        });

        IdentityHealthReport first = (await client.GetFromJsonAsync<IdentityHealthReport>(path))!;
        first.CredentialCount.ShouldBeGreaterThan(20);
        first.CredentialCount.ShouldBe(first.ExpiredCredentialCount + first.ExpiringCredentialCount);
        first.ExpiringCredentialCount.ShouldBeGreaterThan(20);
        IdentityHealthReport expiring = (await client.GetFromJsonAsync<IdentityHealthReport>(path + "?credentialStatus=expiring&credentialPage=2"))!;
        expiring.CredentialAlerts.ShouldNotBeNull().ShouldNotBeEmpty();
        expiring.CredentialAlerts!.All(item => item.ExpiresAt > expiring.CheckedAt && item.ExpiresAt <= expiring.CheckedAt.AddDays(30)).ShouldBeTrue();
        IdentityHealthReport expired = (await client.GetFromJsonAsync<IdentityHealthReport>(path + "?credentialStatus=expired"))!;
        expired.CredentialAlerts.ShouldNotBeNull().Count.ShouldBe(Math.Min(20, expired.ExpiredCredentialCount));
        expired.CredentialAlerts!.All(item => item.ExpiresAt <= expired.CheckedAt).ShouldBeTrue();
        (await client.GetAsync(path + "?credentialStatus=other")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        first.TemporaryRoles.ShouldBeGreaterThan(20);
        first.CredentialAlerts.ShouldNotBeNull().Count.ShouldBe(20);
        first.TemporaryGrants.ShouldNotBeNull().Count.ShouldBe(20);
        IdentityHealthReport next = (await client.GetFromJsonAsync<IdentityHealthReport>(path + "?credentialPage=2"))!;
        next.TemporaryGrants.ShouldBe(first.TemporaryGrants);
        next.CredentialAlerts.ShouldNotBeNull().ShouldNotBeEmpty();
        next.CredentialAlerts!.Intersect(first.CredentialAlerts!).ShouldBeEmpty();
        IdentityHealthReport grants = (await client.GetFromJsonAsync<IdentityHealthReport>(path + "?grantPage=2"))!;
        grants.CredentialAlerts.ShouldBe(first.CredentialAlerts);
        grants.TemporaryGrants.ShouldNotBeNull().ShouldNotBeEmpty();
        grants.TemporaryGrants!.Intersect(first.TemporaryGrants!).ShouldBeEmpty();
        (await client.GetAsync(path + "?grantPage=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.GetAsync(path + "?credentialPage=-1")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TemporaryGrant_RequiresApprovalCapsTokenAndAllowsEarlyRevocation()
    {
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"admin-{Guid.NewGuid():N}@example.test";
        string recipient = $"operator-{Guid.NewGuid():N}@example.test";
        var adminId = new UserId(await fixture.CreateTestUserAsync(email, "Admin", password));
        Guid userId = await fixture.CreateTestUserAsync(recipient, "Operator", password);
        Role admin = Role.Create($"admin-{Guid.NewGuid():N}", "Admin", null).Value;
        admin.SetPermissions(["*"]);
        Role role = Role.Create($"metrics-{Guid.NewGuid():N}", "Health reviewer", null).Value;
        role.SetPermissions(["system:metrics"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(admin, role, RoleAssignment.ForUser(adminId, admin.Id).Value);
            await db.SaveChangesAsync();
        });

        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, password, ["*"]);
        using HttpClient client = session.Client;
        string path = $"/api/admin/users/{userId}/roles/{role.Id.Value}";
        var request = new { durationMinutes = 5, reason = "Incident 217" };
        using HttpResponseMessage denied = await client.PostAsJsonAsync(path + "/temporary", request);
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.RoleAssignments.AnyAsync(item => item.RoleId == role.Id)).ShouldBeFalse();
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "User.TemporaryRoleDenied" &&
                entry.EntityId == userId.ToString())).ShouldBeTrue();
        });

        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        using HttpResponseMessage granted = await client.PostAsJsonAsync(path + "/temporary", request);
        granted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetStringAsync($"/api/admin/users/{userId}/roles")).ShouldContain("assignedUntil");
        HumanAdministrativeSession operatorSession = await HumanAdministrativeSession.SignInAsync(fixture, recipient, password, ["system:metrics"]);
        using HttpClient reader = operatorSession.Client;
        operatorSession.ExpiresIn.ShouldBeInRange(1L, 300L);
        Guid registration = default;
        await fixture.ExecuteDbContextAsync(async db =>
            registration = (await db.Applications.SingleAsync(a => a.ClientId == operatorSession.ClientId)).Id.Value);
        string inventory = $"/api/admin/applications/resources/{ProtectedResource.AdministrativeResourceId}/effective-access";
        string filter = $"?permission=system:metrics&applicationId={registration}&expiry=temporary";
        EffectiveAccessReport eligible = (await client.GetFromJsonAsync<EffectiveAccessReport>(inventory + filter))!;
        eligible.Items.ShouldContain(item => item.PrincipalId == userId);
        using HttpResponseMessage export = await client.PostAsync(inventory + "/export" + filter + "&revision=" + eligible.Revision, null);
        (await export.Content.ReadFromJsonAsync<EffectiveAccessReport>())!.Items.ShouldContain(item => item.PrincipalId == userId);
        IdentityHealthReport? report = await reader.GetFromJsonAsync<IdentityHealthReport>("/api/admin/identity-health");
        report.ShouldNotBeNull();
        report.TemporaryRoles.ShouldBeGreaterThan(0);
        report.TemporaryGrants.ShouldBeNull();
        report.CredentialAlerts.ShouldBeNull();
        IdentityHealthReport? full = await client.GetFromJsonAsync<IdentityHealthReport>("/api/admin/identity-health");
        full.ShouldNotBeNull();
        full.TemporaryGrants.ShouldNotBeNull().ShouldContain(item => item.UserId == userId && item.Email == recipient);
        full.CredentialAlerts.ShouldNotBeNull();
        report.Checks.Select(item => item.Id).ShouldContain("signing");
        using HttpResponseMessage removed = await client.DeleteAsync(path);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetFromJsonAsync<EffectiveAccessReport>(inventory + filter))!.Items.ShouldNotContain(item => item.PrincipalId == userId);
        using HttpResponseMessage revoked = await reader.GetAsync("/api/admin/identity-health");
        revoked.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task HealthCenter_RequiresMetricsPermission()
    {
        using HttpClient client = await fixture.CreateAuthenticatedClientAsync($"metrics-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["users:read"]);
        using HttpResponseMessage denied = await client.GetAsync("/api/admin/identity-health");
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
