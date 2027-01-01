namespace OpenIdentityStack.Application.Resources;

public sealed record EffectiveAccessFilter(Guid ResourceId, string Permission, Guid? ApplicationId = null,
    string? PrincipalType = null, string? Source = null, string? Expiry = null)
{
    public bool IsValid => ResourceId != Guid.Empty && ApplicationId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(Permission) && Permission.Length <= 255 && !Permission.Contains('*') &&
        PrincipalType is null or "user" or "machine" &&
        Source is null or "direct" or "manual" or "scim" or "oidc" or "application" &&
        Expiry is null or "temporary" or "permanent";
}

public sealed record EffectiveAccessPath(string Source, Guid? RoleId = null, string? Role = null,
    Guid? GroupId = null, string? Group = null, Guid? MappingId = null, string? Directory = null,
    Guid? DirectoryGroupId = null, DateTimeOffset? ExpiresAt = null);

public sealed record EffectivePrincipal(Guid ApplicationId, string ClientId, Guid GrantId, string PrincipalType,
    Guid PrincipalId, string DisplayName, IReadOnlyList<EffectiveAccessPath> Paths);

public sealed record EffectiveAccessReport(Guid ResourceId, string Permission, DateTimeOffset EvaluatedAt,
    string Revision, string? Blocker, int TotalCount, IReadOnlyList<EffectivePrincipal> Items);

public interface IEffectiveAccessReader
{
    Task<EffectiveAccessReport> ReadAsync(EffectiveAccessFilter filter, int? page, int pageSize, CancellationToken ct);
}
