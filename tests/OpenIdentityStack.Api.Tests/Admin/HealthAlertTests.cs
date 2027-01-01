using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Settings;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;
using SharedKernel;
using Client = OpenIdentityStack.Domain.Applications.Application;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class HealthAlertTests
{
    private const string path = "/api/admin/identity-health/alerts";

    [Theory]
    [InlineData(31, null)]
    [InlineData(30, "30d")]
    [InlineData(14, "14d")]
    [InlineData(7, "7d")]
    [InlineData(1, "7d")]
    [InlineData(0, "expired")]
    [InlineData(-1, "expired")]
    public void Expiry_SelectsOnlyTheCurrentThreshold(int days, string? expected)
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        HealthFindings.Expiry("signing", now.AddDays(days), now)?.Threshold.ShouldBe(expected);
    }

    [Fact]
    public async Task Alerts_PreserveHistoryAndEnforceVisibilityAndApproval()
    {
        await using var fixture = new AppHostFixture($"alerts-{Guid.NewGuid():N}");
        await fixture.InitializeAsync();
        string password = $"Aa1!{Guid.NewGuid():N}";
        const string email = "operator@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Operator", password));
        Role role = Role.Create("health-admin", null).Value;
        role.SetPermissions(["*"]);
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        clock.UtcNow.Returns(now);
        Client app = Client.Create("rotation", "Rotation", null, ApplicationProfile.MachineToMachine, OAuthClientType.Confidential,
            ["client_credentials"], ["orders.api"], [], [], false, false, clock).Value;
        ApplicationCredential old = ApplicationCredential.CreateClientSecret(app.Id, "private-value", "private-description", now.AddDays(4), clock).Value;
        ApplicationCredential next = ApplicationCredential.CreateCertificate(app.Id, "private-thumbprint", null, null, now.AddDays(23), clock).Value;
        Group owners = Group.Create("owners", null, clock).Value;
        RegisteredApplication catalog = RegisteredApplication.Register("orders", "Orders", null, owners.Id.Value.ToString(), OwnerType.Group,
            [("order:read", "Read", null, null)], "operator", clock).Value;
        var review = new AccessReview { State = "open", Scope = "role", Target = "Operator", TargetId = role.Id.Value, DueAt = now.AddDays(-1).ToUnixTimeSeconds() };
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, RoleAssignment.ForUser(user, role.Id).Value, app, old, next, owners, catalog, review);
            await db.SaveChangesAsync();
        });
        using HttpClient client = (await HumanAdministrativeSession.SignInAsync(fixture, email, password, ["*"])).Client;
        using HttpClient limited = await fixture.CreateAuthenticatedClientAsync($"metrics-{Guid.NewGuid():N}", "fixture-secret", administrativePermissions: ["system:metrics"]);
        async Task Collect()
        {
            foreach (string category in HealthFindings.Visibility.Keys)
            {
                using IServiceScope scope = fixture.CreateScope();
                await scope.ServiceProvider.GetRequiredService<HealthCollector>().RunAsync(category, default);
            }
        }
        using IServiceScope setup = fixture.CreateScope();
        await fixture.ExecuteDbContextAsync(async db =>
        {
            AuthenticationSettings? settings = await db.AuthenticationSettings.SingleOrDefaultAsync();
            if (settings is null)
            {
                settings = AuthenticationSettings.CreateDefault(clock);
                db.AuthenticationSettings.Add(settings);
            }
            settings.SetDefaultProvider(UpstreamProviderId.From(Guid.NewGuid()), clock).IsSuccess.ShouldBeTrue();
            db.ProvisioningEvents.Add(new() { Source = "scheduled", Operation = "Apply mapping", Status = 200, Timestamp = now, Reason = "ok", CorrelationId = "test" });
            await db.SaveChangesAsync();
        });
        IConfiguration configuration = setup.ServiceProvider.GetRequiredService<IConfiguration>();
        configuration["Provisioning:Sources:0:Id"] = "scheduled";
        configuration["Provisioning:Sources:0:ApplicationId"] = app.Id.Value.ToString();
        configuration["Provisioning:Sources:0:ExpectedIntervalMinutes"] = "60";
        configuration["Provisioning:Sources:1:Id"] = "login";
        configuration["Provisioning:Sources:1:ProviderId"] = Guid.NewGuid().ToString();
        configuration["Provisioning:Sources:1:Issuer"] = "https://login.example.test";
        configuration["Provisioning:Sources:1:GroupClaim"] = "groups";
        await Collect();
        HealthHistory history = (await client.GetFromJsonAsync<HealthHistory>(path))!;
        history.Observations.ShouldAllBe(s => !s.Unknown);
        history.Deliveries.ShouldBeEmpty();
        history.Findings.Count(f => f.Category == "credentials").ShouldBe(2);
        history.Findings.Single(f => f.Category == "directory").Target.ShouldBe("scheduled");
        history.Findings.Single(f => f.Category == "providers").Severity.ShouldBe("critical");
        history.Findings.Single(f => f.Category == "owners").Target.ShouldBe(catalog.Id.Value.ToString());
        history.Findings.Single(f => f.Category == "reviews").Target.ShouldBe(review.Id.ToString());
        HealthFinding alert = history.Findings.Single(f => f.Target.EndsWith(old.Id.ToString(), StringComparison.Ordinal));
        alert.Threshold.ShouldBe("7d");
        (await client.GetStringAsync(path)).ShouldNotContain("private-");
        (await limited.GetStringAsync(path)).ShouldNotContain(app.Id.Value.ToString());
        (await limited.GetAsync(path + "/notifications")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        string ack = $"{path}/{alert.Id}/acknowledge";
        var current = new { alert.Threshold };
        (await limited.PostAsJsonAsync(ack, current)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsJsonAsync(ack, new { Threshold = "14d" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsJsonAsync(ack, current)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync(ack, current)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var prefs = new HealthPreferences(Guid.Empty, ["credentials"], ["warning"], [], true);
        (await client.PutAsJsonAsync(path + "/notifications", prefs)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        IDateTimeProvider later = Substitute.For<IDateTimeProvider>();
        later.UtcNow.Returns(DateTimeOffset.UtcNow.AddMinutes(6));
        await using WebApplicationFactory<Program> staleHost = fixture.WithWebHostBuilder(b =>
            b.ConfigureTestServices(services => services.AddSingleton(later)));
        using HttpClient stale = staleHost.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = client.BaseAddress! });
        stale.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        stale.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        using HttpResponseMessage expired = await stale.PutAsJsonAsync(path + "/notifications", prefs);
        expired.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await expired.Content.ReadAsStringAsync()).ShouldContain("ReauthenticationRequired");
        (await client.PutAsJsonAsync(path + "/notifications", prefs)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync(path + "/notifications", prefs)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(e => e.Action == "HealthAlert.Denied" && e.EntityId == alert.Id.ToString())).ShouldBeTrue();
            (await db.ApplicationCredentials.SingleAsync(c => c.Id == old.Id)).Revoke(clock).IsSuccess.ShouldBeTrue();
            (await db.Groups.SingleAsync(g => g.Id == owners.Id)).AddMember(user, user, clock).IsSuccess.ShouldBeTrue();
            (await db.AccessReviews.SingleAsync(r => r.Id == review.Id)).State = "cancelled";
            (await db.AuthenticationSettings.SingleAsync()).SetDefaultToLocal(clock).IsSuccess.ShouldBeTrue();
            db.ProvisioningEvents.Add(new() { Source = "scheduled", Operation = "sync", Status = 200, Timestamp = now, Reason = "ok", CorrelationId = "test" });
            await db.SaveChangesAsync();
        });
        await Collect();
        HealthHistory recovered = (await client.GetFromJsonAsync<HealthHistory>(path))!;
        HealthFinding resolved = recovered.Findings.Single(f => f.Id == alert.Id);
        resolved.AcknowledgedBy.ShouldBe(user.Value.ToString());
        resolved.ResolvedAt.ShouldNotBeNull();
        recovered.Findings.Single(f => f.Category == "owners").ResolvedAt.ShouldNotBeNull();
        recovered.Findings.Single(f => f.Category == "reviews").ResolvedAt.ShouldNotBeNull();
        recovered.Findings.Single(f => f.Category == "directory").ResolvedAt.ShouldNotBeNull();
        recovered.Findings.Single(f => f.Category == "providers").ResolvedAt.ShouldNotBeNull();
        recovered.Findings.Single(f => f.Category == "credentials" && f.ResolvedAt == null).Threshold.ShouldBe("30d");
        (await client.GetFromJsonAsync<IdentityHealthReport>("/api/admin/identity-health"))!.Checks.ShouldNotBeEmpty();
    }
}
