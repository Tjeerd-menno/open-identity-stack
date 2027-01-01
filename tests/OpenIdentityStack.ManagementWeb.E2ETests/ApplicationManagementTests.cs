using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;
using SharedKernel;
using OpenIdentityStack.ManagementWeb.E2ETests.Fixtures;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

/// <summary>E2E coverage for the ManagementWeb Applications list and detail (real admin API).</summary>
public sealed class ApplicationManagementTests : ManagementWebPageTest
{
    private static readonly string[] WebGrantTypes = ["authorization_code", "refresh_token"];
    private static readonly string[] WebScopes = ["openid", "profile"];
    private static readonly string[] WebRedirectUris = ["https://app.northwind.io/callback"];

    private Guid _appId;
    private string _appName = "";

    public ApplicationManagementTests(ManagementWebAppHostFixture fixture) : base(fixture)
    {
    }

    protected override async Task SeedAsync()
    {
        _appName = $"Northwind Web {Unique}";
        _appId = await SeedConfidentialWebAppAsync(_appName);

        // Add an explicit, listable client secret so the Credentials tab has one to revoke.
        await ApiPostAsync($"/api/admin/applications/{_appId}/credentials/client-secrets", new
        {
            description = "Seed secret",
            revokeExisting = false,
        });
    }

    private async Task<Guid> SeedConfidentialWebAppAsync(string displayName)
    {
        JsonNode app = await ApiPostAsync("/api/admin/applications", new
        {
            clientId = $"northwind-web-{Unique}-{Guid.NewGuid():N}",
            displayName,
            description = (string?)null,
            profile = "Web",
            clientType = "Confidential",
            allowedGrantTypes = WebGrantTypes,
            allowedScopes = WebScopes,
            redirectUris = WebRedirectUris,
            postLogoutRedirectUris = Array.Empty<string>(),
            requirePkce = true,
            requireConsent = false,
        });
        return Guid.Parse(app["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task OperatorCanAcknowledgeAndResolveHealthAlert()
    {
        const string address = "health@example.test";
        var sender = new HealthSink();
        var protection = new EphemeralDataProtectionProvider();
        IOptions<AccessMailOptions> options = Options.Create(new AccessMailOptions
        {
            Enabled = true, Administrators = [address], ReviewUrl = "https://admin.example.test/access-requests"
        });
        await using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        var worker = new AccessMailWorker(services.GetRequiredService<IServiceScopeFactory>(), options, sender,
            NullLogger<AccessMailWorker>.Instance, protection);
        async Task Evaluate()
        {
            await using OpenIdentityStackDbContext db = await Fixture.OpenStoreAsync();
            var mail = new AccessMailSettings(db, options, protection, sender);
            await new HealthFindings(db, new DateTimeProvider(), mail).CredentialsAsync(default);
            await worker.ProcessAsync(db, default);
        }
        await using OpenIdentityStackDbContext store = await Fixture.OpenStoreAsync();
        var route = new HealthSubscription
        {
            Categories = ["credentials"], Severities = ["warning", "critical"], Recipients = [address], Recovery = true
        };
        store.HealthSubscriptions.Add(route);
        await store.SaveChangesAsync();
        try
        {
            JsonNode credential = await ApiPostAsync($"/api/admin/applications/{_appId}/credentials/client-secrets",
                new { expiresAt = DateTimeOffset.UtcNow.AddDays(12), revokeExisting = false });
            string id = credential["credentialId"]!.GetValue<string>();
            await Evaluate();
            await GotoAsync("/identity-health");
            await Page.GetByRole(AriaRole.Button, new() { Name = $"Acknowledge {_appId}/{id}" }).ClickAsync();
            await Page.GetByText("Acknowledged · warning").First.WaitForAsync();
            await Page.GetByRole(AriaRole.Link, new() { Name = "Open application credential" }).First.ClickAsync();
            await Page.WaitForURLAsync($"**/applications/{_appId}?tab=credentials&credentialId={id}");
            await ApiPostAsync($"/api/admin/applications/{_appId}/credentials/client-secrets",
                new { description = "Replacement", revokeExisting = true });
            await Evaluate();
            await GotoAsync("/identity-health");
            await Page.GetByLabel("Finding status").SelectOptionAsync("Resolved");
            await Page.GetByText("Delivery recovered · sent · 0 failures").First.WaitForAsync();
            (await Page.GetByText(id, new() { Exact = false }).First.IsVisibleAsync()).ShouldBeTrue();
            sender.Subjects.ShouldContain("Identity health · credentials warning (14d)");
            sender.Subjects.ShouldContain("Identity health · credentials recovered");
        }
        finally
        {
            store.HealthSubscriptions.Remove(route);
            await store.SaveChangesAsync();
        }
    }

    private sealed class HealthSink : IAccessMailSender
    {
        internal List<string> Subjects { get; } = [];
        public Task SendAsync(AccessMailOptions options, string recipient, string subject, string body, CancellationToken ct)
        {
            Subjects.Add(subject);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task OperatorCanBrowseApplicationsAndOpenDetail()
    {
        await GotoAsync("/applications");
        await Page.GetByRole(AriaRole.Heading, new() { Name = "Applications", Exact = true }).WaitForAsync();
        await Page.GetByText(_appName).WaitForAsync();

        await GotoAsync($"/applications/{_appId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _appName, Exact = true }).WaitForAsync();
        await Page.GetByRole(AriaRole.Tab, new() { Name = "Overview", Exact = true }).WaitForAsync();
        ILocator credentialsTab = Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Credentials", RegexOptions.IgnoreCase) });
        await credentialsTab.WaitForAsync();
        (await credentialsTab.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanInspectAndExportEffectiveAccess()
    {
        await GotoAsync($"/applications/{_appId}?tab=effective");
        await Page.GetByRole(AriaRole.Combobox, new() { Name = "Protected resource" }).ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { NameRegex = new Regex("ois[.]admin") }).ClickAsync();
        await Page.GetByLabel("Permission key").FillAsync("users:read");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Find access" }).ClickAsync();
        await ExpectTextAsync("No active application grant");
        await Page.GetByLabel("Application scope").SelectOptionAsync(new SelectOptionValue { Label = "All applications" });
        await Page.GetByLabel("Principal type").SelectOptionAsync("user");
        ILocator details = Page.GetByRole(AriaRole.Button, new() { Name = "View paths for E2E Admin via management-web-client" });
        await details.PressAsync("Enter");
        await Page.GetByRole(AriaRole.Dialog).WaitForAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(details).ToBeFocusedAsync();
        IDownload download = await Page.RunAndWaitForDownloadAsync(() =>
            Page.GetByRole(AriaRole.Button, new() { Name = "Export CSV" }).ClickAsync());
        using StreamReader reader = new(await download.CreateReadStreamAsync());
        string csv = await reader.ReadToEndAsync();
        csv.ShouldContain("management-web-client");
        csv.ShouldContain("users:read");
        csv.ShouldNotContain(_appId.ToString());
        await GotoAsync($"/applications/{_appId}?tab=resources");
        await Page.GetByRole(AriaRole.Combobox, new() { Name = "Protected resource" }).ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { NameRegex = new Regex("ois[.]admin") }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "View effective access across applications" }).ClickAsync();
        await Assertions.Expect(Page.GetByLabel("Application scope")).ToHaveValueAsync("");
        await Page.GetByLabel("Permission key").FillAsync("users:read");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Find access" }).ClickAsync();
        await details.WaitForAsync();
    }

    [Fact]
    public async Task OperatorCanRegisterAnApplication()
    {
        string display = $"Northwind Service {Unique}";
        await GotoAsync("/applications");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create application", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByLabel("Display name").FillAsync(display);
        await dialog.GetByLabel("Client ID").FillAsync($"northwind-svc-{Unique}");
        // Machine-to-machine needs no redirect URIs, keeping the form deterministic.
        await dialog.GetByLabel("Application profile").ClickAsync();
        await Page.GetByRole(AriaRole.Listbox).GetByRole(AriaRole.Option, new() { Name = "Machine-to-machine", Exact = true }).ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Create application", Exact = true }).ClickAsync();

        // The modal closes on success and the new application appears in the list.
        await Page.GetByText(display).WaitForAsync();
        (await Page.GetByText(display).IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanAddAClientSecret()
    {
        await GotoAsync($"/applications/{_appId}");
        await Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Credentials", RegexOptions.IgnoreCase) }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add secret", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Generate secret", Exact = true }).ClickAsync();

        await Page.GetByText(new Regex("Client secret created", RegexOptions.IgnoreCase)).WaitForAsync();
        ILocator copyButton = Page.GetByRole(AriaRole.Button, new() { Name = "Copy", Exact = true });
        await copyButton.WaitForAsync();
        (await copyButton.IsVisibleAsync()).ShouldBeTrue();
        await Page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Done", Exact = true })).ToBeDisabledAsync();
        await Assertions.Expect(copyButton).ToBeVisibleAsync();
    }

    [Fact]
    public async Task OperatorCanEditOAuthConfiguration()
    {
        await GotoAsync($"/applications/{_appId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _appName, Exact = true }).WaitForAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Edit OAuth configuration", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByText("Edit OAuth configuration").WaitForAsync();
        await dialog.GetByPlaceholder("Add a scope").FillAsync("email");
        await dialog.GetByPlaceholder("Add a scope").PressAsync("Enter");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save configuration", Exact = true }).ClickAsync();

        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        (await dialog.IsVisibleAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task OperatorCanRevokeAClientSecret()
    {
        await GotoAsync($"/applications/{_appId}");
        await Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Credentials", RegexOptions.IgnoreCase) }).ClickAsync();

        // The seeded confidential app already has its initial secret credential.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Revoke Client secret" }).First.ClickAsync();
        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Revoke", Exact = true }).ClickAsync();

        ILocator revokedToast = Page.GetByText(new Regex("Credential revoked", RegexOptions.IgnoreCase));
        await revokedToast.WaitForAsync();
        (await revokedToast.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanDisableAndReEnableAnApplication()
    {
        await GotoAsync($"/applications/{_appId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _appName, Exact = true }).WaitForAsync();

        await Page.GetByRole(AriaRole.Tab, new() { Name = "Settings", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Disable", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Disable application", Exact = true }).ClickAsync();
        await Page.GetByText(new Regex("Application updated", RegexOptions.IgnoreCase)).WaitForAsync();
        await Page.GetByText("Disabled", new() { Exact = true }).First.WaitForAsync();

        // The same control now re-enables the application.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Enable", Exact = true }).ClickAsync();
        await Page.GetByText(new Regex("Application updated", RegexOptions.IgnoreCase)).WaitForAsync();
        ILocator activeBadge = Page.GetByText("Active", new() { Exact = true }).First;
        await activeBadge.WaitForAsync();
        (await activeBadge.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task SearchDrivesTheApplicationsQuery()
    {
        await GotoAsync("/applications");
        await Page.GetByLabel("Search applications").FillAsync(_appName);
        await Page.GetByText(_appName).WaitForAsync();

        // A term that matches nothing exercises the query round-trip: the row drops out.
        await Page.GetByLabel("Search applications").FillAsync($"no-such-app-{Unique}");
        await Page.GetByText(_appName).WaitForAsync(new() { State = WaitForSelectorState.Detached });
        (await Page.GetByText(_appName).IsVisibleAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task OperatorCanDeleteAnApplication()
    {
        Guid disposableId = await SeedConfidentialWebAppAsync($"Disposable App {Unique}");

        await GotoAsync($"/applications/{disposableId}");
        await Page.GetByRole(AriaRole.Tab, new() { Name = "Settings", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Delete application", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Delete application", Exact = true }).ClickAsync();

        await ExpectTextAsync("Application deleted");
        await Page.WaitForURLAsync(new Regex(@"/applications/?$"));
    }
}
