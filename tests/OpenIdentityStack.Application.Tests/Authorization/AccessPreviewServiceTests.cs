using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Groups;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using SharedKernel;

namespace OpenIdentityStack.Application.Tests.Authorization;

public sealed class AccessPreviewServiceTests
{
    [Theory]
    [InlineData("add-role", false, false, true)]
    [InlineData("remove-role", true, false, false)]
    [InlineData("add-group", false, false, true)]
    [InlineData("remove-group", false, true, false)]
    [InlineData("remove-group", true, true, true)]
    [InlineData("remove-role", true, true, true)]
    public async Task Preview_ChangesOnlyTheSelectedPath(string change, bool direct, bool member, bool expected)
    {
        IAccessExplorer explorer = Substitute.For<IAccessExplorer>();
        IRoleRepository roles = Substitute.For<IRoleRepository>();
        IGroupRepository groups = Substitute.For<IGroupRepository>();
        IDateTimeProvider clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTimeOffset.UtcNow);
        var user = new UserId(Guid.NewGuid());
        Role role = Role.Create("operator", null).Value;
        role.AddPermission("orders:invoice:*");
        Group group = Group.Create("Finance", null, clock).Value;
        group.AddMapping(MappingType.Role, role.Name, null, TokenTarget.Both, clock);
        Role[] assignments = direct ? [role] : [];
        Group[] memberships = member ? [group] : [];
        roles.GetUserRolesAsync(user, true, Arg.Any<CancellationToken>()).Returns(assignments);
        roles.GetByIdAsync(role.Id, Arg.Any<CancellationToken>()).Returns(role);
        roles.GetByNamesAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<CancellationToken>()).Returns(new[] { role });
        groups.GetGroupsForUserAsync(user, Arg.Any<CancellationToken>()).Returns(memberships);
        groups.GetByIdAsync(group.Id, Arg.Any<CancellationToken>()).Returns(group);
        explorer.GetCeilingAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), user, Arg.Any<CancellationToken>())
            .Returns(new AccessExplanation(null, [
                new("orders:invoice:read", true, [], false),
                new("orders:invoice:write", false, [], false),
                new("orders:other:read", true, [], false)], []));
        var service = new AccessPreviewService(explorer, roles, groups, new RequestScopedUserGroupsProvider(groups));

        AccessPreview result = await service.PreviewAsync(Guid.NewGuid(), Guid.NewGuid(), user, change,
            change.EndsWith("role", StringComparison.Ordinal) ? role.Id.Value : group.Id.Value, CancellationToken.None);

        result.Notice.ShouldBeNull();
        await roles.Received(1).GetUserRolesAsync(user, true, Arg.Any<CancellationToken>());
        await explorer.DidNotReceiveWithAnyArgs().ExplainAsync(default, default, default!, default);
        result.Permissions[0].GrantedBefore.ShouldBe(direct || member);
        result.Permissions[0].GrantedAfter.ShouldBe(expected);
        result.Permissions[1].GrantedAfter.ShouldBe(expected);
        result.Permissions[1].AllowedByClient.ShouldBeFalse();
        result.Permissions[2].GrantedAfter.ShouldBeFalse();
        assignments.Length.ShouldBe(direct ? 1 : 0);
        memberships.Length.ShouldBe(member ? 1 : 0);
        group.Mappings.Count.ShouldBe(1);
        if (member && !direct)
        {
            AccessPreview inherited = await service.PreviewAsync(Guid.NewGuid(), Guid.NewGuid(), user, "remove-role",
                role.Id.Value, CancellationToken.None);
            inherited.Notice.ShouldBe("This role is not assigned directly.");
        }
    }
}
