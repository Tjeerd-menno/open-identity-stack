using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.ManagementWeb.E2ETests;

public class ManagementWebE2ETestProjectTests
{
    [Fact]
    public void PlaywrightCoverage_ShouldIncludeCompletedDotNetSliceTests()
    {
        string testProjectDirectory = RepositoryFiles.PathTo("tests", "OpenIdentityStack.ManagementWeb.E2ETests");

        File.Exists(Path.Combine(testProjectDirectory, "AuthContinuityTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "ApplicationManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "UserManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "RoleManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "GroupManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "SessionManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "ProviderManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "SettingsManagementTests.cs")).ShouldBeTrue();
        File.Exists(Path.Combine(testProjectDirectory, "ApplicationPermissionsManagementTests.cs")).ShouldBeTrue();
    }
}
