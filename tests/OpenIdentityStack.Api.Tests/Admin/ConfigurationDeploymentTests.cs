using System.Globalization;
using OpenIdentityStack.TestSupport;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Admin.Client;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Groups;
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
        "application-permissions:write", "roles:read", "roles:write"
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
            return exported;
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
