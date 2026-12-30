using System.Net;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Views;

/// <summary>
/// Integration tests for the Login Razor view.
/// These tests verify the Login view renders correctly with expected content.
/// </summary>
[Collection("AppHostFixtureCollection")]
public class LoginViewTests
{
    private readonly AppHostFixture _fixture;

    public LoginViewTests(AppHostFixture fixture)
    {
        this._fixture = fixture;
    }

    [Fact]
    public async Task Login_Get_RendersLoginFormWithAntiforgeryAndValidation()
    {
        using HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/Account/Login");
        string content = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("text/html");
        content.ShouldContain("Login", Case.Insensitive);
        content.ShouldContain("OpenIdentity<strong>Stack</strong>");
        content.ShouldContain("<h1>Sign in</h1>");
        content.ShouldContain("<form");
        content.ShouldContain("method=\"post\"", Case.Insensitive);
        content.ShouldContain("Email", Case.Insensitive);
        content.ShouldContain("type=\"email\"", Case.Insensitive);
        content.ShouldContain("Password", Case.Insensitive);
        content.ShouldContain("type=\"password\"", Case.Insensitive);
        content.ShouldContain("RememberMe", Case.Insensitive);
        content.ShouldContain("type=\"checkbox\"", Case.Insensitive);
        content.ShouldContain("type=\"submit\"", Case.Insensitive);
        content.ShouldContain("__RequestVerificationToken", Case.Insensitive);
        content.ShouldContain("validation-summary", Case.Insensitive);
        int recovery = content.IndexOf("Forgot your password?", StringComparison.Ordinal);
        recovery.ShouldBeGreaterThan(content.IndexOf("id=\"Password\"", StringComparison.Ordinal));
        recovery.ShouldBeLessThan(content.IndexOf("id=\"RememberMe\"", StringComparison.Ordinal));
        content.IndexOf("Account help and access", StringComparison.Ordinal).ShouldBeGreaterThan(
            content.IndexOf("type=\"submit\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Login_Get_ExplainsFreshSignIn()
    {
        string content = await this._fixture.HttpClient!.GetStringAsync("/Account/Login?fresh=true");
        content.ShouldContain("<h1>Sign in again</h1>");
        content.ShouldContain("confirm your identity");
        content.ShouldContain("name=\"fresh\" value=\"true\"");
        content.ShouldContain("href=\"/Account/Login\">Cancel and return to sign-in");
    }

    [Theory]
    [InlineData("/Account/Connections?provider=sample", "connected identities")]
    [InlineData("/Account/AccessRequests", "temporary access requests")]
    [InlineData("/connect/authorize?client_id=sample", "application sign-in")]
    [InlineData("https://example.org/Account/Passkeys", null)]
    public async Task Login_Get_OnlyLabelsKnownFreshDestinations(string returnUrl, string? label)
    {
        string content = await this._fixture.HttpClient!.GetStringAsync(
            "/Account/Login?fresh=true&returnUrl=" + Uri.EscapeDataString(returnUrl));
        if (label is null)
        {
            content.ShouldNotContain("return to passkey settings");
        }
        else
        {
            content.ShouldContain($"return to {label}.");
        }
        content.ShouldContain("href=\"/Account/Login\">Cancel and return to sign-in");
        content.ShouldNotContain($"href=\"{returnUrl}\">Cancel");
    }

    [Fact]
    public async Task Login_Get_WithReturnUrl_PreservesReturnUrl()
    {
        // Arrange
        string returnUrl = "/dashboard";

        // Act
        HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync($"/Account/Login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        string content = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        // The form action should contain the returnUrl
        content.ShouldContain(returnUrl);
    }
}
