using OpenIdentityStack.Admin.Client;

namespace OpenIdentityStack.Configuration.Cli;

internal sealed record Outcome(string Key, string Status, string? CorrelationId = null, int? HttpStatus = null);

internal static class Deployment
{
    internal static async Task<int> ApplyAsync(AdminClient api, Snapshot live, Plan plan, string reviewed,
        bool confirmReductions, bool json, TextWriter output, CancellationToken token)
    {
        if (Document.Json(plan) != reviewed.TrimEnd('\r', '\n'))
        {
            throw new ConfigurationException("Plan does not match the issuer, manifest, owner, revisions or reviewed actions. Replan.");
        }
        if (plan.Steps.Any(s => s.Action is "conflict" or "protected"))
        {
            throw new ConfigurationException("Blocked plan. Resolve conflicts and complete protected operations through the human approval workflow before replanning.");
        }
        if (!confirmReductions && plan.Steps.Any(s => s.ReducesAccess))
        {
            throw new ConfigurationException("Review the access reductions and pass --confirm-reductions to proceed.");
        }
        if (plan.OwnerGroup is null && plan.Steps.Any(s => s.After is Catalog && s.Action == "create"))
        {
            throw new ConfigurationException("Replan with --owner-group for new permission namespaces.");
        }

        var results = new List<Outcome>();
        bool stopped = false;
        foreach (Step step in plan.Steps)
        {
            if (step.Action == "unchanged") { results.Add(new(step.Key, "skipped")); }
            else if (stopped) { results.Add(new(step.Key, "unattempted")); }
            else
            {
                Outcome outcome;
                try
                {
                    outcome = await WriteAsync(api, live.Observed, step, plan.OwnerGroup, token);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
                    or IOException or InvalidOperationException or ArgumentException)
                {
                    // A lost response cannot establish whether the server committed this operation.
                    outcome = new(step.Key, "unknown");
                }
                stopped = outcome.Status != "completed";
                results.Add(outcome);
            }
        }

        if (json)
        {
            output.WriteLine(Document.Json(new { apiVersion = "openidentitystack.io/deployment/v1", results }));
        }
        else
        {
            foreach (Outcome result in results)
            {
                string status = result.Status switch { "completed" => "applied", "unattempted" => "pending", _ => result.Status };
                output.WriteLine($"{status} {result.Key} {result.HttpStatus} {result.CorrelationId}".TrimEnd());
            }
        }
        return stopped ? 1 : 0;
    }

    private static async Task<Outcome> WriteAsync(AdminClient api, Dictionary<string, Observation> observed, Step step,
        Guid? ownerGroup, CancellationToken token)
    {
        Outcome Record<T>(AdminResult<T> result, Guid? createdId = null)
        {
            bool success = result.Problem is null && result.Value is not null;
            if (success && createdId is Guid id)
            {
                if (id == Guid.Empty) { throw new InvalidOperationException(); }
                observed.Add(step.Key, new(id, null));
            }
            return new(step.Key, success ? "completed" : "failed", Inventory.Correlation(result.CorrelationId), (int)result.Status);
        }

        switch (step.After)
        {
            case Catalog c:
                var manifest = new PermissionManifest(new(c.Id, c.DisplayName, c.Version),
                    c.Permissions.Select(p => new PermissionDefinition(p.Key, p.DisplayName)).ToArray());
                return Record(await api.RegisterPermissionsAsync(new(manifest, ownerGroup!.Value.ToString(), "Group"), token));
            case Resource r:
                var config = new ResourceConfiguration(r.Audience, r.Scope, r.DisplayName, r.PermissionNamespaces, r.Enabled, step.ExpectedRevision);
                if (step.Action == "update")
                {
                    return Record(await api.UpdateResourceAsync(observed[step.Key].Id, config, token));
                }
                AdminResult<ProtectedResource> resource = await api.CreateResourceAsync(config, token);
                return Record(resource, resource.Value?.Id);
            case GroupDefinition g:
                return Record(await api.UpdateGroupDescriptionAsync(observed[step.Key].Id, new(g.Name, g.Description, step.ExpectedRevision!.Value), token));
            case ProviderMetadata p:
                return Record(await api.UpdateProviderLabelAsync(observed[step.Key].Id, new(p.Name, p.DisplayName, step.ExpectedRevision!.Value), token));
            case BusinessRole r:
                if (step.Action == "update")
                {
                    return Record(await api.UpdateRoleAsync(observed[step.Key].Id, new(step.ExpectedRevision!.Value, r.Name, r.DisplayName, r.Permissions), token));
                }
                return Record(await api.CreateRoleAsync(new(r.Name, r.DisplayName, r.Permissions), token));
            case Client c:
                if (step.Action == "update")
                {
                    return Record(await api.UpdateApplicationAsync(observed[step.Key].Id, new(step.ExpectedRevision!.Value,
                        c.ClientId, c.DisplayName, c.Profile, c.ClientType, c.AllowedGrantTypes, c.AllowedScopes,
                        c.RedirectUris, c.PostLogoutRedirectUris, c.RequirePkce, c.RequireConsent), token));
                }
                AdminResult<ApplicationSummary> app = await api.CreateApplicationAsync(new(c.ClientId, c.DisplayName, c.Profile, c.ClientType,
                    c.AllowedGrantTypes, c.AllowedScopes, c.RedirectUris, c.PostLogoutRedirectUris, c.RequirePkce, c.RequireConsent), token);
                return Record(app, app.Value?.Id);
            case Grant g:
                Guid appId = observed[$"application/{g.ClientId}"].Id;
                Guid resourceId = observed[$"resource/{g.Scope}"].Id;
                return g.Revoke
                    ? Record(await api.RevokeGrantAsync(appId, resourceId, step.ExpectedRevision!.Value, token))
                    : Record(await api.ConfigureGrantAsync(appId, resourceId, new(g.DelegatedPermissions, g.ApplicationPermissions, step.ExpectedRevision), token));
            default:
                throw new InvalidOperationException();
        }
    }
}
