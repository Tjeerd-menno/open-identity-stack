using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Resources;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Testing;
using SharedKernel;

// Only the test issuer bootstrap depends on server internals. No SDK consumer references this project.
string folder = Path.GetFullPath(args[0]);
string database = Path.Combine(folder, "issuer.db");
string connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database }.ToString();
await using var db = new OpenIdentityStackDbContext(new DbContextOptionsBuilder<OpenIdentityStackDbContext>()
    .UseSqlite(connection).UseOpenIddict().Options);
if (args.Length == 2 && args[1] == "withdraw")
{
    Guid orders = (await db.ProtectedResources.SingleAsync(resource => resource.Scope == "orders")).Id;
    OpenIdentityStack.Domain.Applications.Application spa = await db.Applications.SingleAsync(client => client.ClientId == "sample-spa");
    ClientResourceGrant grant = await db.ClientResourceGrants.SingleAsync(value => value.ClientApplicationId == spa.Id && value.ResourceId == orders);
    grant.Configure([], []);
    await db.SaveChangesAsync();
    return;
}

if (File.Exists(database)) { throw new InvalidOperationException("Use an empty, disposable sample directory."); }
Directory.CreateDirectory(folder);
foreach (string name in new[] { "https", "signing", "encryption" })
{
    using var key = RSA.Create(2048);
    var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName("localhost");
    names.AddIpAddress(System.Net.IPAddress.Loopback);
    request.CertificateExtensions.Add(names.Build());
    request.CertificateExtensions.Add(new X509KeyUsageExtension(
        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
    using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    await File.WriteAllBytesAsync(Path.Combine(folder, name + ".pfx"), certificate.Export(X509ContentType.Pfx, Secret("PFX")));
    if (name == "https") { await File.WriteAllTextAsync(Path.Combine(folder, "https.pem"), certificate.ExportCertificatePem()); }
}

await using OpenIdentityStackTestSeeder seeder = await OpenIdentityStackTestSeeder.CreateAsync(connection);
string[] scopes = ["orders", "reports"];
await seeder.CreateServiceAccountAsync("sample-worker", Secret("WORKER"), scopes);
await seeder.CreatePublicClientAsync("sample-spa", "Integration sample", ["https://localhost:7443/callback", "https://localhost:7443/silent"],
    ["https://localhost:7443/"], ["openid", .. scopes]);
Guid user = await seeder.CreateTestUserAsync("reader@example.test", "Sample reader", Secret("PASSWORD"));
var clock = new DateTimeProvider();
Role role = Role.Create("sample-reader", "Ordinary sample user").Value;
foreach (string scope in scopes)
{
    string audience = "urn:sample:" + scope;
    await seeder.CreateServiceAccountAsync(audience, Secret(scope.ToUpperInvariant()), [scope]);
    db.RegisteredApplications.Add(RegisteredApplication.Register(scope, scope, null, user.ToString(), OwnerType.User,
        [("item:read", "Read", null, null), ("item:edit", "Edit", null, null)], user.ToString(), clock).Value);
    ProtectedResource resource = ProtectedResource.Create(audience, scope, scope, [scope]).Value;
    await seeder.RegisterResourceAsync(resource);
    string read = scope + ":item:read";
    string edit = scope + ":item:edit";
    role.AddPermission(read);
    role.AddPermission(edit);
    foreach (string id in new[] { "sample-spa", "sample-worker", audience })
    {
        OpenIdentityStack.Domain.Applications.Application app = await db.Applications.SingleAsync(client => client.ClientId == id);
        db.ClientResourceGrants.Add(ClientResourceGrant.Create(app.Id, resource.Id,
            id != "sample-spa" ? [] : scope == "orders" ? [read, edit] : [read],
            id != "sample-worker" ? [] : scope == "orders" ? [read] : [read, edit]).Value);
    }
}
db.Roles.Add(role);
db.RoleAssignments.Add(RoleAssignment.Create(new UserId(user), role.Id, clock.UtcNow).Value);
await db.SaveChangesAsync();

static string Secret(string name) => Environment.GetEnvironmentVariable("SAMPLE_" + name) ?? throw new InvalidOperationException(name);
