using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using OpenIdentityStack.AspNetCore;
using OpenIdentityStack.Client;

if (args[0] == "check") { await Checks.RunAsync(); return; }
if (args[0] == "browser") { await Browser.RunAsync(args[1]); return; }

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    WebRootPath = args[0] == "spa" ? Path.GetFullPath(args[1]) : null
});
builder.Logging.ClearProviders();
var issuer = new Uri("https://localhost:7440/");
if (args[0] == "protocols")
{
    using var http = new HttpClient(TrustSample()) { BaseAddress = issuer };
    await ProtocolJourneys.RunAsync(http, Secret("INVENTORY"), Secret("DIRECTORY"), Secret("ONBOARDING"));
    return;
}
string[] names = ["orders", "reports"];
const string spa = "https://localhost:7443";
if (args[0] == "worker")
{
    foreach (string name in names)
    {
        builder.Services.AddOpenIdentityStackClient(name, Address(name), issuer, "sample-worker", "urn:sample:" + name,
            [name], _ => ValueTask.FromResult(new ClientCredential(Secret("WORKER"), "1")))
            .ConfigurePrimaryHttpMessageHandler(TrustSample);
    }
    builder.Services.AddHttpClient(WorkerClient.AuthorityClient).ConfigurePrimaryHttpMessageHandler(TrustSample);
    await using WebApplication worker = builder.Build();
    foreach (string name in names)
    {
        using HttpClient client = worker.Services.GetRequiredService<IHttpClientFactory>().CreateClient(name);
        await Verify(client, "read", HttpStatusCode.OK);
        await Verify(client, "edit", name == "orders" ? HttpStatusCode.Forbidden : HttpStatusCode.OK);
        await Verify(client, "user", HttpStatusCode.Forbidden);
        await Verify(client, "either", HttpStatusCode.OK);
    }
    return;
}

if (args[0] == "spa")
{
    await using WebApplication web = builder.Build();
    web.UseDefaultFiles();
    web.UseStaticFiles();
    web.MapFallbackToFile("index.html");
    await web.RunAsync(spa);
    return;
}

string scope = names.Single(name => name == args[0]);
string audience = "urn:sample:" + scope;
builder.Services.AddCors();
builder.Services.AddOpenIdentityStack(new ResourceOptions
{
    Issuer = issuer, Audience = audience, ClientId = audience, ClientSecret = Secret(scope.ToUpperInvariant())
});
builder.Services.AddHttpClient(ResourceExtensions.Scheme).ConfigurePrimaryHttpMessageHandler(TrustSample);
await using WebApplication api = builder.Build();
api.UseCors(cors => cors.WithOrigins(spa).AllowAnyHeader().AllowAnyMethod());
api.UseAuthentication();
api.UseAuthorization();
api.MapOpenIdentityStackPermissions();
string read = scope + ":item:read";
string edit = scope + ":item:edit";
api.MapGet("/read", () => Results.Ok(scope)).RequireAuthorization(policy => policy.AddRequirements(PermissionRequirement.One(read)));
api.MapGet("/edit", () => Results.Ok(scope)).RequireAuthorization(policy => policy.AddRequirements(PermissionRequirement.All(read, edit)));
api.MapGet("/either", () => Results.Ok(scope)).RequireAuthorization(policy => policy.AddRequirements(PermissionRequirement.Any(read, edit)));
api.MapGet("/user", () => Results.Ok(scope)).RequireAuthorization(policy => policy.AddRequirements(new ActorRequirement(ActorType.User)));
await api.RunAsync(Address(scope).AbsoluteUri);

static Uri Address(string name) => new(name == "orders" ? "https://localhost:7441/" : "https://localhost:7442/");
static string Secret(string name) => Environment.GetEnvironmentVariable("SAMPLE_" + name) ?? throw new InvalidOperationException(name);

static HttpClientHandler TrustSample()
{
    using var pinned = X509Certificate2.CreateFromPem(File.ReadAllText(Secret("PUBLIC_CERT")));
    byte[] expected = pinned.RawData;
    return new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ServerCertificateCustomValidationCallback = (request, certificate, _, errors) =>
            request.RequestUri?.Host == "localhost" && certificate is not null && certificate.RawData.SequenceEqual(expected)
            && DateTime.UtcNow < certificate.NotAfter.ToUniversalTime()
            && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == 0
    };
}

static async Task Verify(HttpClient client, string path, HttpStatusCode expected)
{
    using HttpResponseMessage response = await client.GetAsync(path);
    Console.WriteLine($"Worker {client.BaseAddress!.Port} {path} {(int)response.StatusCode}");
    if (response.StatusCode != expected) throw new InvalidOperationException("Unexpected API decision.");
}
