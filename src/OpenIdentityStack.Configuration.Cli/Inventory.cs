using OpenIdentityStack.Admin.Client;

namespace OpenIdentityStack.Configuration.Cli;

internal static class Inventory
{
    internal static async Task<Snapshot> ReadAsync(HttpClient http, CancellationToken token)
    {
        var api = new AdminClient(http);
        var observed = new Dictionary<string, Observation>(StringComparer.Ordinal);
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var catalogs = new List<Catalog>();
        var resources = new List<Resource>();
        var roles = new List<BusinessRole>();
        var applications = new List<Client>();
        var grants = new List<Grant>();

        foreach (RegisteredApplication row in await PagesAsync("namespaces", api.ListRegistrationsAsync, token))
        {
            RegistrationDetails detail = Read(await api.GetRegistrationAsync(row.Id, token), "namespace details");
            string key = $"namespace/{row.ApplicationIdentifier}";
            if (detail.Id != row.Id || detail.ApplicationIdentifier != row.ApplicationIdentifier)
            {
                throw new ConfigurationException("Namespace changed while reading. Retry.");
            }
            if (detail.Status != "Active" || row.ApplicationIdentifier == "openidentitystack")
            {
                excluded.Add(key);
                continue;
            }

            observed.Add(key, new(row.Id, detail.ConcurrencyToken));
            catalogs.Add(new(row.ApplicationIdentifier, detail.DisplayName, detail.ManifestVersion,
                detail.Permissions.Select(p => new Permission(p.PermissionKey, p.DisplayName)).ToArray()));
        }

        Dictionary<Guid, ProtectedResource> byId = Read(await api.ListResourcesAsync(token), "resources").ToDictionary(r => r.Id);
        foreach (ProtectedResource resource in byId.Values)
        {
            if (resource.IsAdministrative)
            {
                excluded.Add($"resource/{resource.Scope}");
                continue;
            }
            observed.Add($"resource/{resource.Scope}", new(resource.Id, resource.Revision));
            resources.Add(new(resource.Audience, resource.Scope, resource.DisplayName, resource.PermissionNamespaces, resource.Enabled));
        }

        var permissions = catalogs.SelectMany(c => c.Permissions.Select(p => $"{c.Id}:{p.Key}")).ToHashSet(StringComparer.Ordinal);
        foreach (Role role in await PagesAsync("roles", api.ListRolesAsync, token))
        {
            string key = $"role/{role.Name}";
            if (role.IsSystemRole || !role.IsActive || role.Name is "super-admin" or "user-admin" or "session-admin" or "audit-viewer" or "application-admin"
                || role.Permissions.Any(p => p.Contains('*') || !permissions.Contains(p)))
            {
                excluded.Add(key);
                continue;
            }
            observed.Add(key, new(role.Id, null));
            roles.Add(new(role.Name, role.DisplayName, role.Permissions));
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
            string key = $"application/{app.ClientId}";
            if (app.Status != "Active" || app.RequiresMigrationReview || app.Profile is "Device" or "Custom" || app.AllowedScopes.Contains("ois.admin")
                || ceilings.Any(g => byId[g.ResourceId].IsAdministrative))
            {
                excluded.Add(key);
                continue;
            }
            var candidate = new Client(app.ClientId, app.DisplayName, app.Profile, app.ClientType, app.AllowedGrantTypes,
                app.AllowedScopes, app.RedirectUris, app.PostLogoutRedirectUris, app.RequirePkce, app.RequireConsent);
            try
            {
                Validation.ValidateClient(candidate, key, portableResources);
            }
            catch (ConfigurationException)
            {
                // A server-valid client (for example a native custom URI) may be outside v1.
                // Reserve its key and omit its dependent grants together.
                excluded.Add(key);
                continue;
            }
            observed.Add(key, new(row.Id, null));
            applications.Add(candidate);
            foreach (ResourceGrant grant in ceilings)
            {
                string scope = byId[grant.ResourceId].Scope;
                string grantKey = $"grant/{app.ClientId}/{scope}";
                var association = new Grant(app.ClientId, scope, grant.DelegatedPermissions, grant.ApplicationPermissions);
                try
                {
                    Validation.ValidateGrant(association, grantKey, candidate, portableResources[scope], permissions);
                }
                catch (ConfigurationException)
                {
                    // Preserve existing ceilings outside v1, including terminal wildcards.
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
            Applications = applications.ToArray(), Grants = grants.ToArray()
        });
        return new(manifest, observed, excluded);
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
