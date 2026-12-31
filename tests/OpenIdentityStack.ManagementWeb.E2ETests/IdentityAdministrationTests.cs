using System.Text.Json.Nodes;
using Microsoft.Playwright;
using OpenIdentityStack.ManagementWeb.E2ETests.Fixtures;
using static Microsoft.Playwright.Assertions;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

public sealed class IdentityAdministrationTests(ManagementWebAppHostFixture fixture) : ManagementWebPageTest(fixture)
{
    [Fact]
    public async Task RequirePasswordChangeSurvivesReloadAndRemovesTheRepeatedAction()
    {
        Guid id = await Fixture.SeedUserAsync($"setup.{Unique}@example.test", $"Setup {Unique}", "Password123!@456");
        await GotoAsync($"/users/{id}");
        ILocator actions = Page.GetByText("Account actions", new() { Exact = true });
        await actions.ClickAsync();
        await ExpectTextAsync("Sign-in setup.*No pending invitation");
        ILocator require = Page.GetByRole(AriaRole.Button, new() { Name = "End sessions and require password change" });
        await require.ClickAsync();
        ILocator review = Page.GetByRole(AriaRole.Dialog);
        await Expect(review).ToContainTextAsync($"setup.{Unique}@example.test");
        await review.GetByRole(AriaRole.Button, new() { Name = "End sessions", Exact = true }).ClickAsync();
        await ExpectTextAsync("Sign-in setup.*Change required");
        await Page.ReloadAsync();
        await actions.ClickAsync();
        await ExpectTextAsync("Sign-in setup.*Change required");
        await Expect(require).ToHaveCountAsync(0);
        JsonNode status = await ApiGetAsync($"/api/admin/users/{id}/onboarding");
        status["state"]!.ToString().ShouldBe("Change required");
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
        ILocator sources = Page.GetByRole(AriaRole.Combobox, new() { Name = "Source", Exact = true });
        await sources.ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = source, Exact = true }).ClickAsync();
        await Page.GetByText(correlation, new() { Exact = true }).WaitForAsync();
        ILocator search = Page.GetByLabel("Correlation ID");
        await search.FillAsync("no-such-event");
        await Page.GetByText("No events match this correlation ID.").WaitForAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Clear history filter" }).ClickAsync();
        await Expect(search).ToBeFocusedAsync();
        await Page.GetByText(correlation, new() { Exact = true }).WaitForAsync();
        await search.FillAsync(correlation);
        await Page.GetByText("Review the directory attribute mapping.").WaitForAsync();
        await Page.GetByRole(AriaRole.Combobox, new() { Name = "External group" }).ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = source }).ClickAsync();
        await Page.GetByRole(AriaRole.Combobox, new() { Name = "Local group" }).ClickAsync();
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
