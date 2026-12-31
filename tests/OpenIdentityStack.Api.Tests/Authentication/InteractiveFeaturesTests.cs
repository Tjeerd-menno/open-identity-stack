using System.Formats.Cbor;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Authentication;

[Collection("AppHostFixtureCollection")]
public sealed partial class InteractiveFeaturesTests(AppHostFixture fixture)
{
    private const string origin = "https://issuer.example.com";
    private readonly string password = $"Aa1!{Guid.NewGuid():N}";

    [Fact]
    public async Task Playground_RedeemsPublicClientCodeAndDisplaysOnlyOneResult()
    {
        await fixture.CreatePlaygroundClientAsync();
        using HttpClient client = fixture.CreateClient(false);
        await this.LoginAsync(client);
        string form = await client.GetStringAsync("/playground");
        form.ShouldContain("Register this client");
        form.IndexOf("Register this client", StringComparison.Ordinal).ShouldBeLessThan(
            form.IndexOf("Run authorization flow", StringComparison.Ordinal));
        using HttpResponseMessage forbidden = await PostAsync(client, "/playground", form, ("scopes", "ois.admin"));
        forbidden.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage start = await PostAsync(client, "/playground", form, ("scopes", "profile"));
        start.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Uri location = start.Headers.Location!;
        location.AbsolutePath.ShouldBe("/connect/authorize");
        QueryHelpers.ParseQuery(location.Query)["code_challenge_method"].ToString().ShouldBe("S256");
        string response = await client.GetStringAsync(location);
        using HttpResponseMessage callback = await client.PostAsync("/playground/callback", new FormUrlEncodedContent(
            Regex.Matches(response, "name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"", RegexOptions.None, TimeSpan.FromSeconds(1))
                .ToDictionary(match => match.Groups[1].Value, match => WebUtility.HtmlDecode(match.Groups[2].Value))));
        callback.Headers.Location!.ToString().ShouldBe("/playground");
        string result = await client.GetStringAsync("/playground");
        result.ShouldContain("ID token validated");
        result.ShouldContain("openid profile");
        result.ShouldNotContain("access_token");
        (await client.GetStringAsync("/playground")).ShouldNotContain("ID token validated");
    }

    [Fact]
    public async Task Passkey_RegistersVerifiesAndRemovesWithOneUseChallenges()
    {
        using HttpClient owner = fixture.CreateClient(false);
        await this.LoginAsync(owner);
        string page = await owner.GetStringAsync("/Account/Passkeys");
        page.ShouldContain("aria-describedby=\"passkey-name-help\"");
        using HttpResponseMessage denied = await PostAsync(owner, "/Account/Passkeys/Options", page, ("register", "true"), ("password", "incorrect"));
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage options = await PostAsync(owner, "/Account/Passkeys/Options", page, ("register", "true"), ("password", this.password));
        options.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var creation = JsonDocument.Parse(await options.Content.ReadAsStringAsync());
        string handle = creation.RootElement.GetProperty("user").GetProperty("id").GetString()!;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] id = RandomNumberGenerator.GetBytes(32);
        string registration = Credential(key, id, handle, creation.RootElement.GetProperty("challenge").GetString()!, true);
        using HttpResponseMessage registered = await PostAsync(owner, "/Account/Passkeys/Finish", page, ("credential", registration));
        registered.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        using HttpResponseMessage replay = await PostAsync(owner, "/Account/Passkeys/Finish", page, ("credential", registration));
        replay.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        string record = Convert.ToHexString(SHA256.HashData(id));
        const string rename = "/Account/Passkeys/Rename";
        string registeredKeys = await owner.GetStringAsync("/Account/Passkeys");
        registeredKeys.ShouldContain(rename);
        registeredKeys.ShouldContain("Name this passkey");
        registeredKeys.ShouldContain("class=\"btn-secondary danger\">Remove ");
        registeredKeys.ShouldNotContain("Used for this sign-in");
        (await PostAsync(owner, rename, registeredKeys, ("id", record), ("deviceName", "Office")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(owner, rename, registeredKeys, ("id", record), ("deviceName", "Office\u202E"), ("password", this.password)))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpClient other = fixture.CreateClient(false);
        await this.LoginAsync(other);
        (await PostAsync(other, rename, await other.GetStringAsync("/Account/Passkeys"),
            ("id", record), ("deviceName", "Other"), ("password", this.password))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PostAsync(owner, rename, registeredKeys,
            ("id", record), ("deviceName", "  Office <USB>  "), ("password", this.password))).StatusCode.ShouldBe(HttpStatusCode.Redirect);

        using HttpClient browser = fixture.CreateClient(false);
        browser.DefaultRequestHeaders.Add("Origin", origin);
        string login = await browser.GetStringAsync("/Account/Login");
        login.ShouldContain("/passkeys.js");
        (await browser.GetStringAsync("/passkeys.js")).ShouldContain("navigator.credentials.get");
        using HttpResponseMessage request = await PostAsync(browser, "/Account/Passkeys/Options", login);
        request.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var assertion = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
        string proof = Credential(key, id, handle, assertion.RootElement.GetProperty("challenge").GetString()!, false);
        using HttpResponseMessage cancelled = await PostAsync(browser, "/Account/Passkeys/Cancel", login);
        cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using HttpResponseMessage cancelledProof = await PostAsync(browser, "/Account/Passkeys/Finish", login, ("credential", proof));
        cancelledProof.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage retryLogin = await PostAsync(browser, "/Account/Passkeys/Options", login);
        using var fresh = JsonDocument.Parse(await retryLogin.Content.ReadAsStringAsync());
        proof = Credential(key, id, handle, fresh.RootElement.GetProperty("challenge").GetString()!, false);
        using HttpResponseMessage verified = await PostAsync(browser, "/Account/Passkeys/Finish", login, ("credential", proof), ("returnUrl", "/Account/Passkeys"));
        verified.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        string list = await browser.GetStringAsync("/Account/Passkeys");
        list.ShouldContain("Used for this sign-in");
        list.ShouldContain("<bdi>Office &lt;USB&gt;</bdi>");
        list.ShouldNotContain("Name this passkey");
        (await PostAsync(browser, rename, list, ("id", record), ("deviceName", "Backup"))).StatusCode.ShouldBe(HttpStatusCode.Redirect);
        await fixture.ExecuteDbContextAsync(async db =>
        {
            string ownerId = (await db.Passkeys.SingleAsync(item => item.Id == record)).UserId.Value.ToString();
            (await db.AuditLogEntries.CountAsync(entry => entry.Action == "Passkey.Renamed" && entry.EntityId == ownerId))
                .ShouldBe(2);
        });
        list.ShouldContain(record);
        list.ShouldContain("Active passkeys after removal: <strong>0</strong>");
        list.ShouldContain("name=\"removalConfirmed\" value=\"true\" required");
        using HttpResponseMessage unconfirmed = await PostAsync(browser, "/Account/Passkeys/Remove", list, ("id", record));
        unconfirmed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using HttpResponseMessage removed = await PostAsync(browser, "/Account/Passkeys/Remove", list, ("id", record), ("removalConfirmed", "true"));
        removed.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await browser.GetStringAsync("/Account/Passkeys")).ShouldNotContain(record);
        using HttpClient revoked = fixture.CreateClient(false);
        revoked.DefaultRequestHeaders.Add("Origin", origin);
        string retry = await revoked.GetStringAsync("/Account/Login");
        using HttpResponseMessage retryRequest = await PostAsync(revoked, "/Account/Passkeys/Options", retry);
        using var retryOptions = JsonDocument.Parse(await retryRequest.Content.ReadAsStringAsync());
        string retryProof = Credential(key, id, handle, retryOptions.RootElement.GetProperty("challenge").GetString()!, false);
        using HttpResponseMessage rejected = await PostAsync(revoked, "/Account/Passkeys/Finish", retry, ("credential", retryProof));
        rejected.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Email", "email-error")]
    [InlineData("Password", "password-error")]
    public async Task Login_LinksMissingFieldToItsError(string field, string error)
    {
        using HttpClient client = fixture.CreateClient(false);
        const string login = "/Account/Login";
        using HttpResponseMessage retry = await PostAsync(client, login, await client.GetStringAsync(login),
            ("Email", field == "Email" ? "" : "someone@example.test"), ("Password", field == "Password" ? "" : this.password),
            ("UseAuthenticator", "true"), ("RememberMe", "true"));
        string html = await retry.Content.ReadAsStringAsync();
        html.ShouldContain("name=\"UseAuthenticator\" value=\"true\" checked=\"checked\"");
        html.ShouldContain("name=\"RememberMe\" value=\"true\" checked=\"checked\"");
        html.ShouldContain($"href=\"#{field}\"");
        html.ShouldContain($"id=\"{error}\"");
        html.ShouldContain("/field-errors.js");
        html.ShouldContain($"aria-describedby=\"{error}\"");
        html.ShouldContain("aria-invalid=\"true\"");
        html.ShouldNotContain(this.password);
    }

    [Theory]
    [InlineData("https://unrelated.example.com")]
    [InlineData("https://issuer.example.com:8443")]
    public async Task Passkey_RequiresConfiguredOrigin(string otherOrigin)
    {
        using HttpClient client = fixture.CreateClient(false);
        string html = await client.GetStringAsync("/Account/Login");
        client.DefaultRequestHeaders.Add("Origin", otherOrigin);
        using HttpResponseMessage response = await PostAsync(client, "/Account/Passkeys/Options", html);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private async Task LoginAsync(HttpClient client)
    {
        client.DefaultRequestHeaders.Add("Origin", origin);
        string email = $"interactive-{Guid.NewGuid():N}@example.test";
        await fixture.CreateTestUserAsync(email, "Interactive user", this.password);
        string login = await client.GetStringAsync("/Account/Login");
        using HttpResponseMessage signedIn = await PostAsync(client, "/Account/Login", login, ("Email", email), ("Password", this.password));
        signedIn.StatusCode.ShouldBe(HttpStatusCode.Redirect);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string html, params (string Name, string Value)[] fields)
    {
        Dictionary<string, string> values = fields.ToDictionary(item => item.Name, item => item.Value);
        values["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"",
            RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value;
        return client.PostAsync(path, new FormUrlEncodedContent(values));
    }

    internal static string Credential(ECDsa key, byte[] id, string handle, string challenge, bool create, bool verified = true, byte counter = 1)
    {
        byte[] clientData = JsonSerializer.SerializeToUtf8Bytes(new { type = create ? "webauthn.create" : "webauthn.get", challenge, origin });
        byte[] rp = SHA256.HashData(Encoding.UTF8.GetBytes("issuer.example.com"));
        var response = new Dictionary<string, string> { ["clientDataJSON"] = WebEncoders.Base64UrlEncode(clientData) };
        if (create)
        {
            ECPoint point = key.ExportParameters(false).Q;
            var cose = new CborWriter();
            cose.WriteStartMap(5);
            cose.WriteInt32(1); cose.WriteInt32(2);
            cose.WriteInt32(3); cose.WriteInt32(-7);
            cose.WriteInt32(-1); cose.WriteInt32(1);
            cose.WriteInt32(-2); cose.WriteByteString(point.X!);
            cose.WriteInt32(-3); cose.WriteByteString(point.Y!);
            cose.WriteEndMap();
            byte[] data = [.. rp, verified ? (byte)0x45 : (byte)0x41, 0, 0, 0, 0, .. new byte[16], 0, (byte)id.Length, .. id, .. cose.Encode()];
            var attestation = new CborWriter();
            attestation.WriteStartMap(3);
            attestation.WriteTextString("fmt"); attestation.WriteTextString("none");
            attestation.WriteTextString("authData"); attestation.WriteByteString(data);
            attestation.WriteTextString("attStmt"); attestation.WriteStartMap(0); attestation.WriteEndMap();
            attestation.WriteEndMap();
            response["attestationObject"] = WebEncoders.Base64UrlEncode(attestation.Encode());
        }
        else
        {
            byte[] data = [.. rp, verified ? (byte)0x05 : (byte)0x01, 0, 0, 0, counter];
            byte[] signed = [.. data, .. SHA256.HashData(clientData)];
            response["authenticatorData"] = WebEncoders.Base64UrlEncode(data);
            response["userHandle"] = handle;
            response["signature"] = WebEncoders.Base64UrlEncode(key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        }

        string rawId = WebEncoders.Base64UrlEncode(id);
        return JsonSerializer.Serialize(new { id = rawId, rawId, type = "public-key", response, clientExtensionResults = new { } });
    }
}
