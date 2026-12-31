using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using OpenIdentityStack.Domain.Federation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Api.Users;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIddict.Abstractions;
using System.Text.Json;
using Group = OpenIdentityStack.Domain.Groups.Group;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Identity;
using SharedKernel;

namespace OpenIdentityStack.Api.Tests.Authentication;

public sealed partial class MyAccountTests(AppHostFixture fixture)
{
    private readonly string address = $"{Guid.NewGuid():N}@example.test";
    private readonly string password = $"Aa1!{Guid.NewGuid():N}";

    [Fact]
    public async Task Profile_IsSessionScopedAndRejectsStaleAndRevokedSubmissions()
    {
        using HttpClient browser = fixture.CreateClient(false);
        using HttpResponseMessage challenge = await browser.GetAsync("/Account");
        challenge.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        challenge.Headers.Location!.AbsolutePath.ShouldBe("/Account/Login");
        Guid other = await fixture.CreateTestUserAsync($"other-{this.address}", "Other", this.password);
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        await this.LoginAsync(browser);
        string home = await browser.GetStringAsync("/Account");
        home.ShouldContain("Sign-in source: <bdi>Local account</bdi>");
        home.ShouldContain("/Account/AccessRequests");
        home.ShouldContain("/Account/Passkeys");
        home.ShouldContain("href=\"#security\"");
        home.ShouldContain("id=\"security\" tabindex=\"-1\">Security</h2>");
        home.ShouldContain("href=\"#access\"");
        home.ShouldContain("href=\"/connect/logout\">Sign out</a>");
        home.ShouldContain("list=\"languages\"");
        home.ShouldContain("list=\"zones\"");
        home.ShouldContain("Search by language name or code.");
        home.ShouldContain("Search by city or time zone.");
        home.ShouldContain("/profile.js");
        home.ShouldContain("value=\"nl-NL\"");
        home.IndexOf("Save profile", StringComparison.Ordinal).ShouldBeLessThan(home.IndexOf("Sessions and activity", StringComparison.Ordinal));
        string revision = Field(home, "revision");
        using HttpResponseMessage invalid = await PostAsync(browser, "/Account/Profile", home,
            ("revision", revision), ("displayName", "Edited"), ("zoneInfo", "Bad/zone"));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await invalid.Content.ReadAsStringAsync()).ShouldContain("Enter a time zone");
        using HttpResponseMessage saved = await PostAsync(browser, "/Account/Profile", home,
            ("revision", revision), ("displayName", "Edited"), ("locale", "nl-NL"), ("zoneInfo", "Asia/Tokyo"), ("userId", other.ToString()));
        saved.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string updated = await browser.GetStringAsync("/Account");
        updated.ShouldContain("Edited");
        updated.ShouldContain("id=\"language-name\">Dutch");
        string sessions = WebUtility.HtmlDecode(await browser.GetStringAsync("/Account/Sessions"));
        sessions.ShouldContain("The app may still have an active session.");
        sessions.ShouldContain("Application sign-out requests");
        sessions.ShouldContain("UTC+09:00");
        sessions.ShouldContain("UTC\"");
        using HttpResponseMessage stale = await PostAsync(browser, "/Account/Profile", home,
            ("revision", revision), ("displayName", "Overwrite"));
        stale.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Users.FindAsync(new UserId(other)))!.DisplayName.ShouldBe("Other");
            (await db.Users.FindAsync(new UserId(owner)))!.Locale.ShouldBe("nl-NL");
            (await db.AuditLogEntries.AnyAsync(e => e.EntityId == owner.ToString() && e.Action == "Account.ProfileDenied")).ShouldBeTrue();
        });
        using HttpResponseMessage csrf = await browser.PostAsync("/Account/Profile", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["revision"] = revision, ["displayName"] = "No CSRF" }));
        csrf.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.DisableUserAsync(owner);
        using HttpResponseMessage revoked = await PostAsync(browser, "/Account/Profile", home,
            ("revision", revision), ("displayName", "Offline"));
        revoked.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task TwoBrowsers_CanEndASessionButCannotEndAnotherUsersSession()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        Guid other = await fixture.CreateTestUserAsync($"other-{this.address}", "Other", this.password);
        Guid foreign = await fixture.CreateSessionAsync(other);
        using HttpClient first = fixture.CreateClient(false);
        using HttpClient second = fixture.CreateClient(false);
        await this.LoginAsync(first);
        Guid firstId = default;
        await fixture.ExecuteDbContextAsync(async db =>
            firstId = (await db.UserSessions.SingleAsync(s => s.UserId == new UserId(owner))).Id.Value);
        await this.LoginAsync(second);
        const string page = "/Account/Sessions";
        string html = await second.GetStringAsync(page);
        html.ShouldContain("this session");
        html.ShouldContain("End all other sessions and keep this one active.");
        html.ShouldContain("End every session, including this one.");
        html.ShouldNotContain(foreign.ToString());
        (await second.GetStringAsync(page + "?page=2")).ShouldContain("No security events");
        using HttpResponseMessage blocked = await PostAsync(second, page, html,
            ("operation", "one"), ("id", foreign.ToString()), ("confirm", "true"));
        blocked.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        for (int count = 0; count < 2; count++)
        {
            using HttpResponseMessage ended = await PostAsync(second, page, html,
                ("operation", "one"), ("id", firstId.ToString()), ("confirm", "true"));
            ended.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        }
        (await first.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await second.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await this.LoginAsync(first);
        using HttpResponseMessage others = await PostAsync(second, page, html, ("operation", "others"), ("confirm", "true"));
        others.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await first.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await second.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await this.LoginAsync(first);
        using HttpResponseMessage all = await PostAsync(second, page, html, ("operation", "all"), ("confirm", "true"));
        (await first.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        all.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private WebApplicationFactory<Program> WithEmailEnabled()
    {
        IAccessMailSettings settings = Substitute.For<IAccessMailSettings>();
        settings.ReadAsync(Arg.Any<CancellationToken>()).Returns(
            new MailConfiguration(Guid.Empty, true, "", 0, null, "", [], "", "", false));
        return fixture.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton(settings)));
    }

    [Fact]
    public async Task Email_PausedDeliveryDoesNotOfferVerification()
    {
        await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        using HttpClient browser = fixture.CreateClient(false);
        await this.LoginAsync(browser);
        string page = await browser.GetStringAsync("/Account/Email");
        page.ShouldContain("Email delivery is paused");
        page.ShouldContain("organization’s administrator");
        page.ShouldNotContain("Send verification link");
        page.ShouldNotContain("Sign in again");
    }

    [Fact]
    public async Task EmailConfirmation_RequiresOwnerAndPost_AndEndsEarlierSessions()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        await using WebApplicationFactory<Program> host = this.WithEmailEnabled();
        using HttpClient browser = host.CreateClient(new() { BaseAddress = new Uri("https://issuer.example.com"), AllowAutoRedirect = false });
        await this.LoginAsync(browser);
        string next = $"next-{this.address}";
        using HttpResponseMessage request = await PostAsync(browser, "/Account/Email", await browser.GetStringAsync("/Account/Email"), ("address", next));
        request.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await browser.GetStringAsync("/Account/Email")).ShouldContain("Link expires <time datetime=");
        string code = await this.CodeAsync(owner, AccountPurpose.Email);
        const string page = "/Account/ConfirmEmail";
        string html = await browser.GetStringAsync(page);
        await fixture.ExecuteDbContextAsync(async db => (await db.Users.FindAsync(new UserId(owner)))!.Email.ShouldBe(this.address));
        using HttpClient other = fixture.CreateClient(false);
        string second = $"other-{this.address}";
        await fixture.CreateTestUserAsync(second, "Other", this.password);
        await this.LoginAsync(other, second);
        using HttpResponseMessage forged = await PostAsync(other, page, await other.GetStringAsync(page), ("code", code));
        forged.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage confirmed = await PostAsync(browser, page, html, ("code", code));
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            User user = (await db.Users.FindAsync(new UserId(owner)))!;
            user.Email.ShouldBe(next);
            user.EmailVerified.ShouldBeTrue();
            (await db.AccountActions.AnyAsync(a => a.UserId == user.Id)).ShouldBeFalse();
        });
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task EmailConfirmation_AddressClaimedWhilePendingPreservesBothAccounts()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        await using WebApplicationFactory<Program> host = this.WithEmailEnabled();
        using HttpClient browser = host.CreateClient(new() { BaseAddress = new Uri("https://issuer.example.com"), AllowAutoRedirect = false });
        await this.LoginAsync(browser);
        string pending = $"pending-{this.address}";
        const string request = "/Account/Email";
        using HttpResponseMessage issued = await PostAsync(browser, request, await browser.GetStringAsync(request), ("address", pending));
        issued.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string code = await this.CodeAsync(owner, AccountPurpose.Email);

        Guid claimant = await fixture.CreateTestUserAsync(pending, "Claimant", this.password);
        const string confirm = "/Account/ConfirmEmail";
        using HttpResponseMessage denied = await PostAsync(browser, confirm, await browser.GetStringAsync(confirm), ("code", code));
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await denied.Content.ReadAsStringAsync()).ShouldNotContain(code);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Users.FindAsync(new UserId(owner)))!.Email.ShouldBe(this.address);
            (await db.Users.FindAsync(new UserId(claimant)))!.Email.ShouldBe(pending);
            (await db.AuditLogEntries.AnyAsync(e => e.EntityId == owner.ToString() && e.Action == "Account.EmailChangeDenied")).ShouldBeTrue();
        });
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Recovery_HasGenericResponsesAndOneUseVersionedLinks()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        using HttpClient signedIn = fixture.CreateClient(false);
        await this.LoginAsync(signedIn);
        using HttpClient browser = fixture.CreateClient(false);
        string html = await browser.GetStringAsync("/Account/Recover");
        foreach (string recipient in new[] { this.address, $"missing-{this.address}" })
        {
            using HttpResponseMessage response = await PostAsync(browser, "/Account/Recover", html, ("address", recipient));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync()).ShouldContain("If this address is eligible");
        }
        string code = await this.CodeAsync(owner, AccountPurpose.Recovery);
        const string page = "/Account/Reset";
        string reset = await browser.GetStringAsync(page);
        reset.ShouldContain("Request a new password reset link");
        reset.IndexOf("Request a new password reset link", StringComparison.Ordinal).ShouldBeGreaterThan(
            reset.IndexOf("</form>", StringComparison.Ordinal));
        reset.ShouldContain("href=\"/Account/Login\">Back to sign-in");
        reset.ShouldContain("signed out everywhere");
        reset.ShouldContain("<summary>How to find the code manually</summary>");
        reset.ShouldContain("aria-describedby=\"password-rules\"");
        reset.ShouldContain("id=\"password-rules\"");
        using HttpResponseMessage invalid = await PostAsync(browser, page, reset, ("code", code), ("password", "short"));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string next = $"New!1{Guid.NewGuid():N}";
        using HttpResponseMessage saved = await PostAsync(browser, page, reset, ("code", code), ("password", next));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        using HttpResponseMessage replay = await PostAsync(browser, page, reset, ("code", code), ("password", this.password));
        replay.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await signedIn.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await this.LoginAsync(browser, passwordOverride: next);
    }

    [Fact]
    public async Task Invitation_RequiresPermissionsAndActivatesOnce()
    {
        const string path = "/api/admin/users/invitations";
        using HttpClient denied = await fixture.CreateAuthenticatedClientAsync($"limited-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["users:read"]);
        var request = new InvitationRequest(this.address, "Invitee");
        (await denied.PostAsJsonAsync(path, request)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(e => e.Action == "Account.InviteDenied")).ShouldBeTrue();
            (await db.Users.AnyAsync(u => u.Email == this.address)).ShouldBeFalse();
        });
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        using HttpResponseMessage invitation = await admin.PostAsJsonAsync(path, request);
        invitation.StatusCode.ShouldBe(HttpStatusCode.OK);
        OnboardingStatus status = (await invitation.Content.ReadFromJsonAsync<OnboardingStatus>())!;
        status.State.ShouldBe("Pending");
        (await admin.PostAsJsonAsync(path, request)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        string code = await this.CodeAsync(status.Id, AccountPurpose.Invitation);
        const string page = "/Account/Activate";
        using HttpClient browser = fixture.CreateClient(false);
        string html = await browser.GetStringAsync(page);
        using HttpResponseMessage activated = await PostAsync(browser, page, html, ("code", code), ("password", this.password));
        activated.StatusCode.ShouldBe(HttpStatusCode.OK);
        using HttpResponseMessage replay = await PostAsync(browser, page, html, ("code", code), ("password", this.password));
        replay.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await this.LoginAsync(browser);
        (await browser.GetStringAsync("/Account/Access")).ShouldContain("No effective roles");
        string connections = await browser.GetStringAsync("/Account/Connections");
        connections.ShouldContain("No connected providers");
        connections.ShouldContain("Sign in with provider");
        connections.ShouldContain("administrator for the exact provider name");
        connections.ShouldContain("connection link to fill in the provider name");
        connections.ShouldContain("<summary>I have a provider name</summary>");
        connections.ShouldContain("example-sso");
        connections.ShouldNotContain("Sign in again before changing connections");
        string prefilled = await browser.GetStringAsync("/Account/Connections?provider=Staff%20%26%20Partners");
        prefilled.ShouldContain("value=\"Staff &amp; Partners\"");
        prefilled.ShouldContain("Check that you recognize the provider");
        prefilled.ShouldContain("<details open");
        prefilled.ShouldNotContain("example-sso");
    }

    [Fact]
    public async Task KnownPassword_RequiresCurrentProof_AndMandatorySetupNeverCreatesASession()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        using HttpClient browser = fixture.CreateClient(false);
        await this.LoginAsync(browser);
        const string page = "/Account/Password";
        string form = await browser.GetStringAsync(page);
        string next = $"Next!1{Guid.NewGuid():N}";
        using HttpResponseMessage denied = await PostAsync(browser, page, form, ("current", "wrong"), ("password", next));
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage updated = await PostAsync(browser, page, form, ("current", this.password), ("password", next));
        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await this.LoginAsync(browser, passwordOverride: next);
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        (await admin.PostAsync($"/api/admin/users/{owner}/require-password-change", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        const string login = "/Account/Login";
        using HttpResponseMessage setup = await PostAsync(browser, login, await browser.GetStringAsync(login),
            ("Email", this.address), ("Password", next));
        setup.Headers.Location!.OriginalString.ShouldBe("/Account/FirstSignIn");
        (await browser.GetAsync("/Account")).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpResponseMessage done = await PostAsync(browser, "/Account/FirstSignIn", await browser.GetStringAsync("/Account/FirstSignIn"),
            ("address", this.address), ("current", next), ("password", this.password));
        done.StatusCode.ShouldBe(HttpStatusCode.OK);
        await this.LoginAsync(browser);
    }

    [Fact]
    public async Task TemporaryRenewal_LeavesTheExistingGrantUntouchedAndListsAllOrigins()
    {
        var owner = new UserId(await fixture.CreateTestUserAsync(this.address, "Owner", this.password));
        using IServiceScope scope = fixture.CreateScope();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        Role role = Role.Create($"reports-{Guid.NewGuid():N}", "View reports", null).Value;
        Role groupRole = Role.Create($"teams-{Guid.NewGuid():N}", "Manage teams", null).Value;
        RoleAssignment assignment = RoleAssignment.Create(owner, role.Id, clock.UtcNow, 30).Value;
        Group group = Group.Create($"support-{Guid.NewGuid():N}", null, clock).Value;
        group.AddMapping(MappingType.Role, groupRole.Name, null, TokenTarget.AccessToken, clock).IsSuccess.ShouldBeTrue();
        group.AddMember(owner, owner, clock).IsSuccess.ShouldBeTrue();
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, assignment, groupRole, group);
            await db.SaveChangesAsync();
        });
        using HttpClient browser = fixture.CreateClient(false);
        await this.LoginAsync(browser);
        string page = await browser.GetStringAsync("/Account/Access");
        page.ShouldContain($"View reports ({role.Name})");
        page.ShouldContain($"Manage teams ({groupRole.Name})");
        page.ShouldContain("Temporary assignment until");
        page.ShouldContain("approve a renewal after this assignment expires");
        page.ShouldContain($"Inherited through {group.Name}");
        const string requests = "/Account/AccessRequests";
        string html = await browser.GetStringAsync(requests);
        using HttpResponseMessage invalid = await PostAsync(browser, requests, html, ("roleId", role.Id.Value.ToString()),
            ("durationMinutes", "1441"), ("justification", "Incident <follow-up>"));
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string retry = await invalid.Content.ReadAsStringAsync();
        retry.ShouldContain("href=\"#duration\"");
        retry.ShouldContain("aria-describedby=\"duration-error duration-help\"");
        retry.ShouldContain("value=\"1441\"");
        retry.ShouldContain(">Incident &lt;follow-up&gt;</textarea>");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage request = await PostAsync(browser, requests, html, ("roleId", role.Id.Value.ToString()),
                ("durationMinutes", "15"), ("justification", "Incident follow-up"));
            request.StatusCode.ShouldBe(attempt == 0 ? HttpStatusCode.Redirect : HttpStatusCode.BadRequest);
        }
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.RoleAccessRequests.SingleAsync(r => r.UserId == owner)).Approved.ShouldBeNull();
            (await db.RoleAssignments.SingleAsync(r => r.UserId == owner)).ExpiresAtUnixSeconds.ShouldBe(assignment.ExpiresAtUnixSeconds);
        });
    }

    [Fact]
    public async Task ConsentWithdrawal_RevokesOnlyTheSignedInUsersSelectedApplicationAndDependentTokens()
    {
        Guid owner = await fixture.CreateTestUserAsync(this.address, "Owner", this.password);
        Guid other = await fixture.CreateTestUserAsync($"other-{this.address}", "Other", this.password);
        using IServiceScope scope = fixture.CreateScope();
        IOpenIddictApplicationManager apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        IOpenIddictAuthorizationManager grants = scope.ServiceProvider.GetRequiredService<IOpenIddictAuthorizationManager>();
        IOpenIddictTokenManager tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        async Task<string> CreateGrantAsync(string title, Guid subject, string? clientId = null)
        {
            object app = await apps.CreateAsync(new OpenIddictApplicationDescriptor
            {
                ClientId = clientId ?? $"test-{Guid.NewGuid():N}", DisplayName = title, ClientType = OpenIddictConstants.ClientTypes.Public
            });
            string appId = (await apps.GetIdAsync(app))!;
            object grant = await grants.CreateAsync(new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = appId, Subject = subject.ToString(), Status = OpenIddictConstants.Statuses.Valid,
                Type = OpenIddictConstants.AuthorizationTypes.Permanent, Scopes = { "profile" },
                Properties = { ["OpenIdentityStack.ConsentedClaims"] = JsonSerializer.SerializeToElement(Array.Empty<string>()) }
            });
            await tokens.CreateAsync(new OpenIddictTokenDescriptor
            {
                ApplicationId = appId, AuthorizationId = await grants.GetIdAsync(grant), Subject = subject.ToString(),
                Status = OpenIddictConstants.Statuses.Valid, Type = OpenIddictConstants.TokenTypeIdentifiers.RefreshToken
            });
            return appId;
        }
        string firstClient = $"first-{Guid.NewGuid():N}";
        string secondClient = $"second-{Guid.NewGuid():N}";
        string a = await CreateGrantAsync("Service A", owner, firstClient);
        await CreateGrantAsync("Service A", owner, secondClient);
        string c = await CreateGrantAsync("Service C", other);
        using HttpClient browser = fixture.CreateClient(false);
        await this.LoginAsync(browser);
        string page = await browser.GetStringAsync("/Account/Access");
        foreach (string client in new[] { firstClient, secondClient })
        {
            page.ShouldContain($"Client ID <code dir=\"auto\">{client}</code>");
            page.ShouldContain($"Confirm withdrawal for <bdi>Service A</bdi> (<bdi>{client}</bdi>)");
            page.ShouldContain($"Withdraw consent for <bdi>Service A</bdi> (<bdi>{client}</bdi>)");
        }
        page.ShouldContain("Read profile details");
        page.ShouldContain("<code dir=\"auto\">profile</code>");
        page.ShouldNotContain("Service C");
        using HttpResponseMessage denied = await PostAsync(browser, "/Account/Withdraw", page, ("application", c), ("confirm", "true"));
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage success = await PostAsync(browser, "/Account/Withdraw", page, ("application", a), ("confirm", "true"));
        success.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string after = await browser.GetStringAsync("/Account/Access");
        after.ShouldNotContain(firstClient);
        after.ShouldContain(secondClient);
        using IServiceScope verify = fixture.CreateScope();
        IOpenIddictTokenManager current = verify.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        object revoked = await current.FindByApplicationIdAsync(a).SingleAsync();
        (await current.GetStatusAsync(revoked)).ShouldBe(OpenIddictConstants.Statuses.Revoked);
        object unchanged = await current.FindByApplicationIdAsync(c).SingleAsync();
        (await current.GetStatusAsync(unchanged)).ShouldBe(OpenIddictConstants.Statuses.Valid);
    }

    [Fact]
    public async Task ResendAndCancelInvalidateInvitationsAndLeaveOneInactiveUser()
    {
        using HttpClient admin = await fixture.CreateAuthenticatedClientAsync($"admin-{Guid.NewGuid():N}", "fixture-secret");
        using HttpResponseMessage invitation = await admin.PostAsJsonAsync("/api/admin/users/invitations",
            new InvitationRequest(this.address, "Invited"));
        OnboardingStatus status = (await invitation.Content.ReadFromJsonAsync<OnboardingStatus>())!;
        string first = await this.CodeAsync(status.Id, AccountPurpose.Invitation);
        string url = $"/api/admin/users/{status.Id}/invitations";
        (await admin.PostAsync(url + "/resend", null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var id = new UserId(status.Id);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            AccountAction action = await db.AccountActions.SingleAsync(a => a.UserId == id);
            action.RequestedAt -= 61;
            await db.SaveChangesAsync();
        });
        (await admin.PostAsync(url + "/resend", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        string next = await this.CodeAsync(status.Id, AccountPurpose.Invitation);
        using HttpClient browser = fixture.CreateClient(false);
        const string page = "/Account/Activate";
        string html = await browser.GetStringAsync(page);
        using HttpResponseMessage old = await PostAsync(browser, page, html, ("code", first), ("password", this.password));
        old.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PostAsync(url + "/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using HttpResponseMessage cancelled = await PostAsync(browser, page, html, ("code", next), ("password", this.password));
        cancelled.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            User user = await db.Users.SingleAsync(u => u.Email == this.address);
            user.CanAuthenticate().ShouldBeFalse();
            user.PasswordHash.ShouldBeNull();
            (await db.AccountActions.AnyAsync(a => a.UserId == id)).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task Recovery_ExcludesDisabledPendingFederatedAndEmergencyAccountsWithoutDisclosingEligibility()
    {
        Guid emergency = await fixture.CreateTestUserAsync($"emergency-{this.address}", "Emergency", this.password);
        Guid disabled = await fixture.CreateTestUserAsync($"disabled-{this.address}", "Disabled", this.password);
        await fixture.DisableUserAsync(disabled);
        using IServiceScope scope = fixture.CreateScope();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        UpstreamProvider provider = UpstreamProvider.Create($"external-{Guid.NewGuid():N}", "External", "https://staff.example", "staff").Value;
        User federated = User.ProvisionFederated($"external-{this.address}", "External", provider.Id, provider.Name, "staff", provider.Authority).Value;
        User pending = User.Invite($"pending-{this.address}", "Pending", clock).Value;
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(federated, provider, pending);
            await db.SaveChangesAsync();
        });
        await using WebApplicationFactory<Program> host = fixture.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AdministrativeMfa:Emergency:UserId"] = emergency.ToString(),
                ["AdministrativeMfa:Emergency:CertificateSha256"] = new string('A', 64)
            })));
        using HttpClient browser = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://issuer.example.com"), AllowAutoRedirect = false
        });
        const string page = "/Account/Recover";
        string form = await browser.GetStringAsync(page);
        string? expected = null;
        foreach (string prefix in new[] { "unknown", "emergency", "disabled", "external", "pending" })
        {
            using HttpResponseMessage response = await PostAsync(browser, page, form, ("address", $"{prefix}-{this.address}"));
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            string body = await response.Content.ReadAsStringAsync();
            expected ??= body;
            body.ShouldBe(expected);
        }
        await fixture.ExecuteDbContextAsync(async db =>
        {
            UserId[] ids = [new UserId(emergency), new UserId(disabled), federated.Id, pending.Id];
            (await db.AccountActions.AnyAsync(a => ids.Contains(a.UserId))).ShouldBeFalse();
        });
    }

    [Fact]
    public async Task ConcurrentLinks_SameIssuerAndSubjectAcrossRegistrationsHaveOneOwner()
    {
        string issuer = $"https://issuer-{Guid.NewGuid():N}.example";
        string subject = Guid.NewGuid().ToString("N");
        using HttpClient first = fixture.CreateClient(false);
        using HttpClient second = fixture.CreateClient(false);
        var owners = new List<UserId>();

        async Task<(string Form, Guid Revision)> PrepareAsync(HttpClient client)
        {
            string email = $"link-{Guid.NewGuid():N}@example.test";
            var owner = new UserId(await fixture.CreateTestUserAsync(email, "Link owner", this.password));
            owners.Add(owner);
            await this.LoginAsync(client, email);
            UpstreamProvider provider = UpstreamProvider.Create($"link-{Guid.NewGuid():N}", "External", issuer, Guid.NewGuid().ToString("N")).Value;
            var revision = Guid.NewGuid();
            await fixture.ExecuteDbContextAsync(async db =>
            {
                User account = await db.Users.SingleAsync(u => u.Id == owner);
                Guid session = (await db.UserSessions.SingleAsync(s => s.UserId == owner)).Id.Value;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                db.UpstreamProviders.Add(provider);
                db.AccountActions.Add(new AccountAction
                {
                    UserId = owner, Purpose = AccountPurpose.Link, Destination = provider.Name,
                    SecurityVersion = account.SecurityVersion, Revision = revision, RequestedAt = now, ExpiresAt = now + 300,
                    Proof = JsonSerializer.Serialize(new
                    {
                        Session = session, Provider = provider.Id.Value, Version = provider.IdentityVersion,
                        provider.Authority, Issuer = issuer, Subject = subject
                    })
                });
                await db.SaveChangesAsync();
            });
            return (await client.GetStringAsync("/Account"), revision);
        }

        (string formA, Guid a) = await PrepareAsync(first);
        (string formB, Guid b) = await PrepareAsync(second);
        const string confirm = "/Account/Connections/Confirm";
        HttpResponseMessage[] results = await Task.WhenAll(
            PostAsync(first, confirm, formA, ("revision", a.ToString()), ("decision", "confirm")),
            PostAsync(second, confirm, formB, ("revision", b.ToString()), ("decision", "confirm")));
        results.Count(r => r.StatusCode == HttpStatusCode.Redirect).ShouldBe(1);
        results.Count(r => r.StatusCode == HttpStatusCode.BadRequest).ShouldBe(1);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.Users.CountAsync(u => u.UpstreamIdentities.Any(i => i.Issuer == issuer && i.SubjectId == subject))).ShouldBe(1);
            (await db.AccountActions.AnyAsync(x => x.Revision == a || x.Revision == b)).ShouldBeFalse();
            string[] actors = owners.Select(id => id.Value.ToString()).ToArray();
            (await db.AuditLogEntries.CountAsync(x => actors.Contains(x.UserId) && x.Action == "Account.LinkDenied")).ShouldBe(1);
        });
    }

    private Task<string> CodeAsync(Guid owner, AccountPurpose purpose) => LinkAsync(fixture, owner, purpose);

    internal static async Task<string> LinkAsync(AppHostFixture host, Guid owner, AccountPurpose purpose)
    {
        using IServiceScope scope = host.CreateScope();
        OpenIdentityStackDbContext db = scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>();
        AccountAction action = await db.AccountActions.SingleAsync(a => a.UserId == new UserId(owner) && a.Purpose == purpose);
        return scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("OpenIdentityStack.AccountLink.v1", purpose.ToString()).Protect(action.Revision.ToString("N"));
    }

    private async Task LoginAsync(HttpClient browser, string? login = null, string? passwordOverride = null)
    {
        const string page = "/Account/Login";
        using HttpResponseMessage response = await PostAsync(browser, page, await browser.GetStringAsync(page),
            ("Email", login ?? this.address), ("Password", passwordOverride ?? this.password), ("returnUrl", "/Account"));
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.ShouldBe("/Account");
    }

    internal static string Field(string html, string name) =>
        Regex.Match(html, $"name=\"{name}\"[^>]+value=\"([^\"]+)\"", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;

    internal static Task<HttpResponseMessage> PostAsync(HttpClient browser, string path, string html, params (string Key, string Value)[] input)
    {
        Dictionary<string, string> data = input.ToDictionary(i => i.Key, i => i.Value);
        data["__RequestVerificationToken"] = Field(html, "__RequestVerificationToken");
        return browser.PostAsync(path, new FormUrlEncodedContent(data));
    }
}
