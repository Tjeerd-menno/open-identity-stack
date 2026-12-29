using Microsoft.Playwright;
using OpenIdentityStack.TestSupport;
using static Microsoft.Playwright.Assertions;

internal static class AccountJourneys
{
    private const string Account = "https://localhost:7440/Account";

    public static async Task RunAsync(IBrowser browser, string password)
    {
        await FirstSignInAsync(browser, password);
        await ProfileAsync(browser, password);
        await AuthenticatorAsync(browser, password);
        await PasskeysAsync(browser, password);
    }

    private static async Task LoginAsync(IPage page, string user, string password, bool factor = false)
    {
        await page.GotoAsync(Account + "/Login?returnUrl=%2FAccount");
        await page.Locator("input[name=Email]").FillAsync(user + "@example.test");
        await page.Locator("input[name=Password]").FillAsync(password);
        if (factor)
        {
            var authenticator = page.GetByLabel("Use an authenticator or recovery code");
            await authenticator.ClickAsync();
            await Expect(authenticator).ToBeCheckedAsync();
        }
        await page.Locator("input[name=Password]").PressAsync("Enter");
    }

    private static async Task FirstSignInAsync(IBrowser browser, string password)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await LoginAsync(page, "setup", password);
        await Expect(page.GetByText("Password change required")).ToBeVisibleAsync();
        var probe = await context.NewPageAsync();
        await probe.GotoAsync(Account);
        await Expect(probe.Locator("input[name=Email]")).ToBeVisibleAsync();
        string updated = "Ua1!" + Guid.NewGuid().ToString("N");
        await page.Locator("#address").FillAsync("setup@example.test");
        await page.Locator("#current").FillAsync(password);
        await page.Locator("#password").FillAsync(updated);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change password" }).ClickAsync();
        await Expect(page.GetByText("Change saved.")).ToBeVisibleAsync();
        await LoginAsync(page, "setup", updated);
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("First sign-in");
        Console.WriteLine("Passed mandatory setup before account access.");
    }

    private static async Task ProfileAsync(IBrowser browser, string password)
    {
        await using var first = await browser.NewContextAsync();
        await using var second = await browser.NewContextAsync();
        var page = await first.NewPageAsync();
        var other = await second.NewPageAsync();
        await LoginAsync(page, "profile", password);
        await LoginAsync(other, "profile", password);
        await Expect(other.Locator("#displayName")).ToHaveValueAsync("Account profile");
        await page.Locator("#displayName").FillAsync("Updated profile");
        await page.Locator("#locale").FillAsync("nl-NL");
        await page.GetByText("Save profile").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Profile saved.");
        await other.Locator("#displayName").FillAsync("Stale edit");
        await other.GetByText("Save profile").ClickAsync();
        await Expect(other.GetByText("Your profile changed.")).ToBeVisibleAsync();
        await other.GotoAsync(Account);
        await Expect(other.Locator("#displayName")).ToHaveValueAsync("Updated profile");
        await Expect(other.Locator("#locale")).ToHaveValueAsync("nl-NL");

        await page.GetByText("Sessions and activity").ClickAsync();
        await Expect(page.Locator("details")).ToHaveCountAsync(2);
        var confirm = page.GetByLabel("Confirm signing out multiple devices");
        await confirm.ClickAsync();
        await Expect(confirm).ToBeCheckedAsync();
        await page.GetByText("Sign out other devices").ClickAsync();
        await Expect(page.Locator("details")).ToHaveCountAsync(1);
        await other.GotoAsync(Account);
        await Expect(other.Locator("input[name=Email]")).ToBeVisibleAsync();

        await page.GotoAsync(Account);
        await page.GetByText("Roles and application consent").ClickAsync();
        await Expect(page.GetByText("No effective roles.")).ToBeVisibleAsync();
        await Expect(page.GetByText("No applications with your consent.")).ToBeVisibleAsync();
        await page.GotoAsync(Account);
        await page.GetByText("Connected identities").ClickAsync();
        await page.Locator("#name").FillAsync("missing-provider");
        await page.GetByText("Sign in with provider").ClickAsync();
        await Expect(page.GetByText("This change is unavailable.")).ToBeVisibleAsync();
        await page.GotoAsync(Account + "/Connections");
        await Expect(page.GetByText("No connected providers.")).ToBeVisibleAsync();

        await page.GotoAsync(Account + "/Email");
        await page.Locator("#address").FillAsync("pending@example.test");
        await page.GetByText("Send verification link").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToContainTextAsync("pending@example.test");
        await page.GotoAsync(Account);
        await Expect(page.GetByText("profile@example.test")).ToBeVisibleAsync();

        string updated = "Ua1!" + Guid.NewGuid().ToString("N");
        await page.GetByText("Change password").ClickAsync();
        await page.Locator("#current").FillAsync(password);
        await page.Locator("#password").FillAsync(updated);
        await page.GetByRole(AriaRole.Button, new() { Name = "Change password" }).ClickAsync();
        await Expect(page.GetByText("Change saved.")).ToBeVisibleAsync();
        await LoginAsync(page, "profile", password);
        await Expect(page.GetByText("Invalid email or password.")).ToBeVisibleAsync();
        await LoginAsync(page, "profile", updated);
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("Updated profile");
        Console.WriteLine("Passed profile concurrency, session revocation, provider denial, pending email and password change.");
    }

    private static async Task AuthenticatorAsync(IBrowser browser, string password)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await LoginAsync(page, "factor", password);
        await page.GetByText("Authenticator and recovery codes", new() { Exact = true }).ClickAsync();
        await page.Locator("#password").FillAsync(password);
        await page.GetByText("Set up authenticator").ClickAsync();
        string key = await page.Locator("main code").InnerTextAsync();
        async Task VerifyAsync(string code)
        {
            await page.Locator("#code").FillAsync(code);
            await page.GetByRole(AriaRole.Button, new() { Name = "Verify", Exact = true }).ClickAsync();
        }
        // Use the previous valid window so sign-in can use a distinct code immediately.
        await VerifyAsync(FixtureAuthenticator.Code(key, -1));
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "factor", password, factor: true);
        await page.GetByText("Cancel and return to sign-in").ClickAsync();
        await page.GotoAsync(Account);
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "factor", password, factor: true);
        await VerifyAsync(FixtureAuthenticator.Code(key, 0));
        await page.GetByText("Authenticator and recovery codes", new() { Exact = true }).ClickAsync();
        await page.Locator("#password").FillAsync(password);
        await page.GetByText("Replace all recovery codes").ClickAsync();
        var codes = page.Locator("main code");
        if (await codes.CountAsync() != 8) throw new InvalidOperationException("Expected eight recovery codes.");
        string recovery = await codes.First.InnerTextAsync();
        await using var lost = await browser.NewContextAsync();
        var replacement = await lost.NewPageAsync();
        await LoginAsync(replacement, "factor", password, factor: true);
        await replacement.GetByText("Lost your authenticator?").ClickAsync();
        await replacement.Locator("#recovery").FillAsync(recovery);
        await replacement.GetByText("Replace authenticator").ClickAsync();
        string next = await replacement.Locator("main code").InnerTextAsync();
        await replacement.Locator("#code").FillAsync(FixtureAuthenticator.Code(next, -1));
        await replacement.GetByRole(AriaRole.Button, new() { Name = "Verify", Exact = true }).ClickAsync();
        await Expect(replacement.Locator("input[name=Email]")).ToBeVisibleAsync();
        await page.GotoAsync(Account);
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "factor", password, factor: true);
        await VerifyAsync(FixtureAuthenticator.Code(next, 0));
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("Account factor");
        Console.WriteLine("Passed authenticator enrollment, cancellation, recovery, session invalidation and reauthentication.");
    }

    private static async Task PasskeysAsync(IBrowser browser, string password)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var cdp = await context.NewCDPSessionAsync(page);
        await cdp.SendAsync("WebAuthn.enable");
        async Task<string> RegisterAsync(int count)
        {
            var device = await cdp.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
            {
                ["options"] = new { protocol = "ctap2", transport = "usb", hasResidentKey = true,
                    hasUserVerification = true, isUserVerified = true, automaticPresenceSimulation = true }
            });
            await page.Locator("#confirm-password").FillAsync(password);
            await page.GetByText("Add a passkey").ClickAsync();
            await Expect(page.Locator("details")).ToHaveCountAsync(count);
            return device!.Value.GetProperty("authenticatorId").GetString()!;
        }

        await LoginAsync(page, "passkey", password);
        await page.GetByText("Passkeys", new() { Exact = true }).ClickAsync();
        string first = await RegisterAsync(1);
        // Unplug the first device. The second must independently authenticate the account.
        await cdp.SendAsync("WebAuthn.removeVirtualAuthenticator", new Dictionary<string, object> { ["authenticatorId"] = first });
        await RegisterAsync(2);
        await page.GetByText("Confirm with a passkey").ClickAsync();
        await page.GetByText("Sign in with a passkey").ClickAsync();
        await page.GetByText("Remove password and use passkeys only").ClickAsync();
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "passkey", password);
        await Expect(page.GetByText("Invalid email or password.")).ToBeVisibleAsync();
        await page.GetByText("Sign in with a passkey").ClickAsync();
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("Account passkey");
        await Expect(page.GetByText("Change password")).ToHaveCountAsync(0);
        Console.WriteLine("Passed WebAuthn registration, backup sign-in and passwordless conversion.");
    }
}
