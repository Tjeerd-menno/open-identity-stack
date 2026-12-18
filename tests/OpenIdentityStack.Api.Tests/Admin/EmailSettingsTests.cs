using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Infrastructure.Identity;
using SharedKernel;

namespace OpenIdentityStack.Api.Tests.Admin;

public sealed class EmailSettingsTests(AppHostFixture fixture)
{
    [Fact]
    public async Task TemplateRestoreRequiresFreshApprovalAndPreservesBothVersions()
    {
        const string templates = "/api/admin/email-settings/templates";
        const string versions = templates + "/denied/versions";
        using HttpClient limited = await fixture.CreateAuthenticatedClientAsync($"limited-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["system:metrics"]);
        (await limited.GetAsync(versions)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await limited.GetAsync(versions + "/1")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"editor-{Guid.NewGuid():N}@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Editor", password));
        Role elevated = Role.Create($"editor-{Guid.NewGuid():N}", "Editor", null).Value;
        elevated.SetPermissions(["*"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(elevated, RoleAssignment.ForUser(user, elevated.Id).Value);
            await db.SaveChangesAsync();
        });
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, password, ["*"]);
        using HttpClient client = session.Client;
        MailVersionInfo before = (await client.GetFromJsonAsync<MailVersionInfo[]>(versions))!.First();
        string originalPath = $"{versions}/{before.Number}";
        MailDraft original = (await client.GetFromJsonAsync<MailDraft>(originalPath))!;
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        MailDraft change = original with { Subject = "Reviewed", Body = "See {{account_url}}" };
        using HttpResponseMessage saved = await client.PutAsJsonAsync(templates, change);
        MailDraft current = (await saved.Content.ReadFromJsonAsync<MailTemplateView>())!.Draft;
        string restore = originalPath + "/restore";
        var input = new { currentRevision = current.Revision };
        client.DefaultRequestHeaders.Remove("X-OIS-Administrative-Approval");
        (await client.PostAsJsonAsync(restore, input)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await client.PostAsJsonAsync(versions + "/999999/restore", input)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync($"{versions}/{before.Number + 1}/restore", input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using HttpResponseMessage restored = await client.PostAsJsonAsync(restore, input);
        restored.StatusCode.ShouldBe(HttpStatusCode.OK);
        MailDraft result = (await restored.Content.ReadFromJsonAsync<MailTemplateView>())!.Draft;
        result.Subject.ShouldBe(original.Subject);
        result.Body.ShouldBe(original.Body);
        result.Revision.ShouldNotBe(original.Revision);
        (await client.PostAsJsonAsync(restore, input)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        MailVersionInfo[] history = (await client.GetFromJsonAsync<MailVersionInfo[]>(versions))!;
        history[0].Number.ShouldBe(before.Number + 2);
        history[0].RestoredFrom.ShouldBe(before.Number);
        history[0].PublishedBy.ShouldBe(user.Value.ToString());
        history[0].PublishedAt.ShouldNotBeNull();
        (await client.GetFromJsonAsync<MailDraft>($"{versions}/{history[1].Number}")).ShouldBe(current);
        (await client.GetFromJsonAsync<MailDraft>(originalPath)).ShouldBe(original);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "EmailTemplate.Restored" &&
                entry.UserId == user.Value.ToString())).ShouldBeTrue();
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "EmailSettings.Denied" &&
                entry.UserId == user.Value.ToString())).ShouldBeTrue();
        });
    }

    [Fact]
    public async Task AdminSettingsRequireApprovalAndKeepCredentialsPrivate()
    {
        const string api = "/api/admin/email-settings";
        using HttpClient limited = await fixture.CreateAuthenticatedClientAsync($"limited-{Guid.NewGuid():N}", "fixture-secret",
            administrativePermissions: ["system:metrics"]);
        (await limited.GetAsync(api)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        const string history = api + "/deliveries";
        (await limited.GetAsync(history)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        const string templates = api + "/templates";
        (await limited.GetAsync(templates)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        string password = $"Aa1!{Guid.NewGuid():N}";
        string email = $"admin-{Guid.NewGuid():N}@example.test";
        var user = new UserId(await fixture.CreateTestUserAsync(email, "Admin", password));
        Role elevated = Role.Create($"admin-{Guid.NewGuid():N}", "Admin", null).Value;
        elevated.SetPermissions(["*"]);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            db.AddRange(elevated, RoleAssignment.ForUser(user, elevated.Id).Value);
            await db.SaveChangesAsync();
        });
        HumanAdministrativeSession session = await HumanAdministrativeSession.SignInAsync(fixture, email, password, ["*"]);
        using HttpClient client = session.Client;
        MailConfiguration initial = (await client.GetFromJsonAsync<MailConfiguration>(api))!;
        var settings = new MailConfiguration(initial.Revision, false, "smtp.example.test", 587, "mailer",
            "sender@example.test", ["review@example.test"], "https://admin.example.test/access-requests",
            "https://login.example.test/Account/AccessRequests", false);
        string secret = Guid.NewGuid().ToString();
        var body = new { settings, password = secret };
        (await client.PutAsJsonAsync(api, body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var test = new { revision = initial.Revision, recipient = "other@example.test" };
        (await client.PostAsJsonAsync(api + "/test", test)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        string retry = $"{history}/{Guid.NewGuid()}/retry";
        (await client.PostAsJsonAsync(retry, new { failures = 1 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        MailTemplateView[] all = (await client.GetFromJsonAsync<MailTemplateView[]>(templates))!;
        all.Length.ShouldBe(3);
        MailDraft submitted = all.Single(item => item.Draft.Kind == "submitted").Draft;
        using HttpResponseMessage preview = await client.PostAsJsonAsync(templates + "/preview", submitted with { Subject = "Review {{duration_minutes}}" });
        (await preview.Content.ReadFromJsonAsync<MailContent>())!.Subject.ShouldBe("Review 60");
        (await client.PutAsJsonAsync(templates, submitted)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        client.DefaultRequestHeaders.Add("X-OIS-Administrative-Approval", "acknowledge");
        (await client.PutAsJsonAsync(templates, submitted with { Body = "{{justification}}" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PutAsJsonAsync(templates, submitted)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync(templates, submitted)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await client.PostAsJsonAsync(retry, new { failures = 1 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync(history + "?status=failed&page=1")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync(history + "?status=bogus")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage saved = await client.PutAsJsonAsync(api, body);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await saved.Content.ReadAsStringAsync()).ShouldNotContain(secret);
        string json = await client.GetStringAsync(api);
        json.ShouldNotContain(secret);
        json.ShouldNotContain("protectedPassword");
        MailConfiguration updated = (await client.GetFromJsonAsync<MailConfiguration>(api))!;
        updated.HasPassword.ShouldBeTrue();
        updated.Revision.ShouldNotBe(initial.Revision);
        (await client.PostAsJsonAsync(api + "/test", test with { revision = updated.Revision })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await client.PutAsJsonAsync(api, body)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            (await db.AuditLogEntries.AnyAsync(entry => entry.Action == "EmailSettings.Denied" &&
                entry.UserId == user.Value.ToString())).ShouldBeTrue();
            (await db.AuditLogEntries.AnyAsync(entry => entry.Details != null && entry.Details.Contains(secret))).ShouldBeFalse();
        });
    }
}
