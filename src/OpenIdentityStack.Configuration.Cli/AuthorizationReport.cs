using OpenIdentityStack.Application.Authorization;

namespace OpenIdentityStack.Configuration.Cli;

internal sealed record AssertionResult(string Permission, string Expected, string Actual, string Reason);
internal sealed record CaseResult(string Name, string ClientId, string Scope, string Principal, string[] Roles,
    string[] Permissions, AssertionResult[] Assertions);

internal sealed record AuthorizationReport(CaseResult[] Cases)
{
    public string ApiVersion { get; } = "openidentitystack.io/authorization-results/v1";
    public int Total => Cases.Sum(c => c.Assertions.Length);
    public int Failed => Cases.Sum(c => c.Assertions.Count(a => a.Expected != a.Actual));
    public int Passed => Total - Failed;

    internal static AuthorizationReport Evaluate(Manifest manifest, AuthorizationSuite suite) =>
        new(suite.Cases.Select(test => EvaluateCase(manifest, test)).ToArray());

    private static CaseResult EvaluateCase(Manifest manifest, AuthorizationCase test)
    {
        Client app = manifest.Applications.Single(a => a.ClientId == test.ClientId);
        Resource resource = manifest.Resources.Single(r => r.Scope == test.Scope);
        bool machine = test.Principal == "machine";
        string path = $"Case {test.Name} ({app.ClientId}/{resource.Scope})";
        if (machine ? app.Profile != "MachineToMachine" || !app.AllowedGrantTypes.Contains("client_credentials")
            : !app.AllowedGrantTypes.Contains("authorization_code"))
        {
            throw new ConfigurationException($"{path} incompatible principal and client grant type.");
        }
        if (!resource.Enabled || !app.AllowedScopes.Contains(test.Scope))
        {
            throw new ConfigurationException($"{path} disabled resource or unavailable scope.");
        }
        Grant? grant = manifest.Grants.SingleOrDefault(g => g.ClientId == app.ClientId && g.Scope == resource.Scope);
        if (grant is null || grant.Revoke)
        {
            throw new ConfigurationException($"{path} expected an explicit grant. Use empty lists to assert no permissions.");
        }

        var ceiling = PermissionGrantIndex.Create(machine ? grant.ApplicationPermissions : grant.DelegatedPermissions);
        PermissionGrantIndex? roles = machine ? null : PermissionGrantIndex.Create(
            manifest.Roles.Where(r => test.Roles.Contains(r.Name)).SelectMany(r => r.Permissions));
        var candidates = manifest.Namespaces.Where(c => resource.PermissionNamespaces.Contains(c.Id))
            .SelectMany(c => c.Permissions.Select(p => $"{c.Id}:{p.Key}")).ToHashSet(StringComparer.Ordinal);
        string? Denial(string permission)
        {
            if (!candidates.Contains(permission)) { return "resource namespace mapping"; }
            if (!ceiling.Covers(permission)) { return machine ? "applicationPermissions" : "delegatedPermissions"; }
            if (roles is not null && !roles.Covers(permission)) { return "role permissions"; }
            return null;
        }
        AssertionResult Check(string permission, string expected)
        {
            string? reason = Denial(permission);
            return new(permission, expected, reason is null ? "allow" : "deny",
                reason ?? (machine ? "applicationPermissions" : "role permissions and delegatedPermissions"));
        }
        return new(test.Name, app.ClientId, resource.Scope, test.Principal, test.Roles,
            candidates.Where(p => Denial(p) is null).Order(StringComparer.Ordinal).ToArray(),
            test.Allow.Select(p => Check(p, "allow")).Concat(test.Deny.Select(p => Check(p, "deny"))).ToArray());
    }

    internal int Write(TextWriter output, bool json)
    {
        if (json) { output.WriteLine(Document.Json(this)); }
        else
        {
            foreach (CaseResult test in Cases)
            {
                foreach (AssertionResult assertion in test.Assertions.Where(a => a.Expected != a.Actual))
                {
                    output.WriteLine($"{test.Name} {test.ClientId}/{test.Scope} {assertion.Permission} expected {assertion.Expected}, actual {assertion.Actual} ({assertion.Reason})");
                }
            }
            output.WriteLine($"{Cases.Length} cases, {Total} assertions, {Passed} passed, {Failed} failed.");
        }
        return Failed == 0 ? 0 : 2;
    }
}
