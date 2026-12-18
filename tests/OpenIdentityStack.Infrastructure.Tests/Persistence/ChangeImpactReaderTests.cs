using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Roles;
using OpenIdentityStack.Infrastructure.Tests.Common;
using SharedKernel;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence;

public sealed class ChangeImpactReaderTests(SqliteTestFixture fixture) : IClassFixture<SqliteTestFixture>
{
    [Theory]
    [InlineData("add-permission")]
    [InlineData("remove-permission")]
    [InlineData("add-mapping")]
    [InlineData("remove-mapping")]
    public async Task ReportsOnlyChangedUsersAndPermissions(string change)
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = fixture.CreateDbContext();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User alice = User.CreateFederated("alice@example.com", "Alice", clock).Value;
        User bob = User.CreateFederated("bob@example.com", "Bob", clock).Value;
        User carol = User.CreateFederated("carol@example.com", "Carol", clock).Value;
        Role role = Role.Create("operator", null).Value;
        Role other = Role.Create("other", null).Value;
        other.AddPermission("users:*");
        bool mapping = change.EndsWith("mapping", StringComparison.Ordinal);
        if (change != "add-permission") { role.AddPermission("users:read"); }
        Group group = Group.Create("Finance", null, clock).Value;
        group.AddMember(alice.Id, bob.Id, clock);
        group.AddMember(bob.Id, alice.Id, clock);
        if (change != "add-mapping")
        {
            group.AddMapping(MappingType.Role, mapping ? role.Id.Value.ToString() : role.Name, null, TokenTarget.Both, clock);
        }

        db.AddRange(alice, bob, carol, role, other, group,
            RoleAssignment.ForUser(bob.Id, other.Id).Value, RoleAssignment.ForUser(carol.Id, role.Id).Value);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        string target = change switch
        {
            "add-mapping" => role.Id.Value.ToString(),
            "remove-mapping" => group.Mappings.Single().GetDeterministicId().ToString(),
            _ => "users:read"
        };
        ChangeImpact impact = await new ChangeImpactReader(db).ReadAsync(mapping ? group.Id.Value : role.Id.Value,
            change, target, 1, CancellationToken.None);

        impact.Notice.ShouldBeNull();
        impact.TotalCount.ShouldBe(mapping ? 1 : 2);
        string[] expected = mapping ? ["Alice"] : ["Alice", "Carol"];
        impact.Users.Select(item => item.DisplayName).ShouldBe(expected);
        impact.Users[0].Permissions.ShouldBe(["users:read"]);
        db.ChangeTracker.Entries().ShouldBeEmpty();
    }
}
