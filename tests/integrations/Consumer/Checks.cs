using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using OpenIdentityStack.Admin.Client;
using OpenIdentityStack.AspNetCore;
using OpenIdentityStack.Client;
using OpenIdentityStack.Testing;

internal static class Checks
{
    private static readonly Uri Issuer = new("https://issuer.example.test/");
    private const string Audience = "urn:sample:orders";
    private const string Read = "orders:item:read";
    private const string Edit = "orders:item:edit";

    public static async Task RunAsync()
    {
        await CheckAdminAsync();
        await CheckResourceAsync();
        await CheckCacheIsolationAsync();
        await CheckWorkerAsync();
        Console.WriteLine("Packaged Admin API, authorization, introspection and worker checks passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    private sealed class Transport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private static async Task CheckAdminAsync()
    {
        string root = Environment.GetEnvironmentVariable("OIS_REPO_ROOT") ?? Directory.GetCurrentDirectory();
        string file = Environment.GetEnvironmentVariable("OIS_ADMIN_OPENAPI_OUTPUT")
            ?? Path.Combine(root, "contracts/openapi/baselines/1.0.0/admin-api.json");
        JsonNode contract = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        JsonNode schemas = contract["components"]!["schemas"]!;
        static bool Compatible(Type model, JsonNode schema) => model.GetProperties().All(property =>
            schema["properties"]![JsonNamingPolicy.CamelCase.ConvertName(property.Name)] is not null);

        foreach ((Type model, string name) in new (Type, string)[] {
            (typeof(ApplicationSummary), "ApplicationListItemResponse"), (typeof(ApplicationDetails), "ApplicationResponse"),
            (typeof(CreateApplication), "CreateApplicationRequest"), (typeof(ProtectedResource), "ProtectedResourceDto"),
            (typeof(ResourceGrant), "ClientResourceGrantDto"), (typeof(Role), "RoleResponse"),
            (typeof(RegisteredApplication), "RegisteredApplicationSummaryDto"),
            (typeof(RegisteredApplication), "RegisteredApplicationDto"),
            (typeof(RegistrationDetails), "RegisteredApplicationDto"), (typeof(RegisteredPermissionDetails), "ApplicationPermissionDto")
        })
        {
            Require(Compatible(model, schemas[name]!), $"Schema mismatch for {name}");
        }
        JsonNode grant = schemas["ClientResourceGrantDto"]!.DeepClone();
        grant["properties"]!["futureProperty"] = new JsonObject();
        Require(Compatible(typeof(ResourceGrant), grant), "Additive property rejected");
        grant["properties"]!.AsObject().Remove("revision");
        Require(!Compatible(typeof(ResourceGrant), grant), "Missing grant revision went undetected");

        Guid id = Guid.NewGuid();
        Guid resource = Guid.NewGuid();
        int reads = 0, writes = 0;
        using var http = new HttpClient(new Transport(request =>
        {
            Require(request.Headers.Contains("X-Correlation-ID"), "Missing correlation ID");
            Require(!request.Headers.Contains("X-OIS-Administrative-Approval"), "Automatic approval");
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                reads++;
                Require(path == "/api/admin/applications" && request.RequestUri.Query.Contains($"page={reads}&"), "Unexpected page");
                return Json(new { items = new[] { new { id, clientId = $"c{reads}", displayName = "Web",
                    profile = "Web", clientType = "Confidential", status = "Active", extra = true } },
                    page = reads, pageSize = 1, totalCount = 2, totalPages = 2 });
            }
            writes++;
            if (request.Method == HttpMethod.Post)
            {
                Require(path == "/api/admin/applications", "Unexpected create endpoint");
                return Json(new { id, clientId = "worker", displayName = "Worker", profile = "MachineToMachine",
                    clientType = "Confidential", status = "Active" }, HttpStatusCode.Created);
            }
            Require(path == $"/api/admin/applications/{id}/resource-grants/{resource}", "Unexpected write target");
            using JsonDocument payload = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            Require(payload.RootElement.GetProperty("expectedRevision").GetInt64() == 5, "Revision lost");
            return writes switch
            {
                2 => Json(new { resourceId = resource, delegatedPermissions = Array.Empty<string>(), applicationPermissions = new[] { Read }, revision = 6 }),
                3 => Json(new { code = "stale" }, HttpStatusCode.Conflict),
                4 => Json(new { errors = new { permissions = new[] { "unknown" } } }, HttpStatusCode.BadRequest),
                _ => Json(new { code = "approval_required" }, HttpStatusCode.Forbidden)
            };
        })) { BaseAddress = Issuer };
        var client = new AdminClient(http);
        for (int page = 1; page <= 2; page++)
        {
            var result = (await client.ListApplicationsAsync(page, 1)).RequireValue();
            Require(result.Page == page && result.Items.Single().ClientId == $"c{page}", "Incorrect application page");
        }
        var app = await client.CreateApplicationAsync(new("worker", "Worker", "MachineToMachine", "Confidential",
            ["client_credentials"], ["orders"], [], [], false, false));
        Require(app.RequireValue().Id == id, "Missing application ID");
        Task<AdminResult<ResourceGrant>> Update() => client.ConfigureGrantAsync(id, resource, new([], [Read], 5));
        Require((await Update()).RequireValue().Revision == 6, "Missing new revision");
        Require((await Update()).Problem?.Failure == AdminFailure.Conflict && writes == 3, "Stale grant retried");
        Require((await Update()).Problem?.Errors?.ContainsKey("permissions") == true, "Field error lost");
        Require((await Update()).Problem is { Failure: AdminFailure.Forbidden, Code: "approval_required" }, "Approval denial lost");
    }

    private static async Task<ClaimsPrincipal?> AuthenticateAsync(IServiceProvider provider, string token)
    {
        await using var scope = provider.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = $"Bearer {token}";
        return (await context.AuthenticateAsync(ResourceExtensions.Scheme)).Principal;
    }

    private static async Task CheckCacheIsolationAsync()
    {
        const string token = "shared-opaque-value";
        int requests = 0;
        ServiceProvider Resource(Uri issuer, string audience, string client, string secret)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddOpenIdentityStack(new ResourceOptions
            {
                Issuer = issuer, Audience = audience, ClientId = client, ClientSecret = secret,
                CacheLifetime = TimeSpan.FromMinutes(1)
            });
            services.AddHttpClient(ResourceExtensions.Scheme).ConfigurePrimaryHttpMessageHandler(() => new Transport(_ =>
            {
                // Only the first request is active. Every other registration must consult its own issuer.
                if (++requests != 1) return Json(new { active = false });
                return Json(new Dictionary<string, object>
                {
                    ["active"] = true, ["iss"] = issuer.AbsoluteUri, ["aud"] = audience,
                    ["exp"] = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds(),
                    ["sub"] = "subject", ["ois.actor_type"] = "user", ["permissions"] = new[] { Read },
                    ["token_type"] = "Bearer"
                });
            }));
            return services.BuildServiceProvider();
        }

        await using var orders = Resource(Issuer, Audience, "orders", "fixture");
        Require(await AuthenticateAsync(orders, token) is not null, "Active token rejected");
        Require(await AuthenticateAsync(orders, token) is not null && requests == 1, "No positive cache hit");
        Require(await AuthenticateAsync(orders, "different-token") is null && requests == 2, "Decision crossed tokens");
        async Task DeniedAsync(Uri issuer, string audience, string client, string secret, string dimension)
        {
            await using var other = Resource(issuer, audience, client, secret);
            int before = requests;
            Require(await AuthenticateAsync(other, token) is null && requests == before + 1,
                $"Cached decision crossed {dimension}");
        }
        await DeniedAsync(new Uri("https://other.example.test/"), Audience, "orders", "fixture", "issuers");
        await DeniedAsync(Issuer, "urn:sample:reports", "orders", "fixture", "resources");
        await DeniedAsync(Issuer, Audience, "another-client", "fixture", "clients");
        await DeniedAsync(Issuer, Audience, "orders", "rotated", "credentials");
        Require(await AuthenticateAsync(orders, token) is not null && requests == 6, "Original cache entry lost");
    }

    private static async Task CheckResourceAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOpenIdentityStack(new ResourceOptions
        {
            Issuer = Issuer, Audience = Audience, ClientId = Audience, ClientSecret = "fixture"
        });
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var result = new JsonObject
        {
            ["active"] = true, ["iss"] = Issuer.AbsoluteUri, ["aud"] = Audience, ["exp"] = now + 120,
            ["sub"] = "subject", ["ois.actor_type"] = "user", ["permissions"] = new JsonArray(Read), ["token_type"] = "Bearer"
        };
        Func<HttpResponseMessage> respond = () => Json(result);
        services.AddHttpClient(ResourceExtensions.Scheme).ConfigurePrimaryHttpMessageHandler(() => new Transport(_ => respond()));
        await using var provider = services.BuildServiceProvider();
        Task<ClaimsPrincipal?> Validate() => AuthenticateAsync(provider, "opaque");

        var auth = provider.GetRequiredService<IAuthorizationService>();
        async Task<bool> Allows(ClaimsPrincipal caller, IAuthorizationRequirement requirement) =>
            (await auth.AuthorizeAsync(caller, null, [requirement])).Succeeded;
        var real = await Validate() ?? throw new InvalidOperationException("Valid response rejected");
        foreach (var caller in new[] { real, TestCaller.Create(Issuer, Audience, "subject", ActorType.User, Read) })
        {
            Require(await Allows(caller, PermissionRequirement.Any(Read, Edit)), "Any permission failed");
            Require(!await Allows(caller, PermissionRequirement.All(Read, Edit)), "Missing permission allowed");
            Require(!await Allows(caller, new ActorRequirement(ActorType.Workload)), "User treated as workload");
        }
        var other = TestCaller.Create(Issuer, "urn:sample:reports", "worker", ActorType.Workload, Read);
        Require(!await Allows(other, PermissionRequirement.One(Read)), "Other resource accepted");
        Require(!await Allows(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, Read)], "Bearer")),
            PermissionRequirement.One(Read)), "Role accepted as permission");
        foreach (var pair in new JsonObject { ["active"] = false, ["iss"] = "https://other.invalid/", ["aud"] = "urn:other",
            ["exp"] = now - 1, ["nbf"] = now + 600, ["ois.actor_type"] = "unknown" })
        {
            JsonNode? before = result[pair.Key];
            result[pair.Key] = pair.Value?.DeepClone();
            Require(await Validate() is null, $"Accepted invalid {pair.Key}");
            result[pair.Key] = before;
        }
        respond = () => throw new HttpRequestException();
        Require(await Validate() is null, "Unavailable issuer granted access");
        respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") };
        Require(await Validate() is null, "Malformed response granted access");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Current { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private static async Task CheckWorkerAsync()
    {
        int calls = 0, delivered = 0;
        string version = "1";
        var clock = new Clock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        var destination = new Uri("https://orders.example.test/api/");
        foreach (string name in new[] { "orders", "reports" })
        {
            services.AddOpenIdentityStackClient(name, destination, Issuer, "worker", "urn:sample:" + name,
                [name], _ => ValueTask.FromResult(new ClientCredential("fixture", version)))
                .ConfigurePrimaryHttpMessageHandler(() => new Transport(request =>
                {
                    Require(request.Headers.Authorization?.Parameter == name, "Wrong token destination");
                    Interlocked.Increment(ref delivered);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }));
        }
        services.AddHttpClient(WorkerClient.AuthorityClient).ConfigurePrimaryHttpMessageHandler(() =>
            new Transport(request =>
            {
                if (version == "outage") throw new HttpRequestException();
                if (request.Method == HttpMethod.Get)
                    return Json(new { issuer = Issuer.AbsoluteUri, token_endpoint = new Uri(Issuer, "connect/token") });
                if (version == "rejected") return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                string body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                string scope = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(body)["scope"].ToString();
                Interlocked.Increment(ref calls);
                return Json(new { access_token = scope, expires_in = 60, token_type = "Bearer" });
            }));
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        using HttpClient orders = factory.CreateClient("orders");
        using HttpClient reports = factory.CreateClient("reports");
        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => orders.GetStringAsync("read")));
        Require(calls == 1 && delivered == 12, "Concurrent acquisitions were not coalesced");
        await reports.GetStringAsync("read");
        Require(calls == 2, "Two resources shared a token");
        clock.Current = clock.Current.AddMinutes(2);
        await orders.GetStringAsync("read");
        version = "2";
        await orders.GetStringAsync("read");
        Require(calls == 4, "Expiry or rotation ignored");
        try { await orders.GetStringAsync("https://other.example.test/"); throw new Exception("Unexpected external request"); }
        catch (InvalidOperationException) { }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await orders.GetStringAsync("read", cancelled.Token); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        foreach ((string change, AcquisitionFailure expected) in new[] {
            ("outage", AcquisitionFailure.Unavailable), ("rejected", AcquisitionFailure.InvalidCredentials) })
        {
            version = change;
            try { await orders.GetStringAsync("read"); throw new Exception("Unexpected token acquisition"); }
            catch (TokenAcquisitionException error) when (error.Failure == expected) { }
        }
        Require(delivered == 15, "A failed request reached the destination");
    }
}
