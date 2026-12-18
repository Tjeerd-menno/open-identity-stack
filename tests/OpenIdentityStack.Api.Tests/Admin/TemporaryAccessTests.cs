using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class TemporaryAccessTests(AppHostFixture fixture)
{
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
        IdentityHealthReport? report = await reader.GetFromJsonAsync<IdentityHealthReport>("/api/admin/identity-health");
        report.ShouldNotBeNull();
        report.TemporaryRoles.ShouldBeGreaterThan(0);
        report.Checks.Select(item => item.Id).ShouldContain("signing");
        using HttpResponseMessage removed = await client.DeleteAsync(path);
        removed.StatusCode.ShouldBe(HttpStatusCode.OK);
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
