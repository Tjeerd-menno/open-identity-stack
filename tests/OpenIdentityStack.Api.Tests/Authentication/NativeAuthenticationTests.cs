using SharedKernel;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Api.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Tests.Authentication;

public sealed partial class InteractiveFeaturesTests
{
    internal static string Code(string key, int offset) => TestSupport.FixtureAuthenticator.Code(key, offset);

    internal static string DisplayedKey(string html) => Regex.Match(html, "<code>([A-Z0-9]+)</code>",
        RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;

    private async Task<string> StartAsync(HttpClient client, string email, bool factor)
    {
        string login = await client.GetStringAsync("/Account/Login");
        using HttpResponseMessage response = await PostAsync(client, "/Account/Login", login, ("Email", email),
            ("Password", this.password), ("UseAuthenticator", factor ? "true" : "false"));
        response.StatusCode.ShouldBe(factor ? HttpStatusCode.OK : HttpStatusCode.Redirect);
        if (factor)
        {
            response.Headers.GetValues("Set-Cookie").ShouldAllBe(value => !value.StartsWith("op_session=", StringComparison.Ordinal));
        }
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<string> EnrollAsync(HttpClient client, string email)
    {
        await this.StartAsync(client, email, false);
        string form = await client.GetStringAsync("/Account/Authenticator");
        form.ShouldContain("autocomplete=\"current-password\" required");
        using HttpResponseMessage setup = await PostAsync(client, "/Account/Authenticator", form,
            ("operation", "enroll"), ("password", this.password));
        setup.StatusCode.ShouldBe(HttpStatusCode.OK);
        string html = await setup.Content.ReadAsStringAsync();
        html.ShouldContain("data:image/png;base64,");
        string key = DisplayedKey(html);
        key.ShouldNotBeEmpty();
        using HttpResponseMessage confirmed = await PostAsync(client, "/Account/Authenticator/Verify", html, ("code", Code(key, -1)));
        confirmed.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return key;
    }

    [Fact]
    public async Task AssistedRecovery_StaleAuthorityRollsBackReplacement()
    {
        var owner = new UserId(await fixture.CreateTestUserAsync($"assisted-{Guid.NewGuid():N}@example.test", "Operator", this.password));
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(_ => { });
        using IServiceScope scope = host.Services.CreateScope();
        OpenIdentityStackDbContext db = scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>();
        CancellationToken ct = TestContext.Current.CancellationToken;
        string original = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        db.FactorRecoveryCodes.Add(new FactorRecoveryCode { Id = original, UserId = owner, SecurityVersion = 1 });
        await db.SaveChangesAsync(ct);
        await scope.ServiceProvider.GetRequiredService<IAdministrativeAuthoritySnapshot>().CaptureAsync(ct);
        await fixture.CreateTestRoleAsync($"changed-{Guid.NewGuid():N}");
        await using (Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.FactorRecoveryCodes.Where(row => row.UserId == owner).ExecuteDeleteAsync(ct);
            db.LocalChallenges.Add(new LocalChallenge
            {
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), UserId = owner,
                SecurityVersion = 1, Purpose = "assisted", Created = 1, Expires = 301
            });
            await Should.ThrowAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(ct));
        }
        (await db.FactorRecoveryCodes.AnyAsync(row => row.Id == original, ct)).ShouldBeTrue();
        (await db.LocalChallenges.AnyAsync(row => row.UserId == owner, ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task FreshLogin_AcceptsTheFormAfterClearingThePreviousSession()
    {
        string email = $"fresh-{Guid.NewGuid():N}@example.test";
        await fixture.CreateTestUserAsync(email, "Fresh sign-in", this.password);
        using HttpClient client = fixture.CreateClient(false);
        await this.StartAsync(client, email, false);
        string form = await client.GetStringAsync("/Account/Login?fresh=true");
        using HttpResponseMessage submitted = await PostAsync(client, "/Account/Login", form,
            ("Email", email), ("Password", this.password));
        submitted.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task ProductionLimits_AllowEnrollmentAndRecoveryButStillLimitPasswordAttempts()
    {
        IHostEnvironment production = Substitute.For<IHostEnvironment>();
        production.EnvironmentName.Returns(Environments.Production);
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IConfigureOptions<RateLimiterOptions>>();
                services.AddConfiguredRateLimiting(production);
            }));
        using HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
            { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        string email = $"budget-{Guid.NewGuid():N}@example.test";
        await fixture.CreateTestUserAsync(email, "Production budgets", this.password);
        const string verify = "/Account/Authenticator/Verify";
        string key = await this.EnrollAsync(client, email);
        string challenge = await this.StartAsync(client, email, true);
        using HttpResponseMessage verified = await PostAsync(client, verify, challenge, ("code", Code(key, 0)));
        verified.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string options = await client.GetStringAsync("/Account/Authenticator");
        options.ShouldNotContain("type=\"submit\"");
        options.ShouldContain("href=\"?operation=codes\"");
        string manage = await client.GetStringAsync("/Account/Authenticator?operation=codes");
        manage.ShouldContain("name=\"operation\" value=\"codes\"");
        manage.ShouldContain("autocomplete=\"current-password\" required");
        using HttpResponseMessage codes = await PostAsync(client, "/Account/Authenticator", manage,
            ("operation", "codes"), ("password", this.password));
        codes.StatusCode.ShouldBe(HttpStatusCode.OK);
        string recovery = DisplayedKey(await codes.Content.ReadAsStringAsync());
        using HttpClient other = host.CreateClient(new WebApplicationFactoryClientOptions
            { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        string next = await this.StartAsync(other, email, true);
        using HttpResponseMessage replacement = await PostAsync(other, verify, next, ("operation", "recover"), ("code", recovery));
        replacement.StatusCode.ShouldBe(HttpStatusCode.OK);
        string setup = await replacement.Content.ReadAsStringAsync();
        using HttpResponseMessage replaced = await PostAsync(other, verify, setup, ("code", Code(DisplayedKey(setup), 0)));
        replaced.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await this.StartAsync(other, email, true);
        await this.StartAsync(other, email, true);
        string login = await other.GetStringAsync("/Account/Login");
        using HttpResponseMessage limited = await PostAsync(other, "/Account/Login", login, ("Email", email), ("Password", this.password));
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Authenticator_RequiresOneUseProofAndRecoveryOnlyReplacesTheFactor()
    {
        const string verify = "/Account/Authenticator/Verify";
        string email = $"totp-{Guid.NewGuid():N}@example.test";
        Guid user = await fixture.CreateTestUserAsync(email, "Authenticator user", this.password);
        using HttpClient first = fixture.CreateClient(false);
        using HttpClient second = fixture.CreateClient(false);
        string key = await this.EnrollAsync(first, email);
        string cancel = await this.StartAsync(first, email, true);
        using HttpResponseMessage cancelled = await PostAsync(first, verify, cancel, ("operation", "cancel"));
        cancelled.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpResponseMessage replay = await PostAsync(first, verify, cancel, ("code", Code(key, 0)));
        replay.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string expired = await this.StartAsync(first, email, true);
        using HttpResponseMessage wrong = await PostAsync(first, verify, expired, ("code", Code(key, -8)));
        wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string a = await this.StartAsync(first, email, true);
        string b = await this.StartAsync(second, email, true);
        string valid = Code(key, 0);
        HttpResponseMessage[] results = await Task.WhenAll(PostAsync(first, verify, a, ("code", valid)),
            PostAsync(second, verify, b, ("code", valid)));
        results.Count(response => response.StatusCode == HttpStatusCode.Redirect).ShouldBe(1);
        results.Count(response => response.StatusCode == HttpStatusCode.BadRequest).ShouldBe(1);
        HttpClient winner = results[0].StatusCode == HttpStatusCode.Redirect ? first : second;
        string manage = await winner.GetStringAsync("/Account/Authenticator?operation=codes");
        async Task<string> GenerateAsync()
        {
            using HttpResponseMessage response = await PostAsync(winner, "/Account/Authenticator", manage,
                ("operation", "codes"), ("password", this.password));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            return DisplayedKey(await response.Content.ReadAsStringAsync());
        }
        string obsolete = await GenerateAsync();
        string code = await GenerateAsync();
        code.Length.ShouldBe(32);
        (await winner.GetStringAsync("/Account/Authenticator")).ShouldContain("8 recovery codes");
        using HttpClient third = fixture.CreateClient(false);
        using HttpClient fourth = fixture.CreateClient(false);
        string old = await this.StartAsync(third, email, true);
        using HttpResponseMessage rejected = await PostAsync(third, verify, old, ("operation", "recover"), ("code", obsolete));
        rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string c = await this.StartAsync(third, email, true);
        string d = await this.StartAsync(fourth, email, true);
        HttpResponseMessage[] recoveries = await Task.WhenAll(
            PostAsync(third, verify, c, ("operation", "recover"), ("code", code)),
            PostAsync(fourth, verify, d, ("operation", "recover"), ("code", code)));
        recoveries.Count(response => response.StatusCode == HttpStatusCode.BadRequest).ShouldBe(1);
        HttpResponseMessage replacement = recoveries.Single(response => response.StatusCode == HttpStatusCode.OK);
        HttpClient restricted = replacement == recoveries[0] ? third : fourth;
        (await restricted.GetAsync("/Account/Authenticator")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string setup = await replacement.Content.ReadAsStringAsync();
        string nextKey = DisplayedKey(setup);
        using HttpResponseMessage replaced = await PostAsync(restricted, verify, setup, ("code", Code(nextKey, 0)));
        replaced.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await winner.GetAsync("/Account/Authenticator")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await restricted.GetAsync("/Account/Authenticator")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string retry = await this.StartAsync(restricted, email, true);
        (await PostAsync(restricted, verify, retry, ("code", Code(key, 1)))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string fresh = await this.StartAsync(restricted, email, true);
        (await PostAsync(restricted, verify, fresh, ("code", Code(nextKey, 1)))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            OpenIdentityStack.Domain.Users.User owner = await db.Users.SingleAsync(row => row.Id == new UserId(user));
            owner.MfaSecret!.ShouldNotContain(nextKey);
            (await db.FactorRecoveryCodes.AnyAsync(row => row.UserId == owner.Id)).ShouldBeFalse();
            (await db.AuditLogEntries.AnyAsync(entry => entry.UserId == user.ToString() &&
                entry.Details != null && (entry.Details.Contains(key) || entry.Details.Contains(code)))).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task ExpiredEnrollmentCannotActivateAndRequiredFactorCannotBeRemoved()
    {
        TimeProvider clock = Substitute.For<TimeProvider>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        clock.GetUtcNow().Returns(_ => now);
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services => services.AddSingleton(clock));
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LocalAuthentication:Applications:finance"] = "Mfa"
            }));
        });
        using HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
            { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        string email = $"expiry-{Guid.NewGuid():N}@example.test";
        Guid userId = await fixture.CreateTestUserAsync(email, "Expiry", this.password);
        await this.StartAsync(client, email, false);
        string form = await client.GetStringAsync("/Account/Authenticator");
        using HttpResponseMessage setup = await PostAsync(client, "/Account/Authenticator", form,
            ("operation", "enroll"), ("password", this.password));
        string html = await setup.Content.ReadAsStringAsync();
        now = now.AddSeconds(181);
        using HttpResponseMessage expired = await PostAsync(client, "/Account/Authenticator/Verify", html, ("code", Code(DisplayedKey(html), 0)));
        expired.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.ExecuteDbContextAsync(async db =>
            (await db.Users.SingleAsync(row => row.Id == new UserId(userId))).MfaEnabled.ShouldBeFalse());
        now = DateTimeOffset.UtcNow;
        using HttpClient other = fixture.CreateClient(false);
        string key = await this.EnrollAsync(other, email);
        using HttpClient replica = host.CreateClient(new WebApplicationFactoryClientOptions
            { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        string login = await replica.GetStringAsync("/Account/Login");
        using HttpResponseMessage required = await PostAsync(replica, "/Account/Login", login,
            ("Email", email), ("Password", this.password), ("returnUrl", "/connect/authorize?client_id=finance"));
        required.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await replica.GetAsync("/Account/Authenticator")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string challenge = await required.Content.ReadAsStringAsync();
        (await PostAsync(replica, "/Account/Authenticator/Verify", challenge, ("code", Code(key, 0))))
            .StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string manage = await replica.GetStringAsync("/Account/Authenticator?operation=remove");
        (await PostAsync(replica, "/Account/Authenticator", manage, ("operation", "remove"), ("password", this.password)))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.ExecuteDbContextAsync(async db =>
            (await db.Users.SingleAsync(row => row.Id == new UserId(userId))).MfaEnabled.ShouldBeTrue());
    }

    private static async Task<string> RegisterAsync(HttpClient client, ECDsa key, byte[] id, string password)
    {
        string page = await client.GetStringAsync("/Account/Passkeys");
        using HttpResponseMessage options = await PostAsync(client, "/Account/Passkeys/Options", page,
            ("register", "true"), ("password", password));
        options.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var creation = JsonDocument.Parse(await options.Content.ReadAsStringAsync());
        string handle = creation.RootElement.GetProperty("user").GetProperty("id").GetString()!;
        string credential = Credential(key, id, handle, creation.RootElement.GetProperty("challenge").GetString()!, true);
        using HttpResponseMessage added = await PostAsync(client, "/Account/Passkeys/Finish", page,
            ("credential", credential), ("deviceName", "  Office <key>  "));
        added.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return handle;
    }

    [Fact]
    public async Task Passwordless_RetainsBackupsAndSupportsOptedInAdministrativePkce()
    {
        string email = $"passkeys-{Guid.NewGuid():N}@example.test";
        Guid ownerId = await fixture.CreateTestUserAsync(email, "Passkey owner", this.password);
        string role = $"local-admin-{Guid.NewGuid():N}";
        Guid roleId = await fixture.CreateTestRoleAsync(role);
        await fixture.AssignRoleToUserAsync(ownerId, roleId);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Roles.SingleAsync(row => row.Name == role)).SetPermissions([Permissions.All]);
            await db.SaveChangesAsync();
        });
        using HttpClient owner = fixture.CreateClient(false);
        owner.DefaultRequestHeaders.Add("Origin", origin);
        await this.StartAsync(owner, email, false);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var backup = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] id = RandomNumberGenerator.GetBytes(32);
        string handle = await RegisterAsync(owner, key, id, this.password);
        byte counter = 0;
        async Task<HttpResponseMessage> AssertAsync(HttpClient browser, string page, string returnUrl, bool verified = true)
        {
            using HttpResponseMessage options = await PostAsync(browser, "/Account/Passkeys/Options", page);
            options.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var request = JsonDocument.Parse(await options.Content.ReadAsStringAsync());
            string proof = Credential(key, id, handle, request.RootElement.GetProperty("challenge").GetString()!, false, verified, ++counter);
            return await PostAsync(browser, "/Account/Passkeys/Finish", page, ("credential", proof), ("returnUrl", returnUrl));
        }
        using HttpClient fresh = fixture.CreateClient(false);
        fresh.DefaultRequestHeaders.Add("Origin", origin);
        string login = await fresh.GetStringAsync("/Account/Login");
        (await AssertAsync(fresh, login, "/", false)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await AssertAsync(fresh, login, "/")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string authenticator = await fresh.GetStringAsync("/Account/Authenticator");
        authenticator.ShouldContain("href=\"/Account\">My Account");
        authenticator.ShouldContain("Your recent passkey sign-in confirms your identity.");
        authenticator.ShouldNotContain("name=\"password\"");
        string page = await fresh.GetStringAsync("/Account/Passkeys");
        page.ShouldContain("Remove <bdi>Office &lt;key&gt;</bdi>");
        page.ShouldContain("<time datetime=");
        const string removePassword = "/Account/Passkeys/RemovePassword";
        page.ShouldNotContain("backupConfirmed");
        (await PostAsync(fresh, removePassword, page, ("backupConfirmed", "true"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await RegisterAsync(fresh, backup, RandomNumberGenerator.GetBytes(32), "");
        page = await fresh.GetStringAsync("/Account/Passkeys");
        page.ShouldContain("name=\"backupConfirmed\" value=\"true\" required");
        (await PostAsync(fresh, removePassword, page)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(fresh, removePassword, page, ("backupConfirmed", "true"))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await owner.GetAsync("/Account/Passkeys")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpClient previous = fixture.CreateClient(false);
        using HttpResponseMessage request = await PostAsync(previous, "/Account/Recover",
            await previous.GetStringAsync("/Account/Recover"), ("address", email));
        (await request.Content.ReadAsStringAsync()).ShouldContain("If this address is eligible");
        await fixture.ExecuteDbContextAsync(async db =>
            (await db.AccountActions.AnyAsync(a => a.UserId == new UserId(ownerId))).ShouldBeFalse());
        (await PostAsync(previous, "/Account/Login", await previous.GetStringAsync("/Account/Login"),
            ("Email", email), ("Password", this.password))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AdministrativeMfa:Enforce"] = "true", ["AdministrativeMfa:AllowLocalPasskeys"] = "true"
            })));
        using HttpClient admin = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        admin.DefaultRequestHeaders.Add("Origin", origin);
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, "",
            [Permissions.Sessions.Revoke, Permissions.Users.ResetAuthenticator], admin,
            signIn: (browser, form, url) => AssertAsync(browser, form, url));
        string profile = await admin.GetStringAsync("/Account");
        profile.ShouldContain("Local account");
        profile.ShouldContain("Save profile");
        profile.ShouldNotContain("Change password");
        profile.ShouldContain("Passkeys");
        string targetEmail = $"target-{Guid.NewGuid():N}@example.test";
        Guid target = await fixture.CreateTestUserAsync(targetEmail, "Operator", this.password);
        using HttpClient operatorClient = fixture.CreateClient(false);
        await this.EnrollAsync(operatorClient, targetEmail);
        Guid disposable = await fixture.CreateSessionAsync(target);
        (await session.Client.DeleteAsync($"/api/admin/sessions/{disposable}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string list = await admin.GetStringAsync("/Account/Passkeys");
        list.ShouldNotContain("name=\"password\"");
        list.ShouldContain("Active passkeys after removal: <strong>1</strong>");
        list.ShouldContain("Add another passkey before removing this one");
        list.ShouldNotContain("name=\"removalConfirmed\"");
        (await PostAsync(admin, "/Account/Passkeys/Remove", list, ("id", Convert.ToHexString(SHA256.HashData(id))), ("removalConfirmed", "true")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var extra = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await RegisterAsync(admin, extra, RandomNumberGenerator.GetBytes(32), "");
        string updated = await admin.GetStringAsync("/Account/Passkeys");
        updated.ShouldContain("Active passkeys after removal: <strong>2</strong>");
        updated.ShouldContain("name=\"removalConfirmed\"");
        string endpoint = $"/api/admin/users/{target}/reset-authenticator";
        (await admin.PostAsJsonAsync(endpoint, new { reason = "Missing acknowledgement" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using HttpClient withoutTrust = fixture.CreateClient(false);
        withoutTrust.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        Guid preserved = await fixture.CreateSessionAsync(target);
        (await withoutTrust.DeleteAsync($"/api/admin/sessions/{preserved}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using HttpClient limited = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(origin) });
        limited.DefaultRequestHeaders.Add("Origin", origin);
        await HumanAdministrativeSession.SignInAsync(fixture, email, "", [Permissions.Sessions.Revoke], limited,
            signIn: (browser, form, url) => AssertAsync(browser, form, url));
        limited.DefaultRequestHeaders.Add(AdministrativeActorContext.ApprovalHeader, AdministrativeActorContext.ApprovalAcknowledgement);
        (await limited.PostAsJsonAsync(endpoint, new { reason = "No permission" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        admin.DefaultRequestHeaders.Add(AdministrativeActorContext.ApprovalHeader, AdministrativeActorContext.ApprovalAcknowledgement);
        (await admin.PostAsJsonAsync($"/api/admin/users/{ownerId}/reset-authenticator", new { reason = "Self" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await admin.PostAsJsonAsync(endpoint, new { reason = "" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using HttpResponseMessage assisted = await admin.PostAsJsonAsync(endpoint, new { reason = "Help desk ticket 123" });
        assisted.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var recovery = JsonDocument.Parse(await assisted.Content.ReadAsStringAsync());
        string rescue = recovery.RootElement.GetProperty("recoveryCode").GetString()!;
        string pending = await this.StartAsync(operatorClient, targetEmail, true);
        using HttpResponseMessage replace = await PostAsync(operatorClient, "/Account/Authenticator/Verify", pending,
            ("operation", "recover"), ("code", rescue));
        replace.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await replace.Content.ReadAsStringAsync()).ShouldContain("data:image/png;base64,");
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "Recovery.AssistedDenied" && entry.EntityId == ownerId.ToString())).ShouldBeTrue();
            (await db.AuditLogEntries.CountAsync(entry => entry.Action == "Recovery.AssistedDenied" &&
                entry.EntityId == target.ToString())).ShouldBe(3);
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "Recovery.Assisted" &&
                entry.EntityId == target.ToString() && entry.Details == "Help desk ticket 123")).ShouldBeTrue();
        });
    }
}
