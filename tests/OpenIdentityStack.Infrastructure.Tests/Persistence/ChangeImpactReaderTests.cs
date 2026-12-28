using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Domain.ApplicationPermissions;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using OpenIdentityStack.Infrastructure.Persistence.Roles;
using OpenIdentityStack.Infrastructure.Tests.Common;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence;

public sealed class ChangeImpactReaderTests(SqliteTestFixture fixture) : IClassFixture<SqliteTestFixture>
{
    private static async Task ApproveAsync(OpenIdentityStackDbContext db, Group group, params User[] members)
    {
        DirectoryAccess access = await DirectoryAccess.ResolveAsync(db, group, CancellationToken.None);
        access.Conflict.ShouldBeNull();
        var directory = new DirectoryGroup
        {
            Source = "directory", ExternalId = group.Name, DisplayName = group.Name, LocalId = group.Id,
            ApprovedAccess = access.Fingerprint
        };
        foreach (User member in members)
        {
            directory.Members.Add(new() { ExternalGroupId = directory.Id, UserId = member.Id });
        }
        DirectoryAccess.Reconcile(directory);
        db.DirectoryGroups.Add(directory);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManagementAuthorityBlocksDirectoryMembershipButNotManualMembership(bool owner)
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = fixture.CreateDbContext();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User alice = User.CreateFederated("alice@example.com", "Alice", clock).Value;
        User bob = User.CreateFederated("bob@example.com", "Bob", clock).Value;
        Group group = Group.Create("Finance", null, clock).Value;
        group.AddMember(bob.Id, alice.Id, clock);
        db.AddRange(alice, bob, group);
        await db.SaveChangesAsync();
        await ApproveAsync(db, group, alice, bob);
        var repository = new GroupRepository(db);
        (await repository.GetGroupsForUserAsync(alice.Id)).Count.ShouldBe(1);

        string principal = group.Id.Value.ToString("N").ToUpperInvariant();
        RegisteredApplication application = RegisteredApplication.Register("orders", "Orders", null,
            owner ? principal : "admin", owner ? OwnerType.Group : OwnerType.User,
            [("order:read", "Read", null, null)], "admin", clock).Value;
        if (!owner) { application.AddMaintainer(principal, OwnerType.Group, "admin", clock).IsSuccess.ShouldBeTrue(); }
        db.Add(application);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        DirectoryAccess blocked = await DirectoryAccess.ResolveAsync(db, group, CancellationToken.None);
        blocked.Fingerprint.ShouldBeNull();
        blocked.Conflict.ShouldNotBeNull();
        (await repository.GetGroupsForUserAsync(alice.Id)).ShouldBeEmpty();
        (await repository.GetGroupsForUserAsync(bob.Id)).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("add-permission")]
    [InlineData("remove-permission")]
    [InlineData("add-mapping")]
    [InlineData("remove-mapping")]
    public async Task ReportsSuspendedDirectoryAccessAndExcludesSurvivingPaths(string change)
    {
        await fixture.ClearAllDataAsync();
        await using OpenIdentityStackDbContext db = fixture.CreateDbContext();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        User alice = User.CreateFederated("alice@example.com", "Alice", clock).Value;
        User bob = User.CreateFederated("bob@example.com", "Bob", clock).Value;
        Role role = Role.Create("operator", null).Value;
        role.AddPermission("users:read");
        Role other = Role.Create("other", null).Value;
        other.AddPermission("groups:read");
        Group group = Group.Create("Finance", null, clock).Value;
        Group retained = Group.Create("Backup", null, clock).Value;
        group.AddMapping(MappingType.Role, other.Name, null, TokenTarget.Both, clock);
        if (change != "add-mapping") { group.AddMapping(MappingType.Role, role.Name, null, TokenTarget.Both, clock); }
        retained.AddMapping(MappingType.Role, other.Name, null, TokenTarget.Both, clock);
        db.AddRange(alice, bob, role, other, group, retained);
        await db.SaveChangesAsync();
        await ApproveAsync(db, group, alice, bob);
        await ApproveAsync(db, retained, bob);
        string target = change switch
        {
            "add-mapping" => role.Id.Value.ToString(),
            "remove-mapping" => group.Mappings.Single(m => m.Target == role.Name).GetDeterministicId().ToString(),
            "add-permission" => "users:write",
            _ => "users:read"
        };
        Guid subject = change.EndsWith("mapping", StringComparison.Ordinal) ? group.Id.Value : role.Id.Value;
        ChangeImpact impact = await new ChangeImpactReader(db).ReadAsync(subject, change, target, 1, CancellationToken.None);
        impact.Notice.ShouldBeNull();
        impact.TotalCount.ShouldBe(change == "add-mapping" ? 1 : 2);
        impact.Users[0].DisplayName.ShouldBe("Alice");
        string[] lost = change == "add-mapping" ? ["groups:read"] : ["groups:read", "users:read"];
        impact.Users[0].Permissions.ShouldBe(lost);
        if (change != "add-mapping") { impact.Users[1].Permissions.ShouldBe(["users:read"]); }
        db.ChangeTracker.Entries().ShouldBeEmpty();
    }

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
