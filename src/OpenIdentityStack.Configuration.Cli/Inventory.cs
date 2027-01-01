using OpenIdentityStack.Admin.Client;

namespace OpenIdentityStack.Configuration.Cli;

internal static class Inventory
{
    internal static async Task<Snapshot> ReadAsync(HttpClient http, CancellationToken token, bool groups = false, bool providers = false)
    {
        var api = new AdminClient(http);
        var observed = new Dictionary<string, Observation>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var catalogs = new List<Catalog>();
        var resources = new List<Resource>();
        var roles = new List<BusinessRole>();
        var applications = new List<Client>();
        var grants = new List<Grant>();
        var dependencies = new HashSet<(string Scope, string Namespace)>();
        var excludedAudiences = new HashSet<string>(StringComparer.Ordinal);
        GroupDefinition[]? definitions = null;
        ProviderMetadata[]? metadata = null;
        if (groups)
        {
            GroupConfiguration[] rows = ReadMetadata(await api.ListGroupConfigurationAsync(token), "groups");
            CheckNames(rows.Select(g => g.Name), "groups");
            var portableGroups = new List<GroupDefinition>();
            foreach (GroupConfiguration row in rows)
            {
                string key = $"group/{row.Name}";
                var candidate = new GroupDefinition(row.Name, row.Description);
                if (row.Protected || !IsPortable(() => Validation.ValidateGroup(candidate)))
                {
                    excluded.Add(key);
                    continue;
                }
                observed.Add(key, new(row.Id, row.Revision));
                portableGroups.Add(candidate);
            }
            definitions = portableGroups.ToArray();
        }
        if (providers)
        {
            ProviderConfiguration[] rows = ReadMetadata(await api.ListProviderConfigurationAsync(token), "providers");
            CheckNames(rows.Select(p => p.Name), "providers");
            var portableProviders = new List<ProviderMetadata>();
            foreach (ProviderConfiguration row in rows)
            {
                string key = $"provider/{row.Name}";
                var candidate = new ProviderMetadata(row.Name, row.DisplayName);
                if (!IsPortable(() => Validation.ValidateProvider(candidate)))
                {
                    excluded.Add(key);
                    continue;
                }
                observed.Add(key, new(row.Id, row.Revision));
                portableProviders.Add(candidate);
            }
            metadata = portableProviders.ToArray();
        }

        foreach (RegisteredApplication row in await PagesAsync("namespaces", api.ListRegistrationsAsync, token))
        {
            RegistrationDetails detail = Read(await api.GetRegistrationAsync(row.Id, token), "namespace details");
            string key = $"namespace/{row.ApplicationIdentifier}";
            if (detail.Id != row.Id || detail.ApplicationIdentifier != row.ApplicationIdentifier)
            {
                throw new ConfigurationException("Namespace changed while reading. Retry.");
            }
            var catalog = new Catalog(row.ApplicationIdentifier, detail.DisplayName, detail.ManifestVersion,
                detail.Permissions.Select(p => new Permission(p.PermissionKey, p.DisplayName)).ToArray());
            if (detail.Status != "Active" || !IsPortable(() => Validation.ValidateCatalog(catalog, key)))
            {
                excluded.Add(key);
                continue;
            }
            observed.Add(key, new(row.Id, detail.ConcurrencyToken));
            catalogs.Add(catalog);
        }

        var portableCatalogs = catalogs.ToDictionary(c => c.Id, StringComparer.Ordinal);
        Dictionary<Guid, ProtectedResource> byId = Read(await api.ListResourcesAsync(token), "resources").ToDictionary(r => r.Id);
        foreach (ProtectedResource resource in byId.Values)
        {
            string key = $"resource/{resource.Scope}";
            var candidate = new Resource(resource.Audience, resource.Scope, resource.DisplayName, resource.PermissionNamespaces, resource.Enabled);
            if (resource.IsAdministrative || !IsPortable(() => Validation.ValidateResource(candidate, key, portableCatalogs)))
            {
                excluded.Add(key);
                excludedAudiences.Add(resource.Audience);
                continue;
            }
            observed.Add(key, new(resource.Id, resource.Revision));
            resources.Add(candidate);
        }

        var permissions = catalogs.SelectMany(c => c.Permissions.Select(p => $"{c.Id}:{p.Key}")).ToHashSet(StringComparer.Ordinal);
        foreach (Role role in await PagesAsync("roles", api.ListRolesIncludingInactiveAsync, token))
        {
            string key = $"role/{role.Name}";
            var candidate = new BusinessRole(role.Name, role.DisplayName, role.Permissions);
            if (role.IsSystemRole || !role.IsActive || role.Name is "super-admin" or "user-admin" or "session-admin" or "audit-viewer" or "application-admin"
                || !IsPortable(() => Validation.ValidateBusinessRole(candidate, key, permissions)))
            {
                excluded.Add(key);
                continue;
            }
            observed.Add(key, new(role.Id, role.Revision));
            roles.Add(candidate);
        }

        var portableResources = resources.ToDictionary(resource => resource.Scope, StringComparer.Ordinal);
        foreach (ApplicationSummary row in await PagesAsync("applications", api.ListApplicationsAsync, token))
        {
            ApplicationDetails app = Read(await api.GetApplicationAsync(row.Id, token), "application details");
            ResourceGrant[] ceilings = Read(await api.ListGrantsAsync(row.Id, token), "grants");
            if (app.Id != row.Id || app.ClientId != row.ClientId || ceilings.Any(g => !byId.ContainsKey(g.ResourceId)))
            {
                throw new ConfigurationException("Application or resource changed while reading. Retry.");
            }
            // Read dependencies before excluding anything from the portable export.
            foreach (ResourceGrant grant in ceilings)
            {
                string scope = byId[grant.ResourceId].Scope;
                foreach (string permission in grant.DelegatedPermissions.Concat(grant.ApplicationPermissions))
                {
                    dependencies.Add((scope, permission.Split(':', 2)[0]));
                }
            }
            string key = $"application/{app.ClientId}";
            var candidate = new Client(app.ClientId, app.DisplayName, app.Profile, app.ClientType, app.AllowedGrantTypes,
                app.AllowedScopes, app.RedirectUris, app.PostLogoutRedirectUris, app.RequirePkce, app.RequireConsent);
            if (app.Status != "Active" || app.RequiresMigrationReview || app.Profile is "Device" or "Custom" || app.AllowedScopes.Contains("ois.admin")
                || ceilings.Any(g => byId[g.ResourceId].IsAdministrative)
                || !IsPortable(() => Validation.ValidateClient(candidate, key, portableResources)))
            {
                excluded.Add(key);
                foreach (ResourceGrant grant in ceilings)
                {
                    excluded.Add($"grant/{app.ClientId}/{byId[grant.ResourceId].Scope}");
                }
                continue;
            }
            observed.Add(key, new(row.Id, app.Revision));
            applications.Add(candidate);
            foreach (ResourceGrant grant in ceilings)
            {
                string scope = byId[grant.ResourceId].Scope;
                string grantKey = $"grant/{app.ClientId}/{scope}";
                var association = new Grant(app.ClientId, scope, grant.DelegatedPermissions, grant.ApplicationPermissions);
                if (!portableResources.TryGetValue(scope, out Resource? resource)
                    || !IsPortable(() => Validation.ValidateGrant(association, grantKey, candidate, resource, permissions)))
                {
                    excluded.Add(grantKey);
                    continue;
                }
                observed.Add(grantKey, new(row.Id, grant.Revision));
                grants.Add(association);
            }
        }

        Manifest manifest = Validation.Normalize(new(Manifest.Version)
        {
            Namespaces = catalogs.ToArray(), Resources = resources.ToArray(), Roles = roles.ToArray(),
            Applications = applications.ToArray(), Grants = grants.ToArray(), Groups = definitions, Providers = metadata
        });
        return new(manifest, observed, excluded) { GrantDependencies = dependencies, ExcludedAudiences = excludedAudiences };
    }

    private static void CheckNames(IEnumerable<string> names, string section)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (names.Any(name => string.IsNullOrWhiteSpace(name) || !seen.Add(name)))
        { throw new ConfigurationException($"Conflict in {section}. Resolve missing or ambiguous names on the issuer before planning."); }
    }

    private static T ReadMetadata<T>(AdminResult<T> result, string section) =>
        result.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed or System.Net.HttpStatusCode.NotImplemented
            ? throw new ConfigurationException($"Issuer does not support conditional {section} configuration. Upgrade the issuer before applying.")
            : Read(result, section);

    // Only portable-format validation failures can exclude individual entries.
    // HTTP errors, inconsistent pages and malformed responses still abort the entire read.
    private static bool IsPortable(Action validate)
    {
        try { validate(); return true; }
        catch (ConfigurationException) { return false; }
    }

    private static async Task<List<T>> PagesAsync<T>(string section,
        Func<int, int, CancellationToken, Task<AdminResult<PagedResult<T>>>> fetch, CancellationToken token)
    {
        const int size = 25;
        var rows = new List<T>();
        int? count = null;
        for (int page = 1; ; page++)
        {
            PagedResult<T> result = Read(await fetch(page, size, token), section);
            count ??= result.TotalCount;
            if (result.Items is null || result.Items.Any(item => item is null) || result.Page != page || result.PageSize != size || result.TotalCount != count
                || result.TotalPages != Math.Ceiling(count.Value / (double)size)
                || result.Items.Length != Math.Min(size, count.Value - rows.Count))
            {
                throw new ConfigurationException($"Incomplete or inconsistent {section} page. Retry.");
            }
            rows.AddRange(result.Items);
            if (rows.Count == count) { return rows; }
        }
    }

    private static T Read<T>(AdminResult<T> result, string section) => result.Problem is null && result.Value is not null
        ? result.Value : throw new ConfigurationException($"Cannot read {section}. HTTP {(int)result.Status}, correlation {Correlation(result.CorrelationId)}.");

    internal static string Correlation(string value) =>
        Guid.TryParse(value, out _) || (value.Length is 32 or 55 && value.All(c => char.IsAsciiHexDigit(c) || c == '-'))
            ? value : "unavailable";
}
