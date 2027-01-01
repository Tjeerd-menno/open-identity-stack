using System.Text.Json.Nodes;
using OpenIdentityStack.Configuration.Cli;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Configuration.Tests;

public sealed class AuthorizationTests
{
    private static string Example(string file) => RepositoryFiles.ReadAllText("contracts", "configuration", "examples", file);
    private static Manifest Sample => Document.Parse(Example("identity.yaml"), true);
    private static string Cases => Example("authorization.json");

    [Fact]
    public void Evaluate_SeparatesRoleAndClientCeilings()
    {
        Manifest manifest = Sample;
        var suite = AuthorizationSuite.Parse(Cases, false, manifest);
        manifest.Roles[0] = manifest.Roles[0] with { Permissions = ["orders:order:read", "orders:order:process"] };
        manifest.Grants[1] = manifest.Grants[1] with { DelegatedPermissions = ["orders:order:read"] };
        var report = AuthorizationReport.Evaluate(manifest, suite);
        report.Failed.ShouldBe(0);
        report.Cases[0].Assertions[1].Reason.ShouldBe("delegatedPermissions");
        report.Cases[1].Permissions.ShouldBe(["orders:order:process"]);
        manifest.Grants[0] = manifest.Grants[0] with { DelegatedPermissions = manifest.Roles[0].Permissions };
        manifest.Grants[1] = manifest.Grants[1] with { ApplicationPermissions = [] };
        AuthorizationReport.Evaluate(manifest, suite).Failed.ShouldBe(2);
        manifest.Roles[0] = Sample.Roles[0];
        report = AuthorizationReport.Evaluate(manifest, suite);
        report.Cases[0].Assertions[1].Reason.ShouldBe("role permissions");
        report.Cases[1].Permissions.ShouldBeEmpty();
    }

    [Fact]
    public void Evaluate_WildcardsStayInsideTheMappedNamespaceAndResource()
    {
        Manifest manifest = Sample;
        manifest = manifest with { Namespaces = [.. manifest.Namespaces, manifest.Namespaces[0] with { Id = "others" }] };
        manifest.Roles[0] = manifest.Roles[0] with { Permissions = ["orders:order:*", "others:order:*"] };
        manifest.Grants[0] = manifest.Grants[0] with { DelegatedPermissions = ["orders:order:*"] };
        manifest.Grants[1] = manifest.Grants[1] with { ApplicationPermissions = ["orders:order:*"] };
        string json = Document.Json(manifest);
        Should.Throw<ConfigurationException>(() => Document.Parse(json, false));
        manifest = Document.Parse(json, false, forTests: true);
        var suite = AuthorizationSuite.Parse(Cases.Replace("orders:order:process", "others:order:read", StringComparison.Ordinal), false, manifest);
        var report = AuthorizationReport.Evaluate(manifest, suite);
        report.Cases.ShouldAllBe(c => c.Permissions.Length == 2 && c.Permissions.All(p => p.StartsWith("orders:", StringComparison.Ordinal)));
        report.Cases[0].Assertions[1].Reason.ShouldBe("resource namespace mapping");
        manifest.Grants[0] = manifest.Grants[0] with { Scope = "unrelated.api" };
        Should.Throw<ConfigurationException>(() => AuthorizationReport.Evaluate(manifest, suite)).Message.ShouldContain("explicit grant");
    }

    [Fact]
    public void Evaluate_RejectsMissingInputsInsteadOfPassingDenials()
    {
        Manifest manifest = Sample;
        var suite = AuthorizationSuite.Parse(Cases, false, manifest);
        Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(Cases, false, manifest with { Namespaces = [] }));
        Should.Throw<ConfigurationException>(() => AuthorizationReport.Evaluate(manifest with { Grants = [manifest.Grants[0]] }, suite));
        manifest.Applications[1] = manifest.Applications[1] with { Profile = "Web" };
        Should.Throw<ConfigurationException>(() => AuthorizationReport.Evaluate(manifest, suite)).Message.ShouldContain("incompatible principal");
    }

    [Fact]
    public async Task Command_UsesTheResolvedOverlayWithoutHttp()
    {
        string PathTo(string file) => RepositoryFiles.PathTo("contracts", "configuration", "examples", file);
        using var http = new HttpClient(new NoRequests());
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        using var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        string[] args = ["config", "test", PathTo("identity.yaml"), "--tests", PathTo("authorization.json"), "--json", "--overlay"];
        async Task<int> Run(string file) => await Program.RunAsync([.. args, PathTo(file)], output, error, http, TestContext.Current.CancellationToken);
        (await Run("staging.yaml")).ShouldBe(0);
        JsonNode.Parse(output.ToString())!["failed"]!.GetValue<int>().ShouldBe(0);
        output.GetStringBuilder().Clear();
        (await Run("widened.yaml")).ShouldBe(2);
        JsonNode report = JsonNode.Parse(output.ToString())!;
        report["failed"]!.GetValue<int>().ShouldBe(2);
        report["cases"]![1]!["name"]!.GetValue<string>().ShouldBe("reporting-worker");
        error.ToString().ShouldBeEmpty();
    }

    private sealed class NoRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException("An offline test attempted HTTP.");
    }

    [Fact]
    public void Parse_ResolvesTheSameCasesInBothFormats()
    {
        var yaml = AuthorizationSuite.Parse(Example("authorization.yaml"), true, Sample);
        var json = AuthorizationSuite.Parse(Cases, false, Sample);
        Document.Json(yaml).ShouldBe(Document.Json(json));
        json.Cases.Select(c => c.Name).ShouldBe(["orders-reader", "reporting-worker"]);
        Array.Reverse(json.Cases);
        Document.Json(AuthorizationSuite.Parse(Document.Json(json), false, Sample)).ShouldBe(Document.Json(yaml));
    }

    [Theory]
    [InlineData("name", "\"\"")]
    [InlineData("clientId", "\"unknown\"")]
    [InlineData("scope", "\"unknown\"")]
    [InlineData("roles", "[]")]
    [InlineData("roles", "[\"unknown\"]")]
    [InlineData("roles", "[\"orders-reader\",\"orders-reader\"]")]
    [InlineData("principal", "\"user\"")]
    [InlineData("deny", "[\"orders:order:procss\"]")]
    [InlineData("deny", "[\"orders:order:read\"]")]
    [InlineData("allow", "[\"orders:order:*\"]")]
    [InlineData("allow", "[null]")]
    [InlineData("clientSecret", "\"seeded-secret\"")]
    public void Parse_ReportsCaseAndFieldWithoutValues(string field, string value)
    {
        JsonNode root = JsonNode.Parse(Cases)!;
        root["cases"]![0]![field] = JsonNode.Parse(value);
        string error = Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(root.ToJsonString(), false, Sample)).Message;
        error.ShouldContain($"$.cases[0].{field}");
        error.ShouldNotContain("seeded-secret");
    }

    [Fact]
    public void Parse_IdentifiesTheSecondDuplicateName()
    {
        string duplicate = Cases.Replace("reporting-worker", "orders-reader", StringComparison.Ordinal);
        Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(duplicate, false, Sample)).Message.ShouldContain("$.cases[1].name");
    }

    [Fact]
    public void Parse_RejectsEmptyAssertionsAndMachineRoles()
    {
        var suite = AuthorizationSuite.Parse(Cases, false, Sample);
        suite.Cases[1] = suite.Cases[1] with { Allow = [], Deny = [] };
        Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(Document.Json(suite), false, Sample)).Message.ShouldContain("$.cases[1].allow");
        suite.Cases[1] = suite.Cases[1] with { Roles = ["orders-reader"] };
        Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(Document.Json(suite), false, Sample)).Message.ShouldContain("$.cases[1].roles");
    }

    [Theory]
    [InlineData("cases: [", true)]
    [InlineData("cases: []\ncases: []", true)]
    [InlineData("{", false)]
    [InlineData("{\"apiVersion\":\"openidentitystack.io/authorization-tests/v1\",\"cases\":[]}", false)]
    [InlineData("{\"apiVersion\":\"v2\",\"cases\":[]}", false)]
    public void Parse_RejectsMalformedOrEmptySuites(string input, bool yaml)
    {
        Should.Throw<ConfigurationException>(() => AuthorizationSuite.Parse(input, yaml, Sample));
    }
}
