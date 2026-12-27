using OpenIdentityStack.Domain.Groups;

using SharedKernel;
namespace OpenIdentityStack.Application.Groups;

public record CreateGroupRequest(
    string Name,
    string? Description,
    Guid? ParentGroupId);

public record UpdateGroupRequest(
    string? Name,
    string? Description);

public record GroupResponse(
    Guid Id,
    string Name,
    string? Description,
    Guid? ParentGroupId,
    DateTime CreatedAt);

public record GroupListResponse(
    IEnumerable<GroupResponse> Items,
    string? NextPageToken);

public record GroupMappingResponse(
    Guid Id,
    MappingType MappingType,
    Guid? TargetRoleId,
    string? ClaimType,
    string? ClaimValue,
    TokenTarget TokenTarget,
    string? RoleName = null);
