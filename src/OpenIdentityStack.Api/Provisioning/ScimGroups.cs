using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using System.Text.Json.Nodes;
using static OpenIdentityStack.Api.Provisioning.ScimProtocol;

namespace OpenIdentityStack.Api.Provisioning;

internal sealed partial class ProvisioningApi
{
    private async Task<ScimResponse> GroupsAsync(string source, HttpRequest request, Guid? id, JsonObject? body,
        string root, CancellationToken ct)
    {
        bool omitMembers = string.Equals(request.Query["excludedAttributes"], "members", StringComparison.OrdinalIgnoreCase);
        object View(DirectoryGroup item) => new
        {
            schemas = new[] { Core + "Group" }, id = item.Id, externalId = item.ExternalId,
            displayName = item.DisplayName, meta = new { resourceType = "Group", location = root + item.Id },
            members = omitMembers ? null : item.Members.OrderBy(x => x.UserId.Value).Select(m => new { value = m.UserId.Value, type = "User" }).ToArray()
        };
        IQueryable<DirectoryGroup> groups = db.DirectoryGroups.Where(x => x.Source == source && !x.FromLogin).Include(x => x.Members);
        if (request.Method == "GET" && !id.HasValue)
        {
            (string field, string value, int start, int count) = Query(request.Query);
            string normalized = value.ToUpperInvariant();
            IQueryable<DirectoryGroup> filtered = field switch
            {
                "" => groups,
                "externalid" => groups.Where(x => x.ExternalId == value),
                "displayname" => groups.Where(x => x.NormalizedName == normalized),
                _ => throw BadFilter()
            };
            int total = await filtered.CountAsync(ct);
            DirectoryGroup[] page = await filtered.AsNoTracking().OrderBy(x => x.Id).Skip(start - 1).Take(count).ToArrayAsync(ct);
            return new(200, List(page.Select(View).ToArray(), total, start));
        }
        DirectoryGroup? group = id.HasValue ? await groups.Include(x => x.Contributions).AsSplitQuery()
            .SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw Missing() : null;
        if (request.Method == "GET") { return new(200, View(group!)); }
        if (request.Method == "DELETE")
        {
            db.DirectoryGroups.Remove(group!);
            return new(204);
        }
        bool patch = request.Method == "PATCH";
        string? externalId = group?.ExternalId;
        string? display = patch ? group!.DisplayName : null;
        HashSet<UserId> desired = patch ? group!.Members.Select(x => x.UserId).ToHashSet() : [];
        HashSet<UserId> referenced = [];
        IEnumerable<(string Action, string Path, JsonNode? Value)> changes = patch ? Operations(body!)
            : body!.Select(attribute => ("replace", attribute.Key.ToLowerInvariant(), attribute.Value));
        foreach ((string action, string path, JsonNode? value) in changes)
        {
            switch (path)
            {
                case "meta" or "schemas" or "id" when !patch: break;
                case "externalid" when action != "remove":
                    if (externalId is not null && externalId != Text(value)) { throw new ProvisioningFailure(400, "externalId is immutable.", "mutability"); }
                    externalId = Text(value);
                    break;
                case "displayname" when action != "remove": display = Text(value); break;
                case "members" when action == "remove" && value is null: desired.Clear(); break;
                case "members" when value is JsonArray members:
                    if (action == "replace") { desired.Clear(); }
                    foreach (JsonNode? item in members)
                    {
                        if (item is not JsonObject member || member["type"] is not null && !string.Equals(Text(member["type"]), "User", StringComparison.OrdinalIgnoreCase)
                            || !Guid.TryParse(Text(member["value"]), out Guid memberId)) { throw Invalid(); }
                        var user = new UserId(memberId);
                        referenced.Add(user);
                        if (action == "remove") { desired.Remove(user); }
                        else { desired.Add(user); }
                    }
                    break;
                case var _ when action == "remove" && path.StartsWith("members[value eq \"", StringComparison.Ordinal)
                    && path.EndsWith("\"]", StringComparison.Ordinal) && path.Length == 56 && Guid.TryParseExact(path[18..^2], "D", out Guid removed):
                    referenced.Add(new UserId(removed));
                    desired.Remove(new UserId(removed));
                    break;
                default: throw Invalid();
            }
        }
        if (externalId is null || display is null) { throw Invalid(); }
        if (referenced.Count > 0 && await db.DirectoryUsers.CountAsync(x => x.Source == source && !x.Deleted && referenced.Contains(x.UserId), ct) != referenced.Count)
        {
            throw new ProvisioningFailure(400, "Reference only existing users from this source. Nested groups are unsupported.", "invalidValue");
        }
        if (group is null)
        {
            group = new() { Source = source, DisplayName = display, ExternalId = externalId };
            db.DirectoryGroups.Add(group);
        }
        group.DisplayName = display;
        group.NormalizedName = display.ToUpperInvariant();
        group.Members.RemoveAll(x => !desired.Contains(x.UserId));
        desired.ExceptWith(group.Members.Select(x => x.UserId));
        foreach (UserId user in desired) { group.Members.Add(new() { UserId = user, ExternalGroupId = group.Id }); }
        group.Revision++;
        DirectoryAccess.Reconcile(group);
        return new(id is null ? 201 : 200, View(group), root + group.Id);
    }
}
