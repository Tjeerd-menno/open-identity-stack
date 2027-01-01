using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenIdentityStack.Admin.Client;

namespace OpenIdentityStack.Configuration.Cli;

internal sealed record Observation(Guid Id, long? Revision);
internal sealed record Snapshot(Manifest Manifest, Dictionary<string, Observation> Observed, HashSet<string> Excluded)
{
    // These constraints affect planning, but must never become portable manifest entries.
    internal HashSet<(string Scope, string Namespace)> GrantDependencies { get; init; } = [];
    internal HashSet<string> ExcludedAudiences { get; init; } = new(StringComparer.Ordinal);
}

internal sealed record PermissionImpact(string Permission, string[] DelegatedCeilings, int? ChangedPrincipals, int? RetainedPrincipals);
internal sealed record Step(string Key, string Action, string? Reason, long? ExpectedRevision,
    string? IdentityDigest, object? Before, object After, string[] Added, string[] Removed, bool ReducesAccess)
{
    public PermissionImpact[] Impact { get; init; } = [];
}

internal sealed record Plan(string ApiVersion, string Issuer, string ManifestDigest, Guid? OwnerGroup,
    Step[] Steps, string[] Unmanaged);

internal static class Planning
{
    internal static async Task<Plan> ReviewAsync(AdminClient api, string issuer, Manifest desired,
        Snapshot live, Guid? ownerGroup, CancellationToken token)
    {
        Plan plan = Review(issuer, desired, live, ownerGroup);
        foreach ((int index, Step step) in plan.Steps.Index())
        {
            if (step.After is not BusinessRole || step.Action != "update") { continue; }
            var impact = new List<PermissionImpact>();
            foreach (string key in step.Added.Concat(step.Removed))
            {
                string[] ceilings = live.Manifest.Grants.Concat(desired.Grants)
                    .Where(g => g.DelegatedPermissions.Contains(key)).Select(g => $"{g.ClientId}/{g.Scope}")
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                AdminResult<RoleImpact> result = await api.GetRoleImpactAsync(live.Observed[step.Key].Id, key, step.Added.Contains(key), token);
                RoleImpact? evidence = result.Value is { Notice: null } ? result.Value : null;
                impact.Add(new(key, ceilings, evidence?.TotalCount, evidence?.RetainedCount));
            }
            plan.Steps[index] = step with { Impact = impact.ToArray() };
        }
        return plan;
    }

    internal static Plan Review(string issuer, Manifest desired, Snapshot live, Guid? ownerGroup)
    {
        var current = Entries(live.Manifest).ToDictionary();
        var steps = new List<Step>();
        foreach ((string key, object after) in Entries(desired))
        {
            current.Remove(key, out object? before);
            live.Observed.TryGetValue(key, out Observation? observation);
            (string action, string? reason) = Classify(live, key, before, after);
            string[] oldAccess = Access(before);
            string[] newAccess = Access(after);
            string[] removed = oldAccess.Except(newAccess, StringComparer.Ordinal).ToArray();
            bool reduces = removed.Length != 0 || action == "revoke"
                || (before is Resource { Enabled: true } && after is Resource { Enabled: false });
            steps.Add(new(key, action, reason, observation?.Revision,
                observation is null ? null : Digest(observation.Id.ToString("N")), before, after,
                newAccess.Except(oldAccess, StringComparer.Ordinal).ToArray(), removed, reduces));
        }
        return new(Manifest.Version, issuer, Digest(Document.Json(desired)), ownerGroup, steps.ToArray(),
            current.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static (string Action, string? Reason) Classify(Snapshot live, string key, object? before, object after)
    {
        if (live.Excluded.Contains(key))
        {
            return ("protected", "Reserved, administrative, inactive or unsupported object. Review it in administration.");
        }
        if (after is Resource target && (live.ExcludedAudiences.Contains(target.Audience)
            || live.Manifest.Resources.Any(r => r.Audience == target.Audience && r.Scope != target.Scope)))
        {
            return ("conflict", "Audience is bound to another scope.");
        }
        if (after is Resource updated && before is Resource original
            && original.PermissionNamespaces.Except(updated.PermissionNamespaces, StringComparer.Ordinal).Any(ns =>
                live.GrantDependencies.Contains((updated.Scope, ns)) || live.GrantDependencies.Contains((updated.Scope, "*"))))
        {
            return ("conflict", "A grant still references the namespace. Review those ceilings in a separate plan first.");
        }
        if (after is Grant { Revoke: true }) { return (before is null ? "unchanged" : "revoke", null); }
        if (before is null && after is GroupDefinition or ProviderMetadata)
        { return ("conflict", "Create the local group or provider with this exact name before deploying metadata."); }
        if (before is null) { return ("create", null); }
        if (Document.Json(before) == Document.Json(after)) { return ("unchanged", null); }

        return (before, after) switch
        {
            (Resource a, Resource b) when a.Audience != b.Audience => ("conflict", "Audience is immutable."),
            (Client a, Client b) when a.Profile != b.Profile || a.ClientType != b.ClientType => ("conflict", "Client profile is immutable."),
            (Client, Client) or (BusinessRole, BusinessRole) or (GroupDefinition, GroupDefinition) or (ProviderMetadata, ProviderMetadata)
                when live.Observed.GetValueOrDefault(key)?.Revision is not null => ("update", null),
            (Resource, Resource) or (Grant, Grant) => ("update", null),
            (Catalog, Catalog) => ("protected", "Review permission changes and assignment impact in the registry before replanning."),
            _ => ("conflict", "No conditional update in the 1.x API. Review and update this object separately.")
        };
    }

    private static string[] Access(object? entry) => entry switch
    {
        Grant g => g.DelegatedPermissions.Select(p => "delegated " + p)
            .Concat(g.ApplicationPermissions.Select(p => "application " + p)).ToArray(),
        Resource r => r.PermissionNamespaces,
        BusinessRole r => r.Permissions,
        Catalog c => c.Permissions.Select(p => p.Key).ToArray(),
        Client c => c.AllowedScopes.Concat(c.AllowedGrantTypes.Select(t => "grant type " + t)).ToArray(),
        _ => []
    };

    private static IEnumerable<KeyValuePair<string, object>> Entries(Manifest manifest)
    {
        foreach (Catalog c in manifest.Namespaces) { yield return new($"namespace/{c.Id}", c); }
        foreach (Resource r in manifest.Resources) { yield return new($"resource/{r.Scope}", r); }
        foreach (BusinessRole r in manifest.Roles) { yield return new($"role/{r.Name}", r); }
        foreach (GroupDefinition g in manifest.Groups ?? []) { yield return new($"group/{g.Name}", g); }
        foreach (ProviderMetadata p in manifest.Providers ?? []) { yield return new($"provider/{p.Name}", p); }
        foreach (Client a in manifest.Applications) { yield return new($"application/{a.ClientId}", a); }
        foreach (Grant g in manifest.Grants) { yield return new($"grant/{g.ClientId}/{g.Scope}", g); }
    }

    internal static void Display(Plan plan, TextWriter output, bool differencesOnly)
    {
        foreach (Step step in plan.Steps.Where(s => !differencesOnly || s.Action != "unchanged"))
        {
            output.WriteLine($"{step.Action} {step.Key}{(step.ReducesAccess ? " [access reduction]" : "")} {step.Reason}".TrimEnd());
            if (step.Before is not null && step.After is not Grant && step.Action != "unchanged")
            {
                var old = JsonElement.Parse(Document.Json(step.Before));
                foreach (JsonProperty property in JsonElement.Parse(Document.Json(step.After)).EnumerateObject())
                {
                    JsonElement previous = old.GetProperty(property.Name);
                    if (!JsonElement.DeepEquals(previous, property.Value))
                    {
                        output.WriteLine($"  {property.Name} {previous.GetRawText()} -> {property.Value.GetRawText()}");
                    }
                }
            }
            foreach (string value in step.Added) { output.WriteLine($"  + {value}"); }
            foreach (string value in step.Removed) { output.WriteLine($"  - {value}"); }
            foreach (PermissionImpact impact in step.Impact)
            {
                string ceilings = impact.DelegatedCeilings.Length == 0 ? "none observed" : string.Join(", ", impact.DelegatedCeilings);
                static string Count(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
                string retained = step.Removed.Contains(impact.Permission) ? $", retained {Count(impact.RetainedPrincipals)}" : "";
                output.WriteLine($"  {impact.Permission} · changed principals {Count(impact.ChangedPrincipals)}{retained} · delegated ceilings {ceilings}");
            }
        }
        foreach (string key in plan.Unmanaged) { output.WriteLine($"unmanaged {key}"); }
        if (plan.Steps.All(s => s.Action == "unchanged")) { output.WriteLine("No managed differences."); }
    }
}
