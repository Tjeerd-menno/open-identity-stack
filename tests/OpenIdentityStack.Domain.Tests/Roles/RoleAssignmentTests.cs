
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Roles;

using SharedKernel;
namespace OpenIdentityStack.Domain.Tests.Roles;
/// <summary>
/// Unit tests for the RoleAssignment entity.
/// </summary>
public sealed class RoleAssignmentTests
{
    #region Create Tests

    [Fact]
    public void Create_WithValidParameters_ReturnsAssignment()
    {
        // Arrange
        var userId = UserId.Create();
        var roleId = RoleId.Create();
        DateTimeOffset assignedAt = DateTimeOffset.UtcNow;

        // Act
        Result<RoleAssignment> result = RoleAssignment.Create(userId, roleId, assignedAt);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.UserId.ShouldBe(userId);
        result.Value.RoleId.ShouldBe(roleId);
        result.Value.AssignedAt.ShouldBe(assignedAt);
    }

    [Fact]
    public void Create_WithDefaultUserId_ReturnsError()
    {
        // Arrange
        var userId = default(UserId);
        var roleId = RoleId.Create();

        // Act
        Result<RoleAssignment> result = RoleAssignment.Create(userId, roleId, DateTimeOffset.UtcNow);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldContain("UserIdRequired");
    }

    [Fact]
    public void Create_WithDefaultRoleId_ReturnsError()
    {
        // Arrange
        var userId = UserId.Create();
        var roleId = default(RoleId);

        // Act
        Result<RoleAssignment> result = RoleAssignment.Create(userId, roleId, DateTimeOffset.UtcNow);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldContain("RoleIdRequired");
    }

    #endregion

    #region Factory Method Tests

    [Fact]
    public void ForUser_CreatesAssignmentWithCurrentTime()
    {
        // Arrange
        var userId = UserId.Create();
        var roleId = RoleId.Create();
        DateTimeOffset beforeCreate = DateTimeOffset.UtcNow;

        // Act
        Result<RoleAssignment> result = RoleAssignment.ForUser(userId, roleId);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.UserId.ShouldBe(userId);
        result.Value.RoleId.ShouldBe(roleId);
        result.Value.AssignedAt.ShouldBeGreaterThanOrEqualTo(beforeCreate);
    }

    #endregion
}
