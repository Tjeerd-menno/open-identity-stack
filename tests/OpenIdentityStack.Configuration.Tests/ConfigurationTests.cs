using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using OpenIdentityStack.Admin.Client;
using OpenIdentityStack.Configuration.Cli;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Configuration.Tests;

public sealed class ConfigurationTests
{
    private static string Sample => RepositoryFiles.ReadAllText("contracts", "configuration", "examples", "identity.json");
    private static Manifest Desired => Document.Parse(Sample, false);
    private static Snapshot Empty => new(new(Manifest.Version), [], []);
    private const string issuer = "https://issuer.example.test/";

    [Fact]
    public void Overlay_ReplacesOnlySpecifiedSetsAndBindsTheResolvedInput()
    {
        string yaml = RepositoryFiles.ReadAllText("contracts", "configuration", "examples", "staging.yaml");
        string json = RepositoryFiles.ReadAllText("contracts", "configuration", "examples", "production.json");
        Manifest staging = Document.Parse(Sample, false, yaml, true);
        Manifest production = Document.Parse(Sample, false, json);
        staging.Applications[0].RedirectUris.ShouldBe(["https://staging.example.test/callback"]);
        production.Applications[0].RedirectUris.ShouldBe(["https://production.example.test/callback"]);
        Desired.Applications[0].RedirectUris.ShouldBe(["https://portal.example.test/callback"]);
        Document.Json(staging.Roles).ShouldBe(Document.Json(production.Roles));
        Planning.Review(issuer, staging, Empty, null).ManifestDigest.ShouldNotBe(Planning.Review(issuer, production, Empty, null).ManifestDigest);
        Manifest reduced = Document.Parse(Sample, false, """{"roles":[{"name":"orders-reader","permissions":[]}]}""");
        reduced.Roles.Single().Permissions.ShouldBeEmpty();
        Manifest same = Document.Parse(Sample, false, """{"roles":[]}""");
        Document.Json(same).ShouldBe(Document.Json(Desired));
    }

    [Theory]
    [InlineData("""{"roles":[{"name":"orders-reader"},{"name":"orders-reader"}]}""")]
    [InlineData("""{"roles":[{"name":"orders-reader","permissions":["absent:order:write"]}]}""")]
    [InlineData("""{"applications":[{"clientId":"orders-spa","clientSecret":"seeded-secret"}]}""")]
    [InlineData("""{"providers":[{"name":"workforce","displayName":"Staff","authority":"seeded-secret"}]}""")]
    [InlineData("""{"providers":[{"name":"workforce","displayName":"Staff","trustEmailVerification":true}]}""")]
    [InlineData("""{"roles":[],"roles":[]}""")]
    public void Overlay_RejectsAmbiguousProtectedAndUnresolvedValues(string overlay)
    {
        Should.Throw<ConfigurationException>(() => Document.Parse(Sample, false, overlay)).Message.ShouldNotContain("seeded-secret");
    }

    [Fact]
    public async Task Inventory_ExcludesNonportableGroupsWithoutBlockingOtherDescriptionChanges()
    {
        using FixtureHandler handler = MetadataInventoryHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        Snapshot live = await Inventory.ReadAsync(http, TestContext.Current.CancellationToken, groups: true);

        live.Manifest.Groups!.Single().Name.ShouldBe("Support");
        live.Observed.Single().Key.ShouldBe("group/Support");
        foreach (string key in new[] { "group/Sales/EMEA", "group/Notes", "group/Protected" })
        {
            live.Excluded.ShouldContain(key);
        }
        Manifest desired = new(Manifest.Version) { Groups = [new GroupDefinition("Support", "new")] };
        Planning.Review(issuer, desired, live, null).Steps.Single().Action.ShouldBe("update");
    }

    [Fact]
    public async Task Inventory_ExcludesNonportableProvidersWithoutBlockingOtherLabelChanges()
    {
        using FixtureHandler handler = MetadataInventoryHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        Snapshot live = await Inventory.ReadAsync(http, TestContext.Current.CancellationToken, providers: true);

        live.Manifest.Providers!.Single().Name.ShouldBe("partner");
        live.Observed.Single().Key.ShouldBe("provider/partner");
        live.Excluded.ShouldContain("provider/sales emea");
        live.Excluded.ShouldContain("provider/notes");
        Manifest desired = new(Manifest.Version) { Providers = [new ProviderMetadata("partner", "New label")] };
        Planning.Review(issuer, desired, live, null).Steps.Single().Action.ShouldBe("update");
    }

    private static FixtureHandler MetadataInventoryHandler() => new(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/admin/groups/configuration" => Response(HttpStatusCode.OK, new GroupConfiguration[]
            {
                new(Guid.NewGuid(), "Sales/EMEA", "", 0, false),
                new(Guid.NewGuid(), "Notes", "First\nSecond", 0, false),
                new(Guid.NewGuid(), "Protected", "", 0, true),
                new(Guid.NewGuid(), "Support", "old", 3, false)
            }),
            "/api/admin/providers/configuration" => Response(HttpStatusCode.OK, new ProviderConfiguration[]
            {
                new(Guid.NewGuid(), "sales emea", "Sales", 0),
                new(Guid.NewGuid(), "notes", "First\nSecond", 0),
                new(Guid.NewGuid(), "partner", "Partner", 4)
            }),
            "/api/admin/application-permissions/applications" => Response(HttpStatusCode.OK,
                new PagedResult<RegisteredApplication>([], 25, 1, 0, 0)),
            "/api/admin/applications/resources" => Response(HttpStatusCode.OK, Array.Empty<ProtectedResource>()),
            "/api/admin/roles" => Response(HttpStatusCode.OK, new PagedResult<Role>([], 25, 1, 0, 0)),
            "/api/admin/applications" => Response(HttpStatusCode.OK, new PagedResult<ApplicationSummary>([], 25, 1, 0, 0)),
            _ => throw new InvalidOperationException()
        });

    [Fact]
    public async Task UnsupportedMetadataAndAmbiguousNamesStopAtTheRead()
    {
        foreach (bool missing in new[] { true, false })
        {
            using var handler = new FixtureHandler(request =>
            {
                request.Method.ShouldBe(HttpMethod.Get);
                return missing ? Response(HttpStatusCode.NotFound, new { detail = "seeded-secret" })
                    : Response(HttpStatusCode.OK, new[] { new GroupConfiguration(Guid.NewGuid(), "Support", "", 0, false),
                        new GroupConfiguration(Guid.NewGuid(), "support", "", 0, false) });
            });
            using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
            ConfigurationException failure = await Should.ThrowAsync<ConfigurationException>(() =>
                Inventory.ReadAsync(http, TestContext.Current.CancellationToken, groups: true));
            failure.Message.ShouldContain(missing ? "does not support" : "ambiguous");
            failure.Message.ShouldNotContain("seeded-secret");
            handler.Calls.ShouldBe(1);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedDeployment_ReportsOutcomesAndRecoversFromFreshState(bool loseResponse)
    {
        string[] names = ["alpha", "beta", "gamma"];
        Dictionary<string, Guid> ids = names.ToDictionary(n => n, _ => Guid.NewGuid());
        var committed = new HashSet<string>();
        Manifest desired = new(Manifest.Version) { Groups = names.Select(n => new GroupDefinition(n, "new")).ToArray() };
        Snapshot Live() => new(new(Manifest.Version)
        {
            Groups = names.Select(n => new GroupDefinition(n, committed.Contains(n) ? "new" : "old")).ToArray()
        }, names.ToDictionary(n => "group/" + n, n => new Observation(ids[n], committed.Contains(n) ? 1 : 0)), []);
        int writes = 0;
        using var handler = new FixtureHandler(request =>
        {
            request.Method.ShouldBe(HttpMethod.Put);
            request.Headers.Contains("X-OIS-Administrative-Approval").ShouldBeFalse();
            string name = names.Single(n => request.RequestUri!.AbsolutePath.Contains(ids[n].ToString(), StringComparison.Ordinal));
            if (++writes == 2 && !loseResponse) { return Response(HttpStatusCode.Conflict, new { detail = "seeded-secret" }); }
            committed.Add(name).ShouldBeTrue();
            if (writes == 2) { throw new HttpRequestException("seeded-secret"); }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        var api = new AdminClient(http);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Plan original = Planning.Review(issuer, desired, Live(), null);
        (await Deployment.ApplyAsync(api, Live(), original, Document.Json(original), false, true, output, TestContext.Current.CancellationToken)).ShouldBe(1);
        output.ToString().ShouldNotContain("seeded-secret");
        JsonNode report = JsonNode.Parse(output.ToString())!;
        report["apiVersion"]!.GetValue<string>().ShouldBe("openidentitystack.io/deployment/v1");
        report["results"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()).ShouldBe(
            ["completed", loseResponse ? "unknown" : "failed", "unattempted"]);
        Plan retry = Planning.Review(issuer, desired, Live(), null);
        await Should.ThrowAsync<ConfigurationException>(() => Deployment.ApplyAsync(api, Live(), retry, Document.Json(original),
            false, true, output, TestContext.Current.CancellationToken));
        writes.ShouldBe(2);
        (await Deployment.ApplyAsync(api, Live(), retry, Document.Json(retry), false, false, TextWriter.Null,
            TestContext.Current.CancellationToken)).ShouldBe(0);
        Planning.Review(issuer, desired, Live(), null).Steps.ShouldAllBe(s => s.Action == "unchanged");
    }

    [Theory]
    [InlineData("com.example.app:/callback", "https://example.test/logout")]
    [InlineData("https://example.test/callback", "com.example.app:/logout")]
    public async Task Inventory_ExcludesUnportableNativeApplicationsAndTheirGrants(string callback, string logout)
    {
        Snapshot live = await NativeInventoryAsync(callback, logout, ["orders:order:read"], []);
        live.Excluded.ShouldContain("application/native");
        live.Manifest.Applications.ShouldBeEmpty();
        live.Manifest.Grants.ShouldBeEmpty();
        live.Manifest.Resources.Single().Scope.ShouldBe("orders.api");
        live.Observed.ContainsKey("grant/native/orders.api").ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inventory_ProtectsWildcardCeilingsWithoutExcludingTheirApplication(bool delegated)
    {
        string[] wildcard = ["orders:order:*"];
        Snapshot live = await NativeInventoryAsync("https://example.test/callback", "https://example.test/logout",
            delegated ? wildcard : [], delegated ? [] : wildcard);
        const string key = "grant/native/orders.api";
        live.Manifest.Applications.Single().ClientId.ShouldBe("native");
        live.Manifest.Grants.ShouldBeEmpty();
        live.Excluded.ShouldContain(key);
        live.Observed.ContainsKey(key).ShouldBeFalse();
        Manifest desired = live.Manifest with { Grants = [new("native", "orders.api", ["orders:order:read"], [])] };
        Plan plan = Planning.Review(issuer, Validation.Normalize(desired), live, null);
        plan.Steps.Single(step => step.Key == key).Action.ShouldBe("protected");
    }

    [Fact]
    public async Task Inventory_ExcludesSpaceDelimitedRolesAndRetainsPortableRoles()
    {
        Snapshot live = await NativeInventoryAsync("https://example.test/callback", "https://example.test/logout", ["orders:order:read"], []);
        live.Excluded.ShouldContain("role/support team");
        live.Manifest.Roles.Single().Name.ShouldBe("support");
        live.Manifest.Grants.Single().Scope.ShouldBe("orders.api");
    }

    [Fact]
    public async Task Inventory_ReservesDependenciesOfDisabledNamespaces()
    {
        Snapshot live = await NativeInventoryAsync("https://example.test/callback", "https://example.test/logout", ["orders:order:read"], [], "Disabled");
        live.Excluded.ShouldContain("namespace/orders");
        live.Excluded.ShouldContain("resource/orders.api");
        live.Excluded.ShouldContain("application/native");
        live.Excluded.ShouldContain("grant/native/orders.api");
        live.Manifest.Namespaces.ShouldBeEmpty();
        live.Manifest.Resources.ShouldBeEmpty();
        live.Manifest.Applications.ShouldBeEmpty();
        live.Manifest.Grants.ShouldBeEmpty();
        live.Manifest.Roles.Single().Name.ShouldBe("support");
    }

    private static async Task<Snapshot> NativeInventoryAsync(string callback, string logout, string[] delegated, string[] application,
        string catalogStatus = "Active")
    {
        var id = Guid.NewGuid();
        var resource = Guid.NewGuid();
        var catalog = Guid.NewGuid();
        var native = new ApplicationSummary(id, "native", "Native", "Native", "Public", "Active");
        using var handler = new FixtureHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/admin/application-permissions/applications" => Response(HttpStatusCode.OK,
                new PagedResult<RegisteredApplication>([new(catalog, "orders", "Orders")], 25, 1, 1, 1)),
            var p when p == $"/api/admin/application-permissions/applications/{catalog}" => Response(HttpStatusCode.OK,
                new RegistrationDetails(catalog, "orders", "Orders", "1.0.0", catalogStatus, 1, [new("order:read", "Read")])),
            "/api/admin/applications/resources" => Response(HttpStatusCode.OK, new ProtectedResource[]
                { new(resource, "urn:example:orders", "orders.api", "Orders", ["orders"], true, false, 1) }),
            "/api/admin/roles" => Response(HttpStatusCode.OK, new PagedResult<Role>([
                new(Guid.NewGuid(), "support team", "Support team", [], true), new(Guid.NewGuid(), "support", "Support", [], true)], 25, 1, 2, 1)),
            "/api/admin/applications" => Response(HttpStatusCode.OK, new PagedResult<ApplicationSummary>([native], 25, 1, 1, 1)),
            var p when p == $"/api/admin/applications/{id}" => Response(HttpStatusCode.OK,
                new ApplicationDetails(id, "native", "Native", "Native", "Public", "Active", ["authorization_code"],
                    ["orders.api"], [callback], [logout], true, false, false)),
            var p when p == $"/api/admin/applications/{id}/resource-grants" => Response(HttpStatusCode.OK,
                new ResourceGrant[] { new(resource, delegated, application, 1) }),
            _ => throw new InvalidOperationException()
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        return await Inventory.ReadAsync(http, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("orders-reader")]
    [InlineData("Orders reader")]
    public void RoleNamesAndLabels_RespectStorageLimits(string field)
    {
        Document.Parse(Sample.Replace(field, new string('a', 100), StringComparison.Ordinal), false);
        string oversized = Sample.Replace(field, new string('a', 101), StringComparison.Ordinal);
        Should.Throw<ConfigurationException>(() => Document.Parse(oversized, false)).Message.ShouldContain("$.roles");
    }

    [Theory]
    [InlineData("https://example.test/callback", "orders:order:*")]
    [InlineData("com.example.app:/callback", "orders:order:read")]
    [InlineData("https://example.test/callback", "orders:order:read")]
    [InlineData("https://example.test/callback", "*")]
    public async Task Plan_BlocksDetachmentEvenWhenTheGrantOrApplicationIsExcluded(string callback, string ceiling)
    {
        Snapshot live = await NativeInventoryAsync(callback, "https://example.test/logout", [ceiling], []);
        Resource resource = live.Manifest.Resources.Single();
        var replacement = new Catalog("reports", "Reports", "1.0.0", [new("report:read", "Read")]);
        Manifest desired = new(Manifest.Version)
        {
            Namespaces = [replacement],
            Resources = [resource with { PermissionNamespaces = ["reports"] }]
        };
        Plan plan = Planning.Review(issuer, Validation.Normalize(desired), live, null);
        plan.Steps.Single(s => s.Key == "resource/orders.api").Action.ShouldBe("conflict");
        Planning.Review(issuer, live.Manifest, live, null).Steps.ShouldAllBe(s => s.Action == "unchanged");
    }

    [Fact]
    public void EquivalentYamlAndJson_WithDifferentOrdering_NormalizeToTheSameDocument()
    {
        Manifest yaml = Document.Parse(RepositoryFiles.ReadAllText("contracts", "configuration", "examples", "identity.yaml"), true);
        Document.Json(yaml).ShouldBe(Document.Json(Desired));
        Document.Json(Validation.Normalize(yaml with { Applications = yaml.Applications.Reverse().ToArray() })).ShouldBe(Document.Json(Desired));
    }

    [Theory]
    [InlineData("openidentitystack.io/v1", "unknown", "apiVersion")]
    [InlineData("orders:order:process", "orders:order:*", "applicationPermissions")]
    [InlineData("orders:order:process", "missing:order:read", "applicationPermissions")]
    [InlineData("orders:order:read", "*", "permissions")]
    [InlineData("order:process", "order:read", "permissions")]
    [InlineData("orders-spa", "orders-worker", "applications")]
    [InlineData("SinglePage", "MachineToMachine", "clientType")]
    [InlineData("orders.api", "ois.admin", "resources")]
    [InlineData("\"openid\"", "\"undeclared\"", "allowedScopes")]
    [InlineData("1.0.0", "latest", "version")]
    [InlineData("\"requirePkce\": true", "\"requirePkce\": false", "requirePkce")]
    [InlineData("\"requirePkce\": true", "\"requirePkce\": true, \"requirePkce\": true", "applications")]
    [InlineData("\"orders:order:read\"", "null", "permissions")]
    public void StrictValidation_ReturnsAPath(string oldText, string replacement, string expected)
    {
        string json = Sample.Replace(oldText, replacement, StringComparison.Ordinal);
        Should.Throw<ConfigurationException>(() => Document.Parse(json, false)).Message.ShouldContain(expected);
    }

    [Theory]
    [InlineData("password: seeded-secret")]
    [InlineData("privateKey: seeded-secret")]
    [InlineData("initialCredential: seeded-secret")]
    [InlineData("$ref: https://seeded-secret.example.test")]
    [InlineData("roles: &seeded-secret []")]
    [InlineData("roles: *seeded-secret")]
    [InlineData("roles: []\nroles: [seeded-secret]")]
    [InlineData("roles: []\n---\nseeded-secret")]
    public async Task Validation_RejectsUnsafeInputWithoutEchoingTheValueOrCallingHttp(string invalid)
    {
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.yaml");
        try
        {
            await File.WriteAllTextAsync(file, $"apiVersion: {Manifest.Version}\n{invalid}");
            using var handler = new FixtureHandler(_ => throw new InvalidOperationException());
            using var http = new HttpClient(handler);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            int status = await Program.RunAsync(["config", "validate", file], output, output, http, TestContext.Current.CancellationToken);
            status.ShouldBe(1);
            output.ToString().ShouldNotContain("seeded-secret");
            handler.Calls.ShouldBe(0);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData("--token", "seeded-secret")]
    [InlineData("--issuer", "http://issuer.test/")]
    [InlineData("--issuer", "https://issuer.test/?token=seeded-secret")]
    [InlineData("--token-env", "OIS_MISSING_TOKEN_FIXTURE")]
    public async Task Export_RejectsImplicitOrUnsafeCredentials(string key, string value)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        int status = await Program.RunAsync(["config", "export", key, value], output, output, null, TestContext.Current.CancellationToken);
        status.ShouldBe(1);
        output.ToString().ShouldNotContain("seeded-secret");
    }

    [Fact]
    public void Plan_OrdersDependencies_AndIgnoresUnmanagedObjects()
    {
        Plan first = Planning.Review(issuer, Desired, Empty, null);
        Document.Json(first).ShouldBe(Document.Json(Planning.Review(issuer, Desired, Empty, null)));
        first.Steps.Select(s => s.Key).ShouldBe(["namespace/orders", "resource/orders.api", "role/orders-reader",
            "application/orders-spa", "application/orders-worker", "grant/orders-spa/orders.api", "grant/orders-worker/orders.api"]);
        Manifest subset = Desired with { Applications = [Desired.Applications[0]], Grants = [] };
        Plan plan = Planning.Review(issuer, subset, Empty with { Manifest = Desired }, null);
        plan.Steps.ShouldAllBe(s => s.Action == "unchanged");
        plan.Unmanaged.ShouldContain("application/orders-worker");
        plan.Unmanaged.ShouldContain("grant/orders-worker/orders.api");
    }

    [Fact]
    public void Plan_BlocksImmutableAndProtectedChanges_AndShowsExplicitRevocations()
    {
        Manifest live = Desired;
        live.Resources[0] = live.Resources[0] with { Audience = "urn:original" };
        live.Applications[0] = live.Applications[0] with { Profile = "Native" };
        Manifest desired = Desired;
        desired.Grants[0] = desired.Grants[0] with { Revoke = true, DelegatedPermissions = [] };
        Plan plan = Planning.Review(issuer, desired, new(live, [], ["role/orders-reader"]), null);
        plan.Steps.Single(s => s.Key == "application/orders-spa").Action.ShouldBe("conflict");
        plan.Steps.Single(s => s.Key == "resource/orders.api").Action.ShouldBe("conflict");
        plan.Steps.Single(s => s.Key == "role/orders-reader").Action.ShouldBe("protected");
        Step removal = plan.Steps.Single(s => s.Action == "revoke");
        removal.ReducesAccess.ShouldBeTrue();
        removal.Removed.ShouldBe(["delegated orders:order:read"]);
    }

    [Fact]
    public async Task Plan_BlocksOlderIssuersAndKeepsMissingImpactUnknown()
    {
        Manifest target = Desired;
        target.Roles[0] = target.Roles[0] with { Permissions = [] };
        target.Applications[0] = target.Applications[0] with { DisplayName = "Changed" };
        Snapshot live = new(Desired, new()
        {
            ["role/orders-reader"] = new(Guid.NewGuid(), null),
            ["application/orders-spa"] = new(Guid.NewGuid(), null)
        }, []);
        using var handler = new FixtureHandler(request =>
        {
            request.Method.ShouldBe(HttpMethod.Get);
            return Response(HttpStatusCode.Forbidden, new { detail = "seeded-secret" });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        var api = new AdminClient(http);
        Plan blocked = Planning.Review(issuer, target, live, null);
        blocked.Steps.Count(s => s.Action == "conflict").ShouldBe(2);
        await Should.ThrowAsync<ConfigurationException>(() => Deployment.ApplyAsync(api, live, blocked, Document.Json(blocked),
            true, false, TextWriter.Null, TestContext.Current.CancellationToken));
        handler.Calls.ShouldBe(0);
        live.Observed["role/orders-reader"] = new(Guid.NewGuid(), 1);
        Plan preview = await Planning.ReviewAsync(api, issuer, target, live, null, TestContext.Current.CancellationToken);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Planning.Display(preview, output, true);
        output.ToString().ShouldContain("changed principals unknown, retained unknown");
        output.ToString().ShouldNotContain("seeded-secret");
    }

    [Fact]
    public async Task Apply_RejectsProtectedOrEditedPlansBeforeAnyWrites()
    {
        using var handler = new FixtureHandler(_ => throw new InvalidOperationException());
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        var api = new AdminClient(http);
        Plan original = Planning.Review(issuer, Desired, Empty, Guid.NewGuid());
        Plan blocked = Planning.Review(issuer, Desired, Empty with { Excluded = ["application/orders-worker"] }, original.OwnerGroup);
        Plan[] changes = [original with { Issuer = "https://other.example.test/" }, original with { ManifestDigest = "edited" },
            original with { OwnerGroup = Guid.NewGuid() }, original with { Steps = [] }];
        foreach (Plan change in changes)
        {
            await Should.ThrowAsync<ConfigurationException>(() => Deployment.ApplyAsync(api, Empty, original, Document.Json(change),
                true, false, TextWriter.Null, TestContext.Current.CancellationToken));
        }
        await Should.ThrowAsync<ConfigurationException>(() => Deployment.ApplyAsync(api, Empty, blocked, Document.Json(blocked),
            true, false, TextWriter.Null, TestContext.Current.CancellationToken));
        handler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task PartialFailure_StopsAndResumesWithoutCreatingTheNamespaceAgain()
    {
        using var handler = new FixtureHandler(request =>
        {
            request.Headers.Contains("X-OIS-Administrative-Approval").ShouldBeFalse();
            return request.RequestUri!.AbsolutePath.EndsWith("/resources", StringComparison.Ordinal)
                ? Response(HttpStatusCode.Forbidden, new { detail = "seeded-secret" })
                : Response(HttpStatusCode.Created, new RegisteredApplication(Guid.NewGuid(), "orders", "Orders"));
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Plan plan = Planning.Review(issuer, Desired, Empty, Guid.NewGuid());
        (await Deployment.ApplyAsync(new(http), Empty, plan, Document.Json(plan), false, false, output, TestContext.Current.CancellationToken)).ShouldBe(1);
        handler.Calls.ShouldBe(2);
        output.ToString().ShouldContain("applied namespace/orders 201");
        output.ToString().ShouldContain("failed resource/orders.api 403");
        output.ToString().ShouldContain("pending grant/orders-worker/orders.api");
        output.ToString().ShouldNotContain("seeded-secret");
        Manifest partial = new(Manifest.Version) { Namespaces = Desired.Namespaces };
        Plan retry = Planning.Review(issuer, Desired, Empty with { Manifest = partial }, plan.OwnerGroup);
        retry.Steps[0].Action.ShouldBe("unchanged");
        retry.Steps[1].Action.ShouldBe("create");
    }

    [Theory]
    [InlineData(403)]
    [InlineData(502)]
    [InlineData(200)]
    public async Task Export_DoesNotPublishPartialResultsOrErrorBodies_WhenAPageFails(int status)
    {
        using var handler = new FixtureHandler(request =>
        {
            request.Method.ShouldBe(HttpMethod.Get);
            if (request.RequestUri!.Query.Contains("page=1", StringComparison.Ordinal))
            {
                return Response(HttpStatusCode.OK, new PagedResult<RegisteredApplication>(
                    Enumerable.Range(0, 25).Select(n => new RegisteredApplication(Guid.NewGuid(), $"app-{n}", "App")).ToArray(), 25, 1, 26, 2));
            }
            return Response((HttpStatusCode)status, new { page = 2, pageSize = 25, totalCount = 26, totalPages = 2, items = Array.Empty<object>(), detail = "seeded-secret" });
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri(issuer) };
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        (await Program.RunAsync(["config", "export"], output, error, http, TestContext.Current.CancellationToken)).ShouldBe(1);
        handler.Calls.ShouldBe(2);
        output.ToString().ShouldBeEmpty();
        error.ToString().ShouldNotContain("seeded-secret");
        error.ToString().ShouldContain("namespaces");
    }

    private static HttpResponseMessage Response<T>(HttpStatusCode status, T body) => new(status) { Content = JsonContent.Create(body) };

    private sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }
}
