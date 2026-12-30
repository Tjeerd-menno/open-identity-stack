using System.Text.RegularExpressions;
using Microsoft.Playwright;
using OpenIdentityStack.ManagementWeb.E2ETests.Fixtures;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

/// <summary>E2E coverage for the ManagementWeb Authentication settings screen (real admin API).</summary>
public sealed class SettingsManagementTests : ManagementWebPageTest
{
    public SettingsManagementTests(ManagementWebAppHostFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task OperatorCanViewAuthenticationSettings()
    {
        await GotoAsync("/providers/settings");
        await Page.GetByRole(AriaRole.Heading, new() { Name = "Authentication settings", Exact = true }).WaitForAsync();
        await Page.GetByText("Default sign-in", new() { Exact = true }).WaitForAsync();
        await Page.GetByLabel(new Regex("Local password fallback", RegexOptions.IgnoreCase)).WaitForAsync();
        ILocator currentConfig = Page.GetByText("Current configuration", new() { Exact = true });
        await currentConfig.WaitForAsync();
        (await currentConfig.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanToggleLocalFallback()
    {
        await GotoAsync("/providers/settings");
        await Page.GetByText("Default sign-in", new() { Exact = true }).WaitForAsync();
        // The Mantine Switch input is visually hidden; force the click.
        await Page.GetByLabel(new Regex("Local password fallback", RegexOptions.IgnoreCase))
            .ClickAsync(new LocatorClickOptions { Force = true });
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Apply sign-in change", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex("Local fallback updated", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }
}
