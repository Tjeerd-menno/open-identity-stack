using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Npgsql;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Infrastructure.Persistence;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using OpenIdentityStack.Api.Tests.Fixtures;
using OpenIdentityStack.Testing;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

[assembly: AssemblyFixture(typeof(AppHostFixture))]
[assembly: Parallelization(Mode = ParallelMode.None)]

namespace OpenIdentityStack.Api.Tests.Fixtures;

/// <summary>
/// Shared fixture for in-process API integration tests.
/// Uses SQLite by default, or a fixture-owned PostgreSQL database for opt-in benchmarks.
/// </summary>
public class AppHostFixture : IAsyncLifetime
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private string ConnectionString { get; }

    public AppHostFixture() : this("openidentitystack_api_tests") { }

    private readonly bool usePostgres;

    internal AppHostFixture(string databaseName, string? postgres = null)
    {
        this.usePostgres = !string.IsNullOrWhiteSpace(postgres);
        // Never migrate or drop the database named in the supplied connection string.
        this.ConnectionString = this.usePostgres
            ? new NpgsqlConnectionStringBuilder(postgres) { Database = $"ois_benchmark_{Guid.NewGuid():N}" }.ConnectionString
            : new SqliteConnectionStringBuilder { DataSource = "file:" + databaseName, Mode = SqliteOpenMode.Memory, Cache = SqliteCacheMode.Shared }.ToString();
    }

    private SqliteConnection? Connection { get; set; }
    private OpenIdentityStackApiFactory? Factory { get; set; }
    private string? PreviousConnectionString { get; set; }
    private string? PreviousOpenIddictIssuer { get; set; }

    public HttpClient? HttpClient { get; private set; }
    private OpenIdentityStackTestSeeder? TestSeeder { get; set; }
    private OpenIdentityStackTestSeeder SeederOrThrow =>
        this.TestSeeder ?? throw new InvalidOperationException("TestSeeder is not initialized.");

    public async ValueTask InitializeAsync()
    {
        // Quartz retains a process-wide logger factory after an isolated host is disposed.
        // The suite runs hosts sequentially; clear that reference before constructing another.
        Quartz.Diagnostics.LogProvider.SetLogProvider(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        if (!this.usePostgres)
        {
            this.Connection = new SqliteConnection(ConnectionString);
            await this.Connection.OpenAsync();
        }

        this.PreviousConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__openidentitystack");
        this.PreviousOpenIddictIssuer = Environment.GetEnvironmentVariable("OpenIddict__Issuer");
        Environment.SetEnvironmentVariable(
            "ConnectionStrings__openidentitystack",
            ConnectionString);
        Environment.SetEnvironmentVariable(
            "OpenIddict__Issuer",
            "https://issuer.example.com");

        this.TestSeeder = await OpenIdentityStackTestSeeder.CreateAsync(ConnectionString);

        this.Factory = new OpenIdentityStackApiFactory(this.ConnectionString, this.usePostgres);
        this.HttpClient = this.CreateClient();
        this.HttpClient.Timeout = RequestTimeout;
    }

    /// <summary>
    /// Creates a test service account using the test seeder.
    /// </summary>
    /// <param name="clientId">The client ID for the service account.</param>
    /// <param name="clientSecret">The client secret for the service account.</param>
    /// <param name="allowedScopes">Optional scopes the client can request.</param>
    /// <param name="allowedGrantTypes">Optional grant types (defaults to client_credentials).</param>
    /// <param name="redirectUris">Optional redirect URIs for authorization code flow.</param>
    /// <param name="postLogoutRedirectUris">Optional registered post-logout redirect URIs.</param>
    public Task CreateServiceAccountAsync(
        string clientId,
        string clientSecret,
        IReadOnlyList<string>? allowedScopes = null,
        IReadOnlyList<string>? allowedGrantTypes = null,
        IReadOnlyList<string>? redirectUris = null,
        IReadOnlyList<string>? postLogoutRedirectUris = null) =>
        this.SeederOrThrow.CreateServiceAccountAsync(
            clientId,
            clientSecret,
            allowedScopes,
            allowedGrantTypes,
            redirectUris,
            postLogoutRedirectUris);

    /// <summary>
    /// Obtains an access token for a service account using client credentials flow.
    /// </summary>
    /// <param name="clientId">The client ID.</param>
    /// <param name="clientSecret">The client secret.</param>
    /// <returns>The access token.</returns>
    public async Task<string> GetAccessTokenAsync(
        string clientId,
        string clientSecret,
        string scope = "api")
    {
        if (this.HttpClient is null)
        {
            throw new InvalidOperationException("HttpClient is not initialized.");
        }

        HttpResponseMessage response = await this.HttpClient.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["scope"] = scope
        }));

        if (!response.IsSuccessStatusCode)
        {
            string content = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException($"Failed to obtain access token: {response.StatusCode} - {content}");
        }

        JsonNode? json = await response.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>();
        return json?["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException("Access token not found in response.");
    }

    /// <summary>
    /// Creates an authenticated HttpClient with a bearer token.
    /// </summary>
    /// <param name="clientId">The client ID for authentication.</param>
    /// <param name="clientSecret">The client secret for authentication.</param>
    /// <returns>An HttpClient configured with the bearer token.</returns>
    public async Task<HttpClient> CreateAuthenticatedClientAsync(
        string clientId,
        string clientSecret,
        string scope = "ois.admin",
        IReadOnlyList<string>? allowedScopes = null,
        IReadOnlyList<string>? administrativePermissions = null)
    {
        await this.CreateServiceAccountAsync(clientId, clientSecret, allowedScopes ?? [scope]);
        if (scope == "ois.admin") { await this.SeederOrThrow.GrantAdministrativeFixtureAccessAsync(clientId); }
        if (administrativePermissions is not null)
        {
            await this.ExecuteDbContextAsync(async db =>
            {
                OpenIdentityStack.Domain.Applications.Application application = await db.Applications.SingleAsync(application => application.ClientId == clientId);
                OpenIdentityStack.Domain.Resources.ClientResourceGrant grant = await db.ClientResourceGrants.SingleAsync(grant => grant.ClientApplicationId == application.Id
                    && grant.ResourceId == OpenIdentityStack.Domain.Resources.ProtectedResource.AdministrativeResourceId);
                grant.Configure([], administrativePermissions);
                await db.SaveChangesAsync();
            });
        }
        string token = await this.GetAccessTokenAsync(clientId, clientSecret, scope);
        
        HttpClient client = this.CreateClient();
        client.Timeout = RequestTimeout;
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Explicit business resource setup for token-flow tests; grants no administrative access.</summary>
    public async Task GrantBusinessResourceFixtureAccessAsync(string clientId, string resourceScope = "api")
    {
        SharedKernel.IDateTimeProvider clock = Substitute.For<SharedKernel.IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        await this.ExecuteDbContextAsync(async db =>
        {
            const string permissionNamespace = "fixture-business";
            if (!await db.RegisteredApplications.AnyAsync(application => application.ApplicationIdentifier == permissionNamespace))
            {
                db.RegisteredApplications.Add(OpenIdentityStack.Domain.ApplicationPermissions.RegisteredApplication.Register(
                    permissionNamespace, "Fixture business API", null, "test-fixture", OpenIdentityStack.Domain.ApplicationPermissions.OwnerType.User,
                    [("records:read", "Read records", null, null)], "test-fixture", clock).Value);
            }
            OpenIdentityStack.Domain.Resources.ProtectedResource? resource = await db.ProtectedResources.SingleOrDefaultAsync(resource => resource.Scope == resourceScope);
            if (resource is null)
            {
                resource = OpenIdentityStack.Domain.Resources.ProtectedResource.Create($"urn:fixture:business:{resourceScope}", resourceScope,
                    "Fixture business API", [permissionNamespace]).Value;
                db.ProtectedResources.Add(resource);
            }
            OpenIdentityStack.Domain.Applications.Application client = await db.Applications.SingleAsync(application => application.ClientId == clientId);
            db.ClientResourceGrants.Add(OpenIdentityStack.Domain.Resources.ClientResourceGrant.Create(client.Id, resource.Id,
                [], [$"{permissionNamespace}:records:read"]).Value);
            await db.SaveChangesAsync();
        });
    }

    public HttpClient CreateClient(bool allowAutoRedirect = true)
    {
        if (this.Factory is null)
        {
            throw new InvalidOperationException("Factory is not initialized.");
        }

        return this.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = allowAutoRedirect,
            BaseAddress = new Uri("https://issuer.example.com")
        });
    }

    internal WebApplicationFactory<Program> WithWebHostBuilder(Action<IWebHostBuilder> configure) =>
        (this.Factory ?? throw new InvalidOperationException("Factory is not initialized.")).WithWebHostBuilder(configure);

    internal IServiceScope CreateScope() =>
        (this.Factory ?? throw new InvalidOperationException("Factory is not initialized.")).Services.CreateScope();

    public async Task ExecuteDbContextAsync(Func<OpenIdentityStackDbContext, Task> operation)
    {
        if (this.Factory is null)
        {
            throw new InvalidOperationException("Factory is not initialized.");
        }

        using IServiceScope scope = this.Factory.Services.CreateScope();
        OpenIdentityStackDbContext dbContext = scope.ServiceProvider.GetRequiredService<OpenIdentityStackDbContext>();
        await operation(dbContext);
    }

    internal async Task<OpenApiDocument> GetAdminOpenApiDocumentAsync()
    {
        if (this.Factory is null)
        {
            throw new InvalidOperationException("Factory is not initialized.");
        }

        using IServiceScope scope = this.Factory.Services.CreateScope();
        IOpenApiDocumentProvider provider = scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        return await provider.GetOpenApiDocumentAsync(TestContext.Current.CancellationToken);
    }

    public Task<Guid> CreateSessionAsync(
        Guid userId,
        string? ipAddress = null,
        string? userAgent = null,
        int? durationMinutes = null) =>
        this.SeederOrThrow.CreateSessionAsync(userId, ipAddress, userAgent, durationMinutes);

    public Task<string> CreateSessionMonitoringCookieAsync(Guid userId, Guid sessionId)
    {
        if (this.Factory is null)
        {
            throw new InvalidOperationException("Factory is not initialized.");
        }

        using IServiceScope scope = this.Factory.Services.CreateScope();
        ISessionMonitoringCookieService cookies = scope.ServiceProvider.GetRequiredService<ISessionMonitoringCookieService>();
        return Task.FromResult(cookies.Create(
            new SharedKernel.UserId(userId),
            new OpenIdentityStack.Domain.Common.SessionId(sessionId),
            DateTimeOffset.UtcNow.AddHours(1)));
    }

    public Task ValidateUserCredentialsAsync(string email, string password) =>
        this.SeederOrThrow.ValidateUserCredentialsAsync(email, password);

    /// <summary>
    /// Creates a test user via the test seeding API.
    /// </summary>
    internal Task CreatePlaygroundClientAsync() => this.SeederOrThrow.CreatePublicClientAsync(
        "ois-playground", "Playground", ["https://issuer.example.com/playground/callback"], allowedScopes: ["openid", "profile"]);

    public Task<Guid> CreateTestUserAsync(
        string email,
        string displayName,
        string password,
        OpenIdentityStack.Domain.Users.UserProfileData? profile = null) =>
        this.SeederOrThrow.CreateTestUserAsync(email, displayName, password, profile);

    public Task DisableUserAsync(Guid userId, string reason = "Test disabled user") =>
        this.SeederOrThrow.DisableUserAsync(userId, reason);

    /// <summary>
    /// Creates a test role via the test seeding API.
    /// </summary>
    public Task<Guid> CreateTestRoleAsync(string name, string? description = null) =>
        this.SeederOrThrow.CreateTestRoleAsync(name, description);

    /// <summary>
    /// Assigns a role to a user via the test seeding API.
    /// </summary>
    public Task AssignRoleToUserAsync(Guid userId, Guid roleId) =>
        this.SeederOrThrow.AssignRoleToUserAsync(userId, roleId);

    /// <summary>
    /// Gets the effective roles for a user via the test seeding API.
    /// </summary>
    public Task<IReadOnlyList<(Guid Id, string Name, string DisplayName)>> GetUserRolesAsync(Guid userId) =>
        this.SeederOrThrow.GetUserRolesAsync(userId);

    /// <summary>
    /// Verifies/activates a user via the test seeding API.
    /// </summary>
    public Task VerifyUserAsync(Guid userId) =>
        this.SeederOrThrow.VerifyUserAsync(userId);

    public async ValueTask DisposeAsync()
    {
        HttpClient?.Dispose();
        if (TestSeeder is not null)
        {
            await TestSeeder.DisposeAsync();
        }
        if (this.Factory is not null)
        {
            await this.Factory.DisposeAsync();
            Quartz.Diagnostics.LogProvider.SetLogProvider(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        }
        if (this.Connection is not null)
        {
            await this.Connection.DisposeAsync();
        }
        Environment.SetEnvironmentVariable("ConnectionStrings__openidentitystack", this.PreviousConnectionString);
        Environment.SetEnvironmentVariable("OpenIddict__Issuer", this.PreviousOpenIddictIssuer);
        if (this.usePostgres)
        {
            DbContextOptions<OpenIdentityStackDbContext> options = new DbContextOptionsBuilder<OpenIdentityStackDbContext>()
                .UseNpgsql(this.ConnectionString).Options;
            await using var db = new OpenIdentityStackDbContext(options);
            await db.Database.EnsureDeletedAsync();
        }
        GC.SuppressFinalize(this);
    }

    private sealed class OpenIdentityStackApiFactory(string connectionString, bool usePostgres) : WebApplicationFactory<Program>
    {
        // Independent instances of this test issuer must accept each other's tokens.
        private static readonly string SigningCertificate = CreateTestCertificate("Signing");
        private static readonly string EncryptionCertificate = CreateTestCertificate("Encryption");

        private static string CreateTestCertificate(string purpose)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN=Test {purpose}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            using X509Certificate2 certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddDays(1));
            return Convert.ToBase64String(certificate.Export(X509ContentType.Pfx));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("OpenIddict:Certificates:Signing:Base64", SigningCertificate);
            builder.UseSetting("OpenIddict:Certificates:Encryption:Base64", EncryptionCertificate);
            builder.ConfigureAppConfiguration((_, configurationBuilder) =>
            {
                configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:openidentitystack"] = connectionString,
                    ["OpenIddict:Issuer"] = "https://issuer.example.com"
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.Configure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>(
                    "PlaygroundOidc", options => options.BackchannelHttpHandler = this.Server.CreateHandler());
                services.PostConfigure<OpenApiOptions>("v1", options =>
                {
                    Func<ApiDescription, bool> include = options.ShouldInclude;
                    options.ShouldInclude = description => include(description) &&
                        (description.RelativePath == "api/admin" ||
                         description.RelativePath?.StartsWith("api/admin/", StringComparison.Ordinal) == true);
                });
                if (usePostgres) { return; }

                services.RemoveAll<DbContextOptions<OpenIdentityStackDbContext>>();
                services.RemoveAll<OpenIdentityStackDbContext>();

                services.AddDbContext<OpenIdentityStackDbContext>(options =>
                {
                    options.UseSqlite(connectionString);
                    options.UseOpenIddict();
                });

                services.PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    HealthCheckRegistration? postgresqlHealthCheck = options.Registrations
                        .FirstOrDefault(registration => string.Equals(registration.Name, "postgresql", StringComparison.OrdinalIgnoreCase));

                    if (postgresqlHealthCheck is not null)
                    {
                        options.Registrations.Remove(postgresqlHealthCheck);
                    }
                });
            });
        }
    }
}
