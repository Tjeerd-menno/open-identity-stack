using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Groups;
using OpenIdentityStack.Domain.Roles;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenIdentityStack.Infrastructure.Persistence.Groups;

public sealed record DirectoryAccess(string? Fingerprint, string[] Permissions, string? Conflict)
{
    public static string RevisionOf<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    // Match effective role lookup: a named role wins over a GUID-shaped fallback.
    // Recheck the approved permissions on every read so a later role edit cannot widen an external grant.
    public static async Task<DirectoryAccess> ResolveAsync(OpenIdentityStackDbContext db, Group group, CancellationToken ct)
    {
        List<Role> roles = [];
        foreach (GroupMapping mapping in group.Mappings.OrderBy(x => x.Target, StringComparer.Ordinal))
        {
            if (mapping.Type != MappingType.Role) { return new(null, [], "Only role mappings are supported."); }
            string name = mapping.Target.Trim().ToLowerInvariant();
            Role? role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(x => x.Name == name, ct);
            if (role is null && Guid.TryParse(name, out Guid id))
            {
                role = await db.Roles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == new RoleId(id), ct);
            }
            if (role is null || !role.IsActive) { return new(null, [], "Resolve missing or inactive roles."); }
            if (UnrestrictedGrantPolicy.IncludesAllPermissions(role.Permissions))
            {
                return new(null, [], "Unrestricted roles cannot be synchronized.");
            }
            roles.Add(role);
        }
        string signature = RevisionOf(roles.Select(r => new { r.Id, r.Name, Permissions = r.Permissions.Order(StringComparer.Ordinal) }));
        return new(signature, roles.SelectMany(x => x.Permissions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(), null);
    }

    public static void Reconcile(DirectoryGroup group)
    {
        var desired = group.Members.Select(m => m.UserId).ToHashSet();
        foreach (DirectoryContribution existing in group.Contributions.ToArray())
        {
            if (group.LocalId is not { } target || !desired.Remove(existing.UserId))
            {
                group.Contributions.Remove(existing);
            }
            else { existing.GroupId = target; }
        }
        if (group.LocalId is not { } localId) { return; }
        foreach (UserId id in desired)
        {
            group.Contributions.Add(new() { ExternalGroupId = group.Id, UserId = id, GroupId = localId });
        }
    }
}
