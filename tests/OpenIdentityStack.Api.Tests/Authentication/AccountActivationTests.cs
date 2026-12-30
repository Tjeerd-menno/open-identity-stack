using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OpenIdentityStack.Api.Users;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using SharedKernel;
using static OpenIdentityStack.Api.Tests.Authentication.InteractiveFeaturesTests;

namespace OpenIdentityStack.Api.Tests.Authentication;

public sealed partial class MyAccountTests
{
    private const string issuer = "https://issuer.example.com";
    private const string verify = "/Account/Activate/Verify";

    private WebApplicationFactory<Program> Require(string baseline) =>
        fixture.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["LocalAuthentication:Baseline"] = baseline })));

    private static HttpClient Browser(WebApplicationFactory<Program> host)
    {
        HttpClient client = host.CreateClient(new WebApplicationFactoryClientOptions
            { BaseAddress = new Uri(issuer), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("Origin", issuer);
        return client;
    }

    private async Task<Guid> InviteAsync(HttpClient admin)
    {
        using HttpResponseMessage invitation = await admin.PostAsJsonAsync("/api/admin/users/invitations",
            new InvitationRequest(this.address, "Invited"));
        invitation.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await invitation.Content.ReadFromJsonAsync<OnboardingStatus>())!.Id;
    }

    private async Task<string> StartAsync(HttpClient client, Guid owner)
    {
        const string page = "/Account/Activate";
        using HttpResponseMessage begin = await PostAsync(client, page, await client.GetStringAsync(page),
            ("code", await this.CodeAsync(owner, AccountPurpose.Invitation)), ("password", this.password));
        begin.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            User user = (await db.Users.FindAsync(new UserId(owner)))!;
            user.Status.ShouldBe(UserStatus.PendingVerification);
            user.PasswordHash.ShouldBeNull();
            user.MfaEnabled.ShouldBeFalse();
            (await db.Passkeys.AnyAsync(k => k.UserId == user.Id)).ShouldBeFalse();
            (await db.UserSessions.AnyAsync(s => s.UserId == user.Id)).ShouldBeFalse();
        });
        return await begin.Content.ReadAsStringAsync();
    }

    private async Task<string> RecoverAsync(HttpClient browser, Guid owner)
    {
        string password = $"Changed-{Guid.NewGuid():N}Aa1!";
        using HttpResponseMessage request = await PostAsync(browser, "/Account/Recover",
            await browser.GetStringAsync("/Account/Recover"), ("address", this.address));
        request.StatusCode.ShouldBe(HttpStatusCode.OK);
        using HttpResponseMessage reset = await PostAsync(browser, "/Account/Reset", await browser.GetStringAsync("/Account/Reset"),
            ("code", await this.CodeAsync(owner, AccountPurpose.Recovery)), ("password", password));
        reset.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return password;
    }

    [Fact]
    public async Task RequiredAuthenticator_ActivationAndMailboxRecoveryNeverGrantASessionOrBypassMfa()
    {
        await using WebApplicationFactory<Program> host = this.Require("Mfa");
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        Guid owner = await this.InviteAsync(admin);
        using HttpClient client = Browser(host);
        string first = await this.StartAsync(client, owner);
        first.ShouldContain(verify);
        (await PostAsync(client, verify, first, ("code", "wrong"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(client, verify, first, ("code", Code(DisplayedKey(first), 0)))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string next = await this.StartAsync(client, owner);
        string key = DisplayedKey(next);
        key.ShouldNotBeEmpty();
        (await PostAsync(client, verify, next, ("code", Code(key, -1)))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        async Task<string> ChallengeAsync(HttpClient browser, string password)
        {
            using HttpResponseMessage challenge = await PostAsync(browser, "/Account/Login", await browser.GetStringAsync("/Account/Login"),
                ("Email", this.address), ("Password", password));
            challenge.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
            return await challenge.Content.ReadAsStringAsync();
        }

        string login = await ChallengeAsync(client, this.password);
        const string factor = "/Account/Authenticator/Verify";
        (await PostAsync(client, factor, login, ("code", Code(key, 0)))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpResponseMessage codes = await PostAsync(client, "/Account/Authenticator", await client.GetStringAsync("/Account/Authenticator?operation=codes"),
            ("operation", "codes"), ("password", this.password));
        codes.StatusCode.ShouldBe(HttpStatusCode.OK);

        using HttpClient recovery = Browser(host);
        string replacement = await this.RecoverAsync(recovery, owner);
        (await client.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string challenge = await ChallengeAsync(recovery, replacement);
        (await PostAsync(recovery, factor, challenge, ("code", Code(key, 1)))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await recovery.GetStringAsync("/Account/Authenticator")).ShouldContain("8 recovery codes");
    }

    [Fact]
    public async Task CancellingTheInvitationInvalidatesAnInflightEnrollment()
    {
        await using WebApplicationFactory<Program> host = this.Require("Mfa");
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        Guid owner = await this.InviteAsync(admin);
        using HttpClient client = Browser(host);
        string first = await this.StartAsync(client, owner);
        (await admin.PostAsync($"/api/admin/users/{owner}/invitations/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PostAsync(client, verify, first, ("code", Code(DisplayedKey(first), 0)))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            User user = (await db.Users.FindAsync(new UserId(owner)))!;
            user.PasswordHash.ShouldBeNull();
            user.MfaEnabled.ShouldBeFalse();
            (await db.AuditLogEntries.AnyAsync(e => e.UserId == owner.ToString() && e.Action == "Account.ActivationDenied")).ShouldBeTrue();
        });
    }

    [Fact]
    public async Task RequiredPasskey_ActivationRequiresUserVerificationAndTheSameKeyWorksAfterPasswordRecovery()
    {
        await using WebApplicationFactory<Program> host = this.Require("Passkey");
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        Guid owner = await this.InviteAsync(admin);
        using HttpClient browser = Browser(host);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] id = RandomNumberGenerator.GetBytes(32);
        string handle = "";
        foreach (bool verified in new[] { false, true })
        {
            string html = await this.StartAsync(browser, owner);
            html.ShouldContain("Complete setup by <time");
            html.ShouldContain("role=\"timer\"");
            html.ShouldContain("aria-live=\"polite\"");
            html.ShouldContain("reopen your invitation");
            html.ShouldContain("administrator for a new one");
            html.ShouldContain("href=\"/Account/Login\">Back to sign-in");
            html.ShouldMatch("data-remaining-ms=\"[1-9][0-9]{0,5}\"");
            string options = Regex.Match(html, "data-creation-options=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
            using var creation = JsonDocument.Parse(WebUtility.HtmlDecode(options));
            handle = creation.RootElement.GetProperty("user").GetProperty("id").GetString()!;
            string credential = Credential(key, id, handle, creation.RootElement.GetProperty("challenge").GetString()!, true, verified);
            using HttpResponseMessage finish = await PostAsync(browser, verify, html, ("credential", credential));
            finish.StatusCode.ShouldBe(verified ? HttpStatusCode.OK : HttpStatusCode.BadRequest);
        }
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string replacement = await this.RecoverAsync(browser, owner);
        string form = await browser.GetStringAsync("/Account/Login");
        (await PostAsync(browser, "/Account/Login", form, ("Email", this.address), ("Password", replacement)))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage assertion = await PostAsync(browser, "/Account/Passkeys/Options", form);
        using var request = JsonDocument.Parse(await assertion.Content.ReadAsStringAsync());
        string proof = Credential(key, id, handle, request.RootElement.GetProperty("challenge").GetString()!, false);
        (await PostAsync(browser, "/Account/Passkeys/Finish", form, ("credential", proof))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await browser.GetStringAsync("/Account")).ShouldContain(this.address);
    }
}
