using OpenIdentityStack.Application.ApplicationPermissions.Validators;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Domain.Resources;

namespace OpenIdentityStack.Configuration.Cli;

internal static class Validation
{
    internal static Manifest Normalize(Manifest model, bool forTests = false)
    {
        Check(model.ApiVersion == Manifest.Version, "$.apiVersion", "unsupported version.");
        Index(model.Groups ?? [], g => g.Name.ToUpperInvariant(), "$.groups");
        Index(model.Providers ?? [], p => p.Name.ToUpperInvariant(), "$.providers");
        foreach (GroupDefinition group in model.Groups ?? [])
        {
            ValidateGroup(group);
        }
        foreach (ProviderMetadata provider in model.Providers ?? [])
        {
            ValidateProvider(provider);
        }
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, Catalog> catalogs = Index(model.Namespaces, c => c.Id, "$.namespaces");
        foreach ((int i, Catalog catalog) in model.Namespaces.Index())
        {
            ValidateCatalog(catalog, $"$.namespaces[{i}]");
            foreach (Permission permission in catalog.Permissions)
            {
                permissions.Add($"{catalog.Id}:{permission.Key}");
                // Only offline simulations may model a terminal wildcard over a known catalog resource.
                if (forTests) { permissions.Add($"{catalog.Id}:{permission.Key.Split(':')[0]}:*"); }
            }
        }

        Dictionary<string, Resource> resources = Index(model.Resources, r => r.Scope, "$.resources");
        Index(model.Resources, r => r.Audience, "$.resources");
        foreach ((int i, Resource resource) in model.Resources.Index())
        {
            ValidateResource(resource, $"$.resources[{i}]", catalogs);
        }

        Index(model.Roles, r => r.Name, "$.roles");
        foreach ((int i, BusinessRole role) in model.Roles.Index())
        {
            ValidateBusinessRole(role, $"$.roles[{i}]", permissions);
        }

        Dictionary<string, Client> clients = Index(model.Applications, a => a.ClientId, "$.applications");
        foreach ((int i, Client app) in model.Applications.Index())
        {
            ValidateClient(app, $"$.applications[{i}]", resources);
        }

        Index(model.Grants, g => $"{g.ClientId}/{g.Scope}", "$.grants");
        foreach ((int i, Grant grant) in model.Grants.Index())
        {
            string path = $"$.grants[{i}]";
            Check(clients.TryGetValue(grant.ClientId, out Client? client), path + ".clientId", "unknown application.");
            Check(resources.TryGetValue(grant.Scope, out Resource? resource), path + ".scope", "unknown resource.");
            ValidateGrant(grant, path, client!, resource!, permissions);
        }

        return model with
        {
            Groups = model.Groups?.OrderBy(g => g.Name, StringComparer.Ordinal).ToArray(),
            Providers = model.Providers?.OrderBy(p => p.Name, StringComparer.Ordinal).ToArray(),
            Namespaces = model.Namespaces.OrderBy(c => c.Id, StringComparer.Ordinal).ToArray(),
            Resources = model.Resources.OrderBy(r => r.Scope, StringComparer.Ordinal).ToArray(),
            Roles = model.Roles.OrderBy(r => r.Name, StringComparer.Ordinal).ToArray(),
            Applications = model.Applications.OrderBy(a => a.ClientId, StringComparer.Ordinal).ToArray(),
            Grants = model.Grants.OrderBy(g => g.ClientId, StringComparer.Ordinal).ThenBy(g => g.Scope, StringComparer.Ordinal).ToArray()
        };
    }

    internal static void ValidateGroup(GroupDefinition group)
    {
        Label(group.Name, "$.groups.name", 128);
        Check(!group.Name.Contains('/') && group.Description.Length <= 512 && group.Description.Trim() == group.Description &&
            !group.Description.Any(char.IsControl), "$.groups", "invalid name or description.");
    }

    internal static void ValidateProvider(ProviderMetadata provider)
    {
        Check(Identifier(provider.Name) && provider.Name.Length <= 100, "$.providers.name", "invalid provider key.");
        Label(provider.DisplayName, "$.providers", 256);
    }

    internal static void ValidateCatalog(Catalog catalog, string path)
    {
        Label(catalog.DisplayName, path, 120);
        Check(catalog.Id != ProtectedResource.PlatformNamespace, path + ".id", "reserved namespace.");
        Index(catalog.Permissions, p => p.Key, path + ".permissions");
        foreach ((int j, Permission permission) in catalog.Permissions.Index())
        {
            string entry = $"{path}.permissions[{j}]";
            Label(permission.DisplayName, entry, 120);
            Check(!permission.Key.Any(char.IsControl), entry + ".key", "invalid permission.");
        }

        Array.Sort(catalog.Permissions, (left, right) => string.CompareOrdinal(left.Key, right.Key));
        var manifest = new PermissionManifestDocument("1.0.0", new(catalog.Id, catalog.DisplayName, null, catalog.Version),
            catalog.Permissions.Select(p => new PermissionManifestPermissionDeclaration(p.Key, p.DisplayName, null, null)).ToArray());
        SharedKernel.Result result = ApplicationPermissionManifestValidator.Validate(manifest, null);
        if (result.IsFailure)
        {
            string field = result.Error == ApplicationPermissionManifestValidator.ApplicationIdInvalid ? ".id"
                : result.Error == ApplicationPermissionManifestValidator.ApplicationVersionInvalid ? ".version" : ".permissions";
            throw new ConfigurationException($"{path}{field} {result.Error.Description}");
        }
        Check(catalog.Version.Length <= 255 && !catalog.Id.Any(char.IsControl) && !catalog.Version.Any(char.IsControl), path, "invalid identifier or version.");
    }

    internal static void ValidateResource(Resource resource, string path, Dictionary<string, Catalog> catalogs)
    {
        Label(resource.DisplayName, path, 200);
        Set(resource.PermissionNamespaces, path + ".permissionNamespaces", catalogs.ContainsKey);
        Check(ProtectedResource.Create(resource.Audience, resource.Scope, resource.DisplayName, resource.PermissionNamespaces).IsSuccess
            && !resource.Audience.Contains('?') && !resource.Audience.Contains('@') && !resource.Audience.Any(char.IsWhiteSpace), path, "invalid or administrative resource.");
    }

    internal static void ValidateBusinessRole(BusinessRole role, string path, HashSet<string> permissions)
    {
        Label(role.DisplayName, path, 100);
        Check(Identifier(role.Name) && role.Name.Length <= 100 && !role.Name.Any(char.IsAsciiLetterUpper),
            path + ".name", "expected a lowercase role name of at most 100 characters.");
        Set(role.Permissions, path + ".permissions", permissions.Contains);
    }

    internal static void ValidateGrant(Grant grant, string path, Client client, Resource resource, HashSet<string> permissions)
    {
        Check(grant.Revoke || client.AllowedScopes.Contains(grant.Scope), path + ".scope", "scope absent from client.");
        bool Allowed(string key) => permissions.Contains(key) && resource.PermissionNamespaces.Contains(key.Split(':')[0]);
        Set(grant.DelegatedPermissions, path + ".delegatedPermissions", Allowed);
        Set(grant.ApplicationPermissions, path + ".applicationPermissions", Allowed);
        Check(grant.DelegatedPermissions.Length <= 500 && grant.ApplicationPermissions.Length <= 500, path, "ceiling exceeds 500.");
        Check(!grant.Revoke || (grant.DelegatedPermissions.Length == 0 && grant.ApplicationPermissions.Length == 0),
            path + ".revoke", "revocation requires empty ceilings.");
    }

    internal static void ValidateClient(Client app, string path, Dictionary<string, Resource> resources)
    {
        Check(Identifier(app.ClientId), path + ".clientId", "invalid client ID.");
        Label(app.DisplayName, path, 255);
        Check(Enum.TryParse(app.Profile, out ApplicationProfile profile) && Enum.IsDefined(profile)
            && profile.ToString() == app.Profile && ApplicationProfilePolicyCatalog.GetPolicy(profile).IsSelectable,
            path + ".profile", "unsupported application profile.");
        ApplicationProfilePolicy policy = ApplicationProfilePolicyCatalog.GetPolicy(profile);
        Check(app.ClientType == policy.DefaultClientProfile.ToString(), path + ".clientType", "incompatible client type.");
        Set(app.AllowedGrantTypes, path + ".allowedGrantTypes", value => policy.AllowedGrantTypes.Contains(value) && !value.Any(char.IsAsciiLetterUpper));
        Check(policy.DefaultGrantTypes.All(app.AllowedGrantTypes.Contains), path + ".allowedGrantTypes", "required grant missing.");
        Set(app.AllowedScopes, path + ".allowedScopes", s => ProtectedResource.IsProtocolScope(s) || resources.ContainsKey(s));
        Set(app.RedirectUris, path + ".redirectUris", Redirect);
        Set(app.PostLogoutRedirectUris, path + ".postLogoutRedirectUris", Redirect);
        Check((app.RedirectUris.Length > 0) == policy.RequiresRedirectUris, path + ".redirectUris", "incompatible redirects.");
        Check(policy.RequiresRedirectUris || app.PostLogoutRedirectUris.Length == 0, path + ".postLogoutRedirectUris", "redirects unavailable.");
        Check(app.RequirePkce ? policy.Options[ApplicationOptionKey.Pkce] != ApplicationOptionAvailability.Hidden : !policy.RequirePkce,
            path + ".requirePkce", "incompatible PKCE policy.");
        Check(!app.RequireConsent || policy.Options[ApplicationOptionKey.Consent] != ApplicationOptionAvailability.Hidden,
            path + ".requireConsent", "incompatible consent policy.");
    }

    internal static bool Identifier(string text) => text.Length is > 0 and <= 255
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':');

    private static bool Redirect(string text) => text.Length <= 2048 && Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback))
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && !text.Any(char.IsWhiteSpace);

    private static void Label(string value, string path, int max) =>
        Check(value.Length > 0 && value.Length <= max && value.Trim() == value && !value.Any(char.IsControl),
            path + ".displayName", "invalid display name.");

    private static Dictionary<string, T> Index<T>(T[] items, Func<T, string> key, string path) where T : class
    {
        var index = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach ((int i, T item) in items.Index())
        {
            Check(item is not null && index.TryAdd(key(item), item), $"{path}[{i}]", "duplicate or null entry.");
        }
        return index;
    }

    internal static void Set(string[] values, string path, Func<string, bool> allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((int i, string value) in values.Index())
        {
            Check(value is not null && seen.Add(value) && allowed(value), $"{path}[{i}]", "invalid, duplicate or unresolved value.");
        }
        Array.Sort(values, StringComparer.Ordinal);
    }

    internal static void Check(bool success, string path, string message)
    {
        if (!success) { throw new ConfigurationException($"{path} {message}"); }
    }
}
