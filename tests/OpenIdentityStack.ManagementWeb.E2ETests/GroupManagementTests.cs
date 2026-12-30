using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using OpenIdentityStack.ManagementWeb.E2ETests.Fixtures;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

/// <summary>E2E coverage for the ManagementWeb Groups list and group detail (real admin API).</summary>
public sealed class GroupManagementTests : ManagementWebPageTest
{
    private Guid _groupId;
    private string _groupName = "";
    private string _memberName = "";
    private string _candidateName = "";

    public GroupManagementTests(ManagementWebAppHostFixture fixture) : base(fixture)
    {
    }

    protected override async Task SeedAsync()
    {
        _groupName = $"Engineering {Unique}";
        _memberName = $"Ada Lovelace {Unique}";
        _candidateName = $"Grace Hopper {Unique}";

        JsonNode group = await ApiPostAsync("/api/admin/groups", new
        {
            name = _groupName,
            description = "Platform engineering",
        });
        _groupId = Guid.Parse(group["id"]!.GetValue<string>());

        Guid adaId = await Fixture.SeedUserAsync($"ada.member.{Unique}@northwind.io", _memberName, "Password123!@456");
        await Fixture.SeedUserAsync($"grace.candidate.{Unique}@northwind.io", _candidateName, "Password123!@456");
        HttpResponseMessage addMember = await Api.PostAsync($"/api/admin/groups/{_groupId}/members/{adaId}", content: null);
        addMember.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task OperatorCanBrowseGroupsAndOpenDetail()
    {
        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _groupName, Exact = true }).WaitForAsync();
        await Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Members", RegexOptions.IgnoreCase) }).WaitForAsync();
        ILocator memberRow = Page.GetByText(_memberName);
        await memberRow.WaitForAsync();
        (await memberRow.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanCreateAGroup()
    {
        await GotoAsync("/groups");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Create group", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        string name = $"Design {Unique}";
        await dialog.GetByLabel("Group name").FillAsync(name);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Create group", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex($"Created {Regex.Escape(name)}", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanAddAMemberToAGroup()
    {
        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _groupName, Exact = true }).WaitForAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add members", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Search users" }).FillAsync(_memberName);
        await Assertions.Expect(dialog.GetByRole(AriaRole.Checkbox, new() { Name = $"Already a member {_memberName}" })).ToBeDisabledAsync();
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Search users" }).FillAsync(_candidateName);
        await dialog.GetByText(_candidateName).WaitForAsync();
        ILocator candidate = dialog.GetByRole(AriaRole.Checkbox, new() { Name = $"Add {_candidateName}" });
        await candidate.ClickAsync();
        (await candidate.IsCheckedAsync()).ShouldBeTrue();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Review (1)", Exact = true }).ClickAsync();
        await Assertions.Expect(dialog.GetByText("These users will receive access granted through this group.")).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(candidate).ToBeFocusedAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add member", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex("Member added", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanRemoveAMemberFromAGroup()
    {
        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Heading, new() { Name = _groupName, Exact = true }).WaitForAsync();
        await Page.GetByText(_memberName).WaitForAsync();

        ILocator row = Page.Locator("tbody tr", new() { Has = Page.GetByText(_memberName) }).First;
        await row.GetByRole(AriaRole.Button, new() { Name = "Row actions" }).ClickAsync();
        await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Remove from group", Exact = true }).ClickAsync();
        ILocator review = Page.GetByRole(AriaRole.Dialog);
        await Assertions.Expect(review).ToContainTextAsync(_memberName);
        await Assertions.Expect(review).ToContainTextAsync(_groupName);
        await review.GetByRole(AriaRole.Button, new() { Name = "Remove member", Exact = true }).ClickAsync();

        await ExpectTextAsync("Member removed");
    }

    [Fact]
    public async Task OperatorCanAddAMappingToAGroup()
    {
        // Role mappings are persisted by role id, so the modal offers a role picker rather than a
        // free-text field. Seed a role with a unique display name to select unambiguously.
        string roleName = $"Mapping Role {Unique}";
        await ApiPostAsync("/api/admin/roles", new
        {
            name = $"mapping-role-{Unique}",
            displayName = roleName,
            description = roleName,
            permissions = MappingRolePermissions,
            acknowledgeWildcardGrant = false,
        });

        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Mappings", RegexOptions.IgnoreCase) }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add mapping", Exact = true }).ClickAsync();

        ILocator dialog = Page.GetByRole(AriaRole.Dialog);
        await dialog.GetByPlaceholder("Select a role").ClickAsync();
        await Page.GetByRole(AriaRole.Option, new() { Name = $"{roleName} (mapping-role-{Unique})", Exact = true }).ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add mapping", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex("Mapping added", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanRemoveAMappingFromAGroup()
    {
        // Seed a claim mapping through the real API so the Mappings tab has one to remove.
        // The endpoint returns no body, so POST directly rather than through ApiPostAsync.
        string mappingValue = $"removable-{Unique}";
        HttpResponseMessage addMapping = await Api.PostAsJsonAsync(
            $"/api/admin/groups/{_groupId}/mappings",
            new { type = "Claim", value = mappingValue });
        addMapping.EnsureSuccessStatusCode();

        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Tab, new() { NameRegex = new Regex("Mappings", RegexOptions.IgnoreCase) }).ClickAsync();
        await Page.GetByText(mappingValue, new() { Exact = true }).WaitForAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).First.ClickAsync();
        await Page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Remove mapping", Exact = true }).ClickAsync();
        await Page.GetByText(new Regex("Mapping removed", RegexOptions.IgnoreCase)).WaitForAsync();
        ILocator removedMapping = Page.GetByText(mappingValue, new() { Exact = true });
        await removedMapping.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        (await removedMapping.IsVisibleAsync()).ShouldBeFalse();
    }

    [Fact]
    public async Task OperatorCanEditGroupSettings()
    {
        await GotoAsync($"/groups/{_groupId}");
        await Page.GetByRole(AriaRole.Tab, new() { Name = "Settings", Exact = true }).ClickAsync();

        await Page.GetByLabel("Description").FillAsync("Platform engineering and tooling");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save changes", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex("Group updated", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task OperatorCanDeleteAGroup()
    {
        // Seed a throwaway group so the shared group survives for other tests.
        JsonNode group = await ApiPostAsync("/api/admin/groups", new
        {
            name = $"Disposable {Unique}",
            description = (string?)null,
        });
        var disposableId = Guid.Parse(group["id"]!.GetValue<string>());

        await GotoAsync($"/groups/{disposableId}");
        await Page.GetByRole(AriaRole.Tab, new() { Name = "Settings", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Delete group", Exact = true }).ClickAsync();
        ILocator deleteDialog = Page.GetByRole(AriaRole.Dialog);
        await deleteDialog.GetByRole(AriaRole.Button, new() { Name = "Delete group", Exact = true }).ClickAsync();

        ILocator toast = Page.GetByText(new Regex("Group deleted", RegexOptions.IgnoreCase));
        await toast.WaitForAsync();
        await Page.WaitForURLAsync(new Regex(@"/groups/?$"));
        (await toast.IsVisibleAsync()).ShouldBeTrue();
    }

    private static readonly string[] MappingRolePermissions = ["users:read"];
}
