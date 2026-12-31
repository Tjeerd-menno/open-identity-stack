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
            var field = page.Locator("#Password");
            await Expect(field).ToHaveAttributeAsync("type", "password");
            await page.GetByRole(AriaRole.Button, new() { Name = "Show password" }).PressAsync("Enter");
            await Expect(field).ToHaveAttributeAsync("type", "text");
            await page.GetByRole(AriaRole.Button, new() { Name = "Hide password" }).PressAsync("Space");
            await Expect(field).ToHaveAttributeAsync("type", "password");
            var authenticator = page.GetByLabel("Use an authenticator or recovery code");
            await Expect(page.Locator("#factor-help")).ToBeVisibleAsync();
            await Expect(authenticator).ToHaveAccessibleDescriptionAsync(
                "Enter your password first. A single-use recovery code starts authenticator replacement.");
            await authenticator.ClickAsync();
            await Expect(authenticator).ToBeCheckedAsync();
            await Expect(page.Locator("#factor-help")).ToBeVisibleAsync();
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
        await page.GetByRole(AriaRole.Button, new() { Name = "Show new password" }).PressAsync("Enter");
        await Expect(page.Locator("#password")).ToHaveAttributeAsync("type", "text");
        await Expect(page.Locator("#current")).ToHaveAttributeAsync("type", "password");
        await page.GetByRole(AriaRole.Button, new() { Name = "Hide new password" }).PressAsync("Space");
        await Expect(page.Locator("#password")).ToHaveAttributeAsync("type", "password");
        await page.GetByRole(AriaRole.Button, new() { Name = "Change password" }).ClickAsync();
        await Expect(page.GetByText("Change saved.")).ToBeVisibleAsync();
        await LoginAsync(page, "setup", updated);
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("First sign-in");
        Console.WriteLine("Passed mandatory setup before account access.");
    }

    private static async Task KeyboardProfileAsync(IPage page)
    {
        string[] sections = ["Connected identities", "Passkeys", "Change password",
            "Verify or change email", "Authenticator and recovery codes", "Sessions and activity",
            "Roles and application consent", "Request access and view decisions"];
        await Expect(page.GetByRole(AriaRole.Link)).ToHaveCountAsync(sections.Length + 3);
        foreach (string shortcut in new[] { "Sign out", "Security", "Access" })
        {
            await page.Keyboard.PressAsync("Tab");
            await Expect(page.GetByRole(AriaRole.Link, new() { Name = shortcut, Exact = true })).ToBeFocusedAsync();
        }
        foreach (string selector in new[] { "#displayName", "#locale", "#zoneInfo" })
        {
            await page.Keyboard.PressAsync("Tab");
            await Expect(page.Locator(selector)).ToBeFocusedAsync();
        }
        await page.Keyboard.TypeAsync("Invalid/Zone");
        await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Unsaved profile changes");
        await page.Keyboard.PressAsync("Tab");
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save profile" });
        await Expect(save).ToBeFocusedAsync();
        foreach (string section in sections)
        {
            await page.Keyboard.PressAsync("Tab");
            await Expect(page.GetByRole(AriaRole.Link, new() { Name = section, Exact = true })).ToBeFocusedAsync();
        }
        await save.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        const string message = "Enter a time zone such as Europe/Amsterdam.";
        await Expect(page.GetByRole(AriaRole.Alert).Filter(new() { HasText = message })).ToBeVisibleAsync();
        await Expect(page.Locator("#zoneInfo")).ToHaveAccessibleDescriptionAsync(message + " Search by city or time zone.");
        await page.GotoAsync(Account);
    }

    private static async Task SessionErrorsAsync(IPage page)
    {
        await page.GotoAsync(Account + "/Sessions");
        var current = page.Locator("details[open]:not([name])");
        var confirmation = current.GetByLabel("Confirm sign-out");
        await confirmation.ClickAsync();
        await Expect(confirmation).ToBeCheckedAsync();
        // Submit a nonexistent session ID through the real form. The current session must survive.
        await current.Locator("input[name=id]").EvaluateAsync("input => input.value = crypto.randomUUID()");
        await current.GetByText("End this session").ClickAsync();
        await Expect(page.GetByText("Could not end the session. Refresh and retry.")).ToBeVisibleAsync();
        await page.GotoAsync(Account + "/Sessions");
        await Expect(current).ToContainTextAsync("this session");

        // Expire only the sign-in cookie while the session management page is open.
        var cookie = (await page.Context.CookiesAsync()).Single(c => c.Name == ".AspNetCore.Cookies");
        await page.Context.AddCookiesAsync([new Cookie
        {
            Name = cookie.Name, Value = cookie.Value, Domain = cookie.Domain, Path = cookie.Path,
            Secure = true, HttpOnly = true, Expires = 1
        }]);
        await page.ReloadAsync();
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await Expect(page.Locator("details input[name=id], details button[name=operation]")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Active sessions")).ToHaveCountAsync(0);
        await Expect(page.GetByText("Sign out everywhere")).ToHaveCountAsync(0);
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
        await KeyboardProfileAsync(page);
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign out", Exact = true }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Sign out?" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Stay signed in" }).ClickAsync();
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("Account profile");
        await page.Locator("#displayName").FillAsync("Updated profile");
        await page.Locator("#locale").FillAsync("nl-NL");
        await Expect(page.Locator("#language-name")).ToContainTextAsync("Dutch");
        await page.GetByText("Save profile").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Profile saved.");
        await other.Locator("#displayName").FillAsync("Stale edit");
        await other.GetByText("Save profile").ClickAsync();
        await Expect(other.GetByText("Your profile changed.")).ToBeVisibleAsync();
        await other.GotoAsync(Account);
        await Expect(other.Locator("#displayName")).ToHaveValueAsync("Updated profile");
        await Expect(other.Locator("#locale")).ToHaveValueAsync("nl-NL");
        await Expect(other.Locator("#language-name")).ToContainTextAsync("Dutch");

        await page.GetByText("Sessions and activity").ClickAsync();
        var sessions = page.Locator("details:not([name])");
        await Expect(sessions).ToHaveCountAsync(2);
        await page.GetByText("Other devices only").ClickAsync();
        var confirm = page.GetByLabel("End all other sessions");
        await confirm.ClickAsync();
        await Expect(confirm).ToBeCheckedAsync();
        await Expect(page.GetByLabel("End every session")).Not.ToBeCheckedAsync();
        await page.GetByText("Sign out other devices").ClickAsync();
        await Expect(sessions).ToHaveCountAsync(1);
        await other.GotoAsync(Account);
        await Expect(other.Locator("input[name=Email]")).ToBeVisibleAsync();

        await page.GotoAsync(Account);
        await page.GetByText("Roles and application consent").ClickAsync();
        await Expect(page.GetByText("No effective roles.")).ToBeVisibleAsync();
        await Expect(page.GetByText("No applications with your consent.")).ToBeVisibleAsync();
        await page.GotoAsync(Account);
        await page.GetByText("Connected identities").ClickAsync();
        await Expect(page.Locator("#name")).ToBeHiddenAsync();
        await page.GetByText("I have a provider name").ClickAsync();
        await page.Locator("#name").FillAsync("missing-provider");
        await page.GetByText("Sign in with provider").ClickAsync();
        await Expect(page.GetByText("This change is unavailable.")).ToBeVisibleAsync();
        await page.GotoAsync(Account + "/Connections");
        await Expect(page.GetByText("No connected providers.")).ToBeVisibleAsync();

        await page.GotoAsync(Account + "/Email");
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Email delivery is paused");
        await Expect(page.GetByText("Send verification link")).ToHaveCountAsync(0);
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
        await SessionErrorsAsync(page);
        Console.WriteLine("Passed keyboard navigation, accessible validation and session error states.");
        Console.WriteLine("Passed profile concurrency, session revocation, provider denial, paused email and password change.");
    }

    private static async Task AuthenticatorAsync(IBrowser browser, string password)
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await LoginAsync(page, "factor", password);
        await page.GetByText("Authenticator and recovery codes", new() { Exact = true }).ClickAsync();
        await page.Locator("#password").FillAsync(password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Set up authenticator" }).ClickAsync();
        await Expect(page.Locator("h1")).ToHaveTextAsync("Set up your authenticator");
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
        await page.GetByText("Use a recovery code", new() { Exact = true }).ClickAsync();
        await page.Locator("#recovery").FillAsync("invalid-code");
        var denied = await page.RunAndWaitForResponseAsync(
            () => page.GetByText("Replace authenticator").ClickAsync(), Account + "/Authenticator/Verify");
        if (denied.Status != 400 || !denied.Headers["cache-control"].Contains("no-store", StringComparison.Ordinal))
            throw new InvalidOperationException("Expected a non-cacheable verification failure.");
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Verification failed or expired");
        await page.GetByRole(AriaRole.Link, new() { Name = "Sign in again" }).ClickAsync();
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "factor", password, factor: true);
        await VerifyAsync(FixtureAuthenticator.Code(key, 0));
        await page.GetByText("Authenticator and recovery codes", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#password")).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "Remove authenticator" }).ClickAsync();
        await Expect(page.Locator("input[name=operation]")).ToHaveValueAsync("remove");
        await page.GetByRole(AriaRole.Link, new() { Name = "Cancel" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Replace all recovery codes" }).ClickAsync();
        await page.Locator("#password").FillAsync(password);
        await page.Locator("#password").PressAsync("Enter");
        var codes = page.Locator("main code");
        if (await codes.CountAsync() != 8) throw new InvalidOperationException("Expected eight recovery codes.");
        await page.EvaluateAsync("() => { window.print = () => { document.body.dataset.printed = 'yes'; }; }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Print recovery codes" }).ClickAsync();
        await Expect(page.Locator("body")).ToHaveAttributeAsync("data-printed", "yes");
        string recovery = await codes.First.InnerTextAsync();
        await using var lost = await browser.NewContextAsync();
        var replacement = await lost.NewPageAsync();
        await LoginAsync(replacement, "factor", password, factor: true);
        await Expect(replacement.Locator("h1")).ToHaveTextAsync("Verify your sign-in");
        await Expect(replacement.Locator("#code")).ToHaveAccessibleDescriptionAsync("Enter six digits without spaces.");
        await replacement.GetByText("Use a recovery code", new() { Exact = true }).ClickAsync();
        await Expect(replacement.Locator("#code")).ToBeHiddenAsync();
        await replacement.GetByText("Use my authenticator instead").ClickAsync();
        await Expect(replacement.Locator("#code")).ToBeVisibleAsync();
        await Expect(replacement.Locator("#recovery")).ToBeHiddenAsync();
        await replacement.GetByText("Use a recovery code", new() { Exact = true }).ClickAsync();
        await Expect(replacement.Locator("#recovery-help")).ToContainTextAsync("replacing your authenticator");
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

    private static async Task PasskeyDenialsAsync(IPage page, ICDPSession cdp, string device)
    {
        const string challenge = "__Host-ois-passkey";
        var form = page.Locator("form[data-passkey]");
        // Abort the native prompt after the issuer has created a challenge.
        await page.EvaluateAsync("""
            () => {
                const credentials = navigator.credentials;
                credentials.get = options => {
                    delete credentials.get;
                    return credentials.get({ ...options, signal: AbortSignal.abort() });
                };
            }
            """);
        var cancel = await page.RunAndWaitForResponseAsync(() => form.GetByRole(AriaRole.Button).ClickAsync(),
            response => response.Url.EndsWith("/Passkeys/Cancel", StringComparison.Ordinal));
        if (cancel.Status != 204) throw new InvalidOperationException("Cancellation failed");
        await Expect(form.GetByRole(AriaRole.Status)).ToContainTextAsync("cancelled");
        await Expect(form.GetByRole(AriaRole.Status)).ToContainTextAsync("backup passkey");
        if ((await page.Context.CookiesAsync()).Any(c => c.Name == challenge))
            throw new InvalidOperationException("Cancelled challenge retained");

        async Task ExpectSignedOutAsync()
        {
            await page.EvaluateAsync("""
                async () => {
                    const response = await fetch('/Account', { cache: 'no-store' });
                    if (!response.redirected || new URL(response.url).pathname !== '/Account/Login')
                        throw Error('Unexpected signed-in session');
                }
                """);
        }
        await ExpectSignedOutAsync();

        Task<string> OptionsAsync() => form.EvaluateAsync<string>("""
            async form => {
                const response = await fetch(form.dataset.passkey, { method: 'POST', body: new FormData(form) });
                if (!response.ok) throw Error('Could not start assertion');
                return response.text();
            }
            """);
        Task<string> SignAsync(string options, bool verified) => page.EvaluateAsync<string>("""
            async ({ options, verified }) => {
                const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(JSON.parse(options));
                const result = await navigator.credentials.get({ publicKey });
                const flags = new Uint8Array(result.response.authenticatorData)[32];
                if (!!(flags & 4) !== verified) throw Error('Unexpected verification flag');
                const data = JSON.parse(new TextDecoder().decode(result.response.clientDataJSON));
                if (data.origin !== location.origin) throw Error('Unexpected signed origin');
                return JSON.stringify(result.toJSON());
            }
            """, new { options, verified });
        async Task DeniedAsync(string assertion)
        {
            await form.EvaluateAsync("""
                async (form, assertion) => {
                    const body = new FormData(form);
                    body.set('credential', assertion);
                    const response = await fetch(form.action, { method: 'POST', body, redirect: 'error' });
                    if (response.status !== 400 || !(await response.text()).includes('Could not verify the passkey'))
                        throw Error('Expected passkey rejection');
                }
                """, assertion);
            await ExpectSignedOutAsync();
        }

        await cdp.SendAsync("WebAuthn.setResponseOverrideBits", new Dictionary<string, object>
        {
            ["authenticatorId"] = device, ["isBadUV"] = true
        });
        await DeniedAsync(await SignAsync(await OptionsAsync(), false));
        await cdp.SendAsync("WebAuthn.setResponseOverrideBits", new Dictionary<string, object>
        {
            ["authenticatorId"] = device, ["isBadUV"] = false
        });

        // Keep the relying party, but sign on a different port to exercise the origin check.
        string options = await OptionsAsync();
        var original = (await page.Context.CookiesAsync()).Single(c => c.Name == challenge);
        const string alternate = "https://localhost:7443/passkey-test";
        await page.RouteAsync(alternate, route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<title>Alternate origin</title>" }));
        await page.GotoAsync(alternate);
        string wrongOrigin = await SignAsync(options, true);
        await page.GotoAsync(Account + "/Login?returnUrl=%2FAccount");
        await DeniedAsync(wrongOrigin);

        // A fresh valid signature over the consumed challenge must fail even with its cookie restored.
        await page.Context.AddCookiesAsync([new Cookie
        {
            Name = challenge, Value = original.Value, Url = "https://localhost:7440/", Secure = true, HttpOnly = true
        }]);
        if (!(await page.Context.CookiesAsync()).Any(c => c.Name == challenge && c.Value == original.Value))
            throw new InvalidOperationException("Challenge cookie was not restored");
        await DeniedAsync(await SignAsync(options, true));
        Console.WriteLine("Passed WebAuthn cancellation, verification, origin and challenge replay denials.");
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
            await page.Locator("#deviceName").FillAsync($"Office key {count}");
            await page.GetByText("Add a passkey").ClickAsync();
            await Expect(page.Locator("details")).ToHaveCountAsync(count);
            var registered = page.Locator("details").Filter(new() { HasText = $"Office key {count}" });
            await Expect(registered.Locator("summary")).ToContainTextAsync($"Office key {count}");
            await Expect(registered.Locator("form[action$='/Passkeys/Remove'] button")).ToContainTextAsync($"Remove Office key {count}");
            return device!.Value.GetProperty("authenticatorId").GetString()!;
        }

        await LoginAsync(page, "passkey", password);
        await page.GetByText("Passkeys", new() { Exact = true }).ClickAsync();
        string first = await RegisterAsync(1);
        // Unplug the first device. The second must independently authenticate the account.
        await cdp.SendAsync("WebAuthn.removeVirtualAuthenticator", new Dictionary<string, object> { ["authenticatorId"] = first });
        string backup = await RegisterAsync(2);
        await page.GetByText("Confirm with a passkey").ClickAsync();
        await page.GetByText("Sign in with a passkey").ClickAsync();
        var review = page.Locator("details").Filter(new() { HasText = "Office key 1" });
        await review.Locator("summary").ClickAsync();
        await Expect(review.Locator("time")).ToBeVisibleAsync();
        await Expect(review).ToContainTextAsync("Active passkeys after removal: 1");
        await review.Locator("form[action$='/Passkeys/Remove'] button").ClickAsync();
        await Expect(review.GetByRole(AriaRole.Checkbox)).ToBeFocusedAsync();
        await review.Locator("summary").ClickAsync();
        var backupConfirmation = page.GetByLabel("I can sign in with a backup passkey");
        await Expect(backupConfirmation).Not.ToBeCheckedAsync();
        await backupConfirmation.ClickAsync();
        await Expect(backupConfirmation).ToBeCheckedAsync();
        await page.GetByText("Remove password and use passkeys only").ClickAsync();
        await Expect(page.Locator("input[name=Email]")).ToBeVisibleAsync();
        await LoginAsync(page, "passkey", password);
        await Expect(page.GetByText("Invalid email or password.")).ToBeVisibleAsync();
        await PasskeyDenialsAsync(page, cdp, backup);
        await page.GetByText("Sign in with a passkey").ClickAsync();
        await Expect(page.Locator("#displayName")).ToHaveValueAsync("Account passkey");
        await Expect(page.GetByText("Change password")).ToHaveCountAsync(0);
        await page.GetByText("Passkeys", new() { Exact = true }).ClickAsync();
        await Expect(page.Locator("#confirm-password")).ToHaveCountAsync(0);
        await Expect(page.Locator("details form[action$='/Passkeys/Remove'] button")).ToHaveCountAsync(0);
        var currentKey = page.Locator("details").Filter(new() { HasText = "Used for this sign-in" });
        await Expect(currentKey.Locator("summary")).ToContainTextAsync("Office key 2");
        await currentKey.Locator("summary").ClickAsync();
        var rename = currentKey.Locator("form[action$='/Passkeys/Rename']");
        await rename.Locator("input[name=deviceName]").FillAsync("Backup key");
        await rename.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(page.Locator("summary").Filter(new() { HasText = "Backup key" })).ToContainTextAsync("Used for this sign-in");
        await page.RouteAsync(Account + "/Passkeys/Options", route => route.FulfillAsync(new() { Status = 400 }));
        await page.GetByText("Add a passkey").ClickAsync();
        var status = page.GetByRole(AriaRole.Status);
        await Expect(status).ToContainTextAsync("existing passkey");
        await Expect(status).Not.ToContainTextAsync("password");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "Sign in again with a passkey" })).ToBeVisibleAsync();
        Console.WriteLine("Passed WebAuthn registration, backup sign-in and passwordless conversion.");
    }
}
