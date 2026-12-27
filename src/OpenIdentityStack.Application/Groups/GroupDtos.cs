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
    int Page,
    int PageSize,
    int TotalCount,
    string? NextPageToken)
{
    public int TotalPages => this.PageSize > 0 ? (int)Math.Ceiling((double)this.TotalCount / this.PageSize) : 0;
}

public record AddGroupMemberRequest(
    Guid UserId);

public record CreateGroupMappingRequest(
    MappingType MappingType,
    Guid? TargetRoleId,
    string? ClaimType,
    string? ClaimValue,
    TokenTarget TokenTarget,
    int? Priority);

public record GroupMappingResponse(
    Guid Id,
    MappingType MappingType,
    Guid? TargetRoleId,
    string? ClaimType,
    string? ClaimValue,
    TokenTarget TokenTarget,
    string? RoleName = null);
