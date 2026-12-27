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
