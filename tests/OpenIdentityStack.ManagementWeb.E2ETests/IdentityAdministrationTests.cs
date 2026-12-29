using System.Text.Json.Nodes;
using Microsoft.Playwright;
using OpenIdentityStack.ManagementWeb.E2ETests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

public sealed class IdentityAdministrationTests(ManagementWebAppHostFixture fixture) : ManagementWebPageTest(fixture)
{
    [Fact]
    public async Task InviteAndCancelLeavesAnInactiveAccountWithoutAnOutstandingLink()
    {
        string name = $"Invitee {Unique}";
        await GotoAsync("/users");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Invite user" }).ClickAsync();
        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByLabel("Full name").FillAsync(name);
        await dialog.GetByLabel("Email").FillAsync($"invite.{Unique}@example.test");
        await Expect(dialog.GetByLabel("Temporary password")).ToHaveCountAsync(0);
        IResponse invitation = await Page.RunAndWaitForResponseAsync(
            () => dialog.GetByRole(AriaRole.Button, new() { Name = "Send invitation" }).ClickAsync(),
            response => response.Request.Method == "POST" && new Uri(response.Url).AbsolutePath == "/api/admin/users/invitations");
        invitation.Status.ShouldBe(200);
        var id = Guid.Parse(JsonNode.Parse(await invitation.TextAsync())!["id"]!.ToString());
        await GotoAsync($"/users/{id}");
        await ExpectTextAsync("Sign-in setup.*Pending");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Cancel invitation" }).ClickAsync();
        await ExpectTextAsync("Sign-in setup.*Cancelled");
        await Page.ReloadAsync();
        await ExpectTextAsync("Sign-in setup.*Cancelled");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Resend invitation" })).ToHaveCountAsync(0);
        JsonNode status = await ApiGetAsync($"/api/admin/users/{id}/onboarding");
        status["expiresAt"].ShouldBeNull();
        (await ApiGetAsync($"/api/admin/users/{id}"))["status"]!.ToString().ShouldBe("PendingVerification");
    }

    [Fact]
    public async Task DisconnectedDirectoryPreservesHistoryAndBlocksNewMapping()
    {
        string source = $"source-{Unique}";
        string correlation = Guid.NewGuid().ToString("N");
        Guid id = await Fixture.SeedDisconnectedDirectoryAsync(source, correlation);
        string target = $"Target {Unique}";
        await ApiPostAsync("/api/admin/groups", new { name = target, description = "Directory mapping target" });

        await GotoAsync("/provisioning");
        // The isolated fixture has one persisted source, which the page selects by default.
        await Expect(Page.GetByLabel("Source", new() { Exact = true })).ToHaveValueAsync(source, new() { Timeout = 30000 });
        await Page.GetByText(correlation, new() { Exact = true }).WaitForAsync();
        ILocator search = Page.GetByLabel("Correlation ID");
        await search.FillAsync("no-such-event");
        await Page.GetByText("No matching events.").WaitForAsync();
        await search.FillAsync(correlation);
        await Page.GetByText("Review the directory attribute mapping.").WaitForAsync();
        await Page.GetByLabel("External group").ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = source }).ClickAsync();
        await Page.GetByLabel("Local group").ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = target, Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Preview impact" }).ClickAsync();
        await Page.GetByText("Restore the configured source or disable the mapping.").WaitForAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Approve and apply" })).ToHaveCountAsync(0);
        JsonNode inventory = await ApiGetAsync("/api/admin/provisioning");
        JsonNode group = inventory["groups"]!.AsArray().Single(g => g!["id"]!.ToString() == id.ToString())!;
        group["localGroupId"].ShouldBeNull();
        group["revision"]!.GetValue<long>().ShouldBe(0);
    }
}
