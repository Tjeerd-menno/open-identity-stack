using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Admin;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class AccessRequestTests(AppHostFixture fixture)
{
    [Fact]
    public async Task Reviewer_CannotReviewOwnRequestOrReadQueueWithIncompletePermissions()
    {
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"admin-{Guid.NewGuid():N}@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Admin", password));
        Role elevated = Role.Create($"admin-{Guid.NewGuid():N}", "Admin", null).Value;
        elevated.SetPermissions(["*"]);
        Role role = Role.Create($"role-{Guid.NewGuid():N}", "Custom", null).Value;
        var request = new RoleAccessRequest { UserId = user, RoleId = role.Id, DurationMinutes = 30, Justification = "Maintenance" };
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, elevated, RoleAssignment.ForUser(user, elevated.Id).Value, request);
            await db.SaveChangesAsync();
        });
        const string api = "/api/admin/access-requests";
        using HttpClient limited = await fixture.CreateAuthenticatedClientAsync($"limited-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["roles:read", "roles:assign"]);
        (await limited.GetAsync(api)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, password, ["*"]);
        using HttpClient client = session.Client;
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await client.PostAsync($"{api}/{request.Id}/approve", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.PostAsync($"{api}/{request.Id}/deny", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.RoleAccessRequests.SingleAsync(row => row.Id == request.Id)).Approved.ShouldBeNull();
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "AccessRequest.ReviewBlocked" &&
                entry.EntityId == request.Id.ToString())).ShouldBeTrue();
        });
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    public async Task Request_IsPrivateAndReviewedOnce(string decision)
    {
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"requester-{Guid.NewGuid():N}@example.test";
        string reviewer = $"reviewer-{Guid.NewGuid():N}@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Requester", password));
        var admin = new UserId(await fixture.CreateTestUserAsync(reviewer, "Reviewer", password));
        Role elevated = Role.Create($"admin-{Guid.NewGuid():N}", "Admin", null).Value;
        elevated.SetPermissions(["*"]);
        Role role = Role.Create($"custom-{Guid.NewGuid():N}", "Reports", "Internal administration notes").Value;
        role.SetPermissions(["system:metrics"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(role, elevated, RoleAssignment.ForUser(admin, elevated.Id).Value);
            await db.SaveChangesAsync();
        });

        const string page = "/Account/AccessRequests";
        const string api = "/api/admin/access-requests";
        using HttpClient browser = fixture.CreateClient(allowAutoRedirect: false);
        (await browser.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string login = await browser.GetStringAsync("/Account/Login");
        using HttpResponseMessage signedIn = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email, ["Password"] = password, ["returnUrl"] = page, ["__RequestVerificationToken"] = Token(login)
        }));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string form = await browser.GetStringAsync(page);
        string intro = form[..form.IndexOf("id=\"request-access\"", StringComparison.Ordinal)];
        intro.ShouldContain("Your time starts at approval");
        intro.ShouldContain("sign in again to use the role");
        form.ShouldContain("/access-requests.js");
        form.ShouldContain($"data-name=\"{role.Name}\"");
        form.ShouldContain("aria-describedby=\"role-name role-purpose\"");
        form.ShouldContain("Ask your administrator what this role allows");
        form.ShouldNotContain("Internal administration notes");
        form.ShouldContain("href=\"/Account\">My Account");
        form.ShouldContain("<textarea id=\"reason\"");
        form.ShouldContain("One line, up to 250 characters.");
        form.IndexOf("id=\"reason-help\"", StringComparison.Ordinal).ShouldBeLessThan(
            form.IndexOf("<textarea id=\"reason\"", StringComparison.Ordinal));
        form.ShouldContain("aria-describedby=\"duration-help\"");
        form.ShouldContain("Show full role names");
        form.ShouldNotContain("renew access");
        form.ShouldContain(role.Id.Value.ToString());
        form.ShouldNotContain(elevated.Id.Value.ToString());
        var fields = new Dictionary<string, string>
        {
            ["roleId"] = role.Id.Value.ToString(), ["durationMinutes"] = "15", ["justification"] = "   ",
            ["__RequestVerificationToken"] = Token(form), ["userId"] = admin.Value.ToString()
        };
        using HttpResponseMessage missingReason = await browser.PostAsync(page, new FormUrlEncodedContent(fields));
        missingReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string retry = await missingReason.Content.ReadAsStringAsync();
        retry.ShouldContain($"value=\"{role.Id.Value}\" selected");
        retry.ShouldContain("value=\"15\"");
        retry.ShouldContain("href=\"#reason\"");
        retry.ShouldContain("/field-errors.js");
        retry.ShouldContain("aria-describedby=\"reason-error reason-help\"");
        fields["justification"] = role.Name;
        fields["roleId"] = elevated.Id.Value.ToString();
        using HttpResponseMessage blocked = await browser.PostAsync(page, new FormUrlEncodedContent(fields));
        blocked.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string rejected = await blocked.Content.ReadAsStringAsync();
        rejected.ShouldNotContain(elevated.Id.Value.ToString());
        rejected.ShouldContain("href=\"#role\"");
        rejected.ShouldContain("aria-describedby=\"role-error role-name role-purpose\"");
        rejected.ShouldContain($">{role.Name}</textarea>");
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "AccessRequest.SubmissionBlocked" &&
                entry.UserId == user.Value.ToString() && entry.EntityId == elevated.Id.Value.ToString())).ShouldBeTrue();
            (await db.RoleAccessRequests.AnyAsync(row => row.RoleId == elevated.Id)).ShouldBeFalse();
        });
        fields["roleId"] = role.Id.Value.ToString();
        (await browser.PostAsync(page, new FormUrlEncodedContent(fields))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await browser.PostAsync(page, new FormUrlEncodedContent(fields))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await browser.GetStringAsync(page)).ShouldContain("Pending");
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, reviewer, password, ["*"]);
        using HttpClient client = session.Client;
        PendingAccessRequest[] pending = (await client.GetFromJsonAsync<PendingAccessRequest[]>(api))!;
        PendingAccessRequest request = pending.Single(row => row.RoleId == role.Id.Value);
        request.UserId.ShouldBe(user.Value);
        request.Justification.ShouldBe(role.Name);
        string path = $"{api}/{request.Id}/{decision}";
        (await client.PostAsync(path, null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.RoleAccessRequests.SingleAsync(row => row.Id == request.Id)).Approved.ShouldBeNull();
            (await db.RoleAssignments.AnyAsync(row => row.RoleId == role.Id)).ShouldBeFalse();
        });
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await client.PostAsync(path, null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PostAsync(path, null)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        string history = await browser.GetStringAsync(page);
        int requests = history.IndexOf("id=\"requests\"", StringComparison.Ordinal);
        int start = history.IndexOf("<summary>", requests, StringComparison.Ordinal);
        string summary = history[start..history.IndexOf("</summary>", start, StringComparison.Ordinal)];
        summary.ShouldContain(decision == "approve" ? "Approved" : "Denied");
        summary.ShouldContain($"<bdi>Reports ({role.Name})</bdi>");
        if (decision == "approve")
        {
            summary.ShouldContain("Scheduled expiry");
            string active = history[..history.IndexOf("id=\"request-access\"", StringComparison.Ordinal)];
            active.ShouldContain($"<bdi>Reports ({role.Name})</bdi>");
            active.ShouldContain("Expires <time");
            active.ShouldContain("Sign in again to use this access");
            active.ShouldContain("/Account/Login?fresh=true", Case.Insensitive);
            history.ShouldContain("href=\"#requests\"");
        }
        else
        {
            history.ShouldNotContain("Sign in again to use this access");
            history.ShouldNotContain("/Account/Login?fresh=true", Case.Insensitive);
        }
        await fixture.ExecuteDbContextAsync(async db =>
        {
            RoleAccessRequest row = await db.RoleAccessRequests.SingleAsync(item => item.Id == request.Id);
            row.Approved.ShouldBe(decision == "approve");
            row.Reviewer.ShouldBe(admin.Value.ToString());
            RoleAssignment? grant = await db.RoleAssignments.SingleOrDefaultAsync(item => item.RoleId == role.Id);
            if (decision == "deny") { grant.ShouldBeNull(); }
            else
            {
                grant.ShouldNotBeNull();
                grant.ExpiresAtUnixSeconds.ShouldBe(row.GrantedUntil);
                (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "User.TemporaryRoleAssigned" &&
                    entry.EntityId == user.Value.ToString() && entry.Details!.Contains(row.Justification))).ShouldBeTrue();
                (row.GrantedUntil!.Value - row.ReviewedAt!.Value.ToUnixTimeSeconds()).ShouldBeInRange(899L, 900L);
                db.RoleAssignments.Remove(grant);
                await db.SaveChangesAsync();
            }
        });
        if (decision == "approve")
        {
            string revoked = await browser.GetStringAsync(page);
            revoked.ShouldContain("Approved");
            revoked.ShouldNotContain("Sign in again to use this access");
            revoked.ShouldNotContain("Your request won’t extend the current grant");
        }
    }

    private static string Token(string html) => WebUtility.HtmlDecode(Regex.Match(html,
        "<input[^>]+name=\"__RequestVerificationToken\"[^>]+value=\"(?<value>[^\"]+)\"", RegexOptions.IgnoreCase).Groups["value"].Value);
}
