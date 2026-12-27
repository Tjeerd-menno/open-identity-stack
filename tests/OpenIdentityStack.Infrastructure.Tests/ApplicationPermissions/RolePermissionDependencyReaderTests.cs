using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Infrastructure.ApplicationPermissions;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Tests.Common;

namespace OpenIdentityStack.Infrastructure.Tests.ApplicationPermissions;

public sealed class RolePermissionDependencyReaderTests(AdministrativeAuthorityTestFixture fixture)
    : IClassFixture<AdministrativeAuthorityTestFixture>
{
    [Fact]
    public async Task GetDependenciesAsync_MatchesExactAndResourceGrantsAndLimitsGlobalWildcardToPlatform()
    {
        await using OpenIdentityStackDbContext db = fixture.CreateDbContext();
        Assert.SkipUnless(db.Database.IsNpgsql(), "JSONB containment requires PostgreSQL.");
        db.Roles.AddRange(
            CreateRole("Readers", "orders-api:order:read"),
            CreateRole("Order admins", "orders-api:order:*"),
            CreateRole("Invoice admins", "orders-api:invoice:*"),
            CreateRole("Application admins", "orders-api:*"),
            CreateRole("User admins", "users:*"),
            CreateRole("Platform admins", "*"));
        await db.SaveChangesAsync();

        var reader = new RolePermissionDependencyReader(db);
        IReadOnlyList<RoleAssignmentDependency> dependencies = await reader.GetDependenciesAsync("orders-api:order:read");

        dependencies.Select(d => d.DependentName).ShouldBe(["Readers", "Order admins"], ignoreOrder: true);
        dependencies.ShouldAllBe(d => d.Impact == DependencyImpact.BlocksRetirement);

        IReadOnlyList<RoleAssignmentDependency> platformDependencies = await reader.GetDependenciesAsync("users:read");
        platformDependencies.Select(d => d.DependentName).ShouldBe(["User admins", "Platform admins"], ignoreOrder: true);
    }

    private static Role CreateRole(string name, string permission)
    {
        Role role = Role.Create(name, null).Value;
        role.SetPermissions([permission]);
        role.Permissions.ShouldBe([permission]);
        return role;
    }
}
