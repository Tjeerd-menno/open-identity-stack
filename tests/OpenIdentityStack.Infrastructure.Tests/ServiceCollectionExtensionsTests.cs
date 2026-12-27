using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Infrastructure.Common;
using OpenIdentityStack.Infrastructure.Identity;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Federation;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using OpenIdentityStack.Infrastructure.Persistence.Roles;
using OpenIdentityStack.Infrastructure.Persistence.Sessions;
using OpenIdentityStack.Infrastructure.Persistence.Users;

using SharedKernel;
namespace OpenIdentityStack.Infrastructure.Tests;

public sealed class ServiceCollectionExtensionsTests
{
    [Fact]
    public void AddInfrastructure_WithoutAnActor_UsesAnUnauthenticatedContext()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure("Host=localhost;Database=test;Username=test;Password=test", BuildTestConfiguration(), "Testing");
        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IAdministrativeActorContext>().Current.ShouldBeNull();
    }

    [Fact]
    public void AddInfrastructure_PreservesTheHostActorContext()
    {
        var services = new ServiceCollection();
        IAdministrativeActorContext actor = Substitute.For<IAdministrativeActorContext>();
        services.AddSingleton(actor);
        services.AddInfrastructure("Host=localhost;Database=test;Username=test;Password=test", BuildTestConfiguration(), "Testing");
        using ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<IAdministrativeActorContext>().ShouldBeSameAs(actor);
    }

    private static IConfiguration BuildTestConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Testing"
            })
            .Build();

    private static IConfiguration BuildAspireConfiguration(string? connectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:openidentitystack"] = connectionString
            })
            .Build();

    private static IHostEnvironment BuildHostEnvironment(string environmentName)
    {
        IHostEnvironment environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        return environment;
    }

    [Fact]
    public void AddInfrastructure_RegistersPlatformServicesAndRepositories()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure("Host=localhost;Database=test;Username=test;Password=test", BuildTestConfiguration(), "Testing");
        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        scope.ServiceProvider.GetRequiredService<IDateTimeProvider>().ShouldBeOfType<DateTimeProvider>();
        scope.ServiceProvider.GetRequiredService<IPasswordHasher>().ShouldBeOfType<PasswordHasher>();
        scope.ServiceProvider.GetRequiredService<IUserRepository>().ShouldBeOfType<UserRepository>();
        scope.ServiceProvider.GetRequiredService<IRoleRepository>().ShouldBeOfType<RoleRepository>();
        scope.ServiceProvider.GetRequiredService<IGroupRepository>().ShouldBeOfType<GroupRepository>();
        scope.ServiceProvider.GetRequiredService<ISessionRepository>().ShouldBeOfType<SessionRepository>();
        scope.ServiceProvider.GetRequiredService<IUpstreamProviderRepository>().ShouldBeOfType<UpstreamProviderRepository>();
    }

    [Fact]
    public void AddInfrastructure_RegistersSecretProtector_AsSingleton()
    {
        var services = new ServiceCollection();

        services.AddInfrastructure("Host=localhost;Database=test;Username=test;Password=test", BuildTestConfiguration(), "Testing");

        ServiceDescriptor? descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(ISecretProtector));
        descriptor.ShouldNotBeNull();
        descriptor.ImplementationType.ShouldBe(typeof(AesSecretProtector));
        descriptor.Lifetime.ShouldBe(ServiceLifetime.Singleton);
    }

    [Fact]
    public void AddInfrastructure_WithoutConfiguredIssuer_ResolvesFrontChannelLogoutService()
    {
        var services = new ServiceCollection();

        services.AddInfrastructure("Data Source=:memory:", BuildTestConfiguration(), "Testing");
        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        IFrontChannelLogoutService service = scope.ServiceProvider.GetRequiredService<IFrontChannelLogoutService>();

        service.ShouldBeOfType<FrontChannelLogoutService>();
    }

    [Fact]
    public void AddInfrastructureWithAspire_ThrowsWhenConnectionStringMissing()
    {
        var services = new ServiceCollection();

        Should.Throw<InvalidOperationException>(() =>
            services.AddInfrastructureWithAspire(
                BuildAspireConfiguration(connectionString: null),
                BuildHostEnvironment("Testing")));
    }

    [Fact]
    public void AddInfrastructureWithAspire_UsesSqliteInTesting_WhenSqliteConnectionStringIsConfigured()
    {
        var services = new ServiceCollection();
        IConfiguration configuration = BuildAspireConfiguration("Data Source=:memory:");

        services.AddInfrastructureWithAspire(configuration, BuildHostEnvironment("Testing"));
        ServiceProvider provider = services.BuildServiceProvider();

        DbContextOptions<OpenIdentityStackDbContext> options = provider.GetRequiredService<DbContextOptions<OpenIdentityStackDbContext>>();
        options.Extensions.Any(e => string.Equals(e.GetType().Name, "SqliteOptionsExtension", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Fact]
    public void AddInfrastructureWithAspire_UsesNpgsqlOutsideTesting_WhenPostgresConnectionStringIsConfigured()
    {
        var services = new ServiceCollection();
        IConfiguration configuration = BuildAspireConfiguration("Host=localhost;Database=test;Username=test;Password=test");

        services.AddInfrastructureWithAspire(configuration, BuildHostEnvironment("Development"));
        ServiceProvider provider = services.BuildServiceProvider();

        DbContextOptions<OpenIdentityStackDbContext> options = provider.GetRequiredService<DbContextOptions<OpenIdentityStackDbContext>>();
        options.Extensions.Any(e => string.Equals(e.GetType().Name, "NpgsqlOptionsExtension", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
