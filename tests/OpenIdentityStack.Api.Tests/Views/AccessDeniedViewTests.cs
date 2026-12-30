using System.Net;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Views;

/// <summary>
/// Integration tests for the AccessDenied Razor view.
/// These tests verify the AccessDenied view renders correctly with expected content.
/// </summary>
[Collection("AppHostFixtureCollection")]
public class AccessDeniedViewTests
{
    private readonly AppHostFixture _fixture;

    public AccessDeniedViewTests(AppHostFixture fixture)
    {
        this._fixture = fixture;
    }

    [Fact]
    public async Task AccessDenied_Get_ExplainsDenialAndLinksHomeWithoutExposingErrors()
    {
        using HttpResponseMessage response = await this._fixture.HttpClient!.GetAsync("/Account/AccessDenied");
        string content = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("text/html");
        content.ShouldContain("Access Denied", Case.Insensitive);
        content.ShouldContain("permission", Case.Insensitive);
        content.ShouldContain("administrator");
        content.ShouldContain("Switch account");
        content.ShouldContain("/Account/Login?fresh=", Case.Insensitive);
        content.ShouldContain("href=\"/\"", Case.Insensitive);
        content.ShouldContain("home", Case.Insensitive);
        content.ShouldContain("<html", Case.Insensitive);
        content.ShouldContain("</html>", Case.Insensitive);
        content.ShouldNotContain("Exception", Case.Insensitive);
        content.ShouldNotContain("StackTrace", Case.Insensitive);
    }
}
