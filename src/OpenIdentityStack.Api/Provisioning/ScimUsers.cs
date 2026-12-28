using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using OpenIdentityStack.Application.Authorization;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Sessions;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Groups;
using static OpenIdentityStack.Api.Provisioning.ScimProtocol;

namespace OpenIdentityStack.Api.Provisioning;

internal sealed partial class ProvisioningApi
{
    private async Task<ScimResponse> UsersAsync(DirectorySource directory, HttpRequest request, Guid? id, JsonObject? body,
        string root, CancellationToken ct)
    {
        object View(DirectoryUser item) => new
        {
            schemas = new[] { Core + "User" }, id = item.UserId.Value, externalId = item.ExternalId,
            userName = item.UserName, displayName = item.Account.DisplayName, active = !item.Account.DirectoryDisabled,
            name = new { givenName = item.Account.GivenName, familyName = item.Account.FamilyName },
            emails = new[] { new { value = item.Account.Email, type = "work", primary = true } },
            meta = new { resourceType = "User", location = root + item.UserId.Value }
        };
        IQueryable<DirectoryUser> users = db.DirectoryUsers.Include(x => x.Account).Where(x => x.Source == directory.Id);
        if (request.Method == "GET" && !id.HasValue)
        {
            (string field, string value, int start, int count) = Query(request.Query);
            string normalized = value.ToUpperInvariant();
            users = users.AsNoTracking().Where(x => !x.Deleted);
            users = field switch
            {
                "" => users,
                "externalid" => users.Where(x => x.ExternalId == value),
                "username" => users.Where(x => x.NormalizedName == normalized),
                "emails.value" => users.Where(x => x.Account.NormalizedEmail == normalized),
                _ => throw BadFilter()
            };
            int total = await users.CountAsync(ct);
            DirectoryUser[] page = await users.OrderBy(x => x.UserId).Skip(start - 1).Take(count).ToArrayAsync(ct);
            return new(200, List(page.Select(View).ToArray(), total, start));
        }

        DirectoryUser? current = id is { } key ? await users.SingleOrDefaultAsync(x => x.UserId == new UserId(key), ct) ?? throw Missing() : null;
        if (current?.Deleted == true && request.Method is not ("PUT" or "DELETE")) { throw Missing(); }
        if (request.Method == "GET") { return new(200, View(current!)); }
        if (request.Method == "DELETE")
        {
            if (!current!.Deleted)
            {
                await SetActiveAsync(current.Account, false, ct);
                current.Deleted = true;
                DirectoryGroup[] groups = await db.DirectoryGroups.Include(x => x.Members).Include(x => x.Contributions).AsSplitQuery()
                    .Where(x => x.Source == directory.Id && x.Members.Any(m => m.UserId == current.UserId)).ToArrayAsync(ct);
                foreach (DirectoryGroup group in groups)
                {
                    group.Members.RemoveAll(m => m.UserId == current.UserId);
                    group.Revision++;
                    DirectoryAccess.Reconcile(group);
                }
            }
            return new(204);
        }

        bool patch = request.Method == "PATCH";
        string? userName = patch ? current!.UserName : null;
        string? externalId = current?.ExternalId;
        string? display = patch ? current!.Account.DisplayName : null;
        string? given = patch ? current!.Account.GivenName : null;
        string? family = patch ? current!.Account.FamilyName : null;
        string? email = patch ? current!.Account.Email : null;
        bool active = current is null || !current.Account.DirectoryDisabled;
        IEnumerable<(string Action, string Path, JsonNode? Value)> changes = patch ? Operations(body!)
            : body!.Select(attribute => ("replace", attribute.Key.ToLowerInvariant(), attribute.Value));
        foreach ((string action, string path, JsonNode? value) in changes)
        {
            bool remove = action == "remove";
            switch (path)
            {
                case "meta" or "schemas" or "id" when !patch: break;
                case "externalid" when !remove:
                    if (externalId is not null && externalId != Text(value)) { throw new ProvisioningFailure(400, "externalId is immutable.", "mutability"); }
                    externalId = Text(value);
                    break;
                case "username" when !remove: userName = Text(value); break;
                case "displayname": display = remove ? null : Text(value); break;
                case "name.givenname": given = remove ? null : Text(value); break;
                case "name.familyname": family = remove ? null : Text(value); break;
                case "name" when remove: given = family = null; break;
                case "name" when value is JsonObject name:
                    if (name.Any(p => p.Key.ToLowerInvariant() is not ("givenname" or "familyname"))) { throw Invalid(); }
                    given = name["givenName"] is null ? null : Text(name["givenName"]);
                    family = name["familyName"] is null ? null : Text(name["familyName"]);
                    break;
                case "emails" when !remove && value is JsonArray { Count: 1 } addresses && addresses[0] is JsonObject address:
                    email = Text(address["value"]);
                    break;
                case "emails.value" or "emails[type eq \"work\"].value" when !remove: email = Text(value); break;
                case "active" when !remove && value is JsonValue scalar:
                    if (!scalar.TryGetValue(out active) && !bool.TryParse(Text(value), out active)) { throw Invalid(); }
                    break;
                default: throw Invalid();
            }
        }
        if (userName is null || externalId is null) { throw Invalid(); }
        display ??= userName;
        email ??= userName;
        string normalizedName = userName.ToUpperInvariant();
        string normalizedEmail = email.ToUpperInvariant();
        UserId accountId = current?.UserId ?? UserId.Empty;
        if (await users.AnyAsync(x => x.UserId != accountId && (x.NormalizedName == normalizedName || x.ExternalId == externalId), ct)
            || await db.Users.AnyAsync(x => x.Id != accountId && x.NormalizedEmail == normalizedEmail, ct)) { throw Conflict(); }

        if (current is null)
        {
            Result<User> account = User.CreateFederated(email, display, clock, new UserProfileData(given, family));
            if (account.IsFailure) { throw Invalid(); }
            if (directory.ProviderId is { } providerId)
            {
                UpstreamProvider? provider = await db.UpstreamProviders.SingleOrDefaultAsync(x => x.Id == new UpstreamProviderId(providerId), ct);
                if (provider is null || !provider.IsActive || provider.BoundIssuer is not null && provider.BoundIssuer != directory.Issuer)
                {
                    throw Denied();
                }
                if (await db.Users.AnyAsync(user => user.UpstreamIdentities.Any(identity =>
                    identity.SubjectId == externalId && (identity.ProviderId == provider.Id || identity.Issuer == directory.Issuer)), ct))
                {
                    throw Conflict();
                }
                // Only an explicitly trusted source may assert an exact OIDC subject for a brand new account.
                account = User.ProvisionFederated(email, display, provider.Id, provider.Name, externalId, directory.Issuer!, new UserProfileData(given, family));
                if (account.IsFailure) { throw Invalid(); }
            }
            current = new DirectoryUser
            {
                Source = directory.Id, UserId = account.Value.Id, Account = account.Value, ExternalId = externalId, UserName = userName
            };
            db.DirectoryUsers.Add(current);
        }
        else if (current.Account.UpdateDirectoryProfile(email, display, given, family, clock).IsFailure) { throw Invalid(); }
        current.UserName = userName;
        current.NormalizedName = normalizedName;
        current.Deleted = false;
        await SetActiveAsync(current.Account, active, ct);
        return new(id is null ? 201 : 200, View(current), root + current.UserId.Value);
    }

    private async Task SetActiveAsync(User user, bool active, CancellationToken ct)
    {
        if (active == !user.DirectoryDisabled) { return; }
        if (active)
        {
            Result<IReadOnlyList<Application.Roles.Queries.RoleDto>> roles = await effectiveRoles.HandleAsync(user.Id, ct);
            if (roles.IsFailure || roles.Value.Any(x => UnrestrictedGrantPolicy.IncludesAllPermissions(x.Permissions)))
            {
                throw new ProvisioningFailure(403, "Resolve privileged grants before directory reactivation.");
            }
        }
        if (user.SetDirectoryEnabled(active, clock).IsFailure) { throw Invalid(); }
        if (active) { return; }
        List<UserSession> sessions = await db.UserSessions.Include(x => x.ClientSessions)
            .Where(x => x.UserId == user.Id && x.Status == SessionStatus.Active).ToListAsync(ct);
        foreach (UserSession session in sessions)
        {
            if (session.Revoke(clock).IsFailure) { throw new ProvisioningFailure(409, "Retry after session state changes."); }
        }
    }
}
