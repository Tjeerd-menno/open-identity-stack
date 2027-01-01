namespace OpenIdentityStack.Configuration.Cli;

internal sealed record AuthorizationCase(string Name, string ClientId, string Scope, string Principal,
    string[] Roles, string[] Allow, string[] Deny);

internal sealed record AuthorizationSuite(string ApiVersion, AuthorizationCase[] Cases)
{
    internal const string Version = "openidentitystack.io/authorization-tests/v1";

    internal static AuthorizationSuite Parse(string input, bool yaml, Manifest manifest)
    {
        AuthorizationSuite suite = Document.ParseDocument<AuthorizationSuite>(input, yaml);
        Validation.Check(suite.ApiVersion == Version, "$.apiVersion", "unsupported authorization test version.");
        Validation.Check(suite.Cases.Length > 0, "$.cases", "expected at least one test case.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var permissions = manifest.Namespaces
            .SelectMany(c => c.Permissions.Select(p => $"{c.Id}:{p.Key}")).ToHashSet(StringComparer.Ordinal);
        foreach ((int i, AuthorizationCase test) in suite.Cases.Index())
        {
            string path = $"$.cases[{i}]";
            if (test is null) { throw new ConfigurationException($"{path} expected a case."); }
            Validation.Check(Validation.Identifier(test.Name) && names.Add(test.Name), path + ".name", "invalid or duplicate name.");
            Validation.Check(manifest.Applications.Any(a => a.ClientId == test.ClientId), path + ".clientId", "unknown application.");
            Validation.Check(manifest.Resources.Any(r => r.Scope == test.Scope), path + ".scope", "unknown resource.");
            Validation.Check(test.Principal is "delegated" or "machine", path + ".principal", "expected delegated or machine.");
            Validation.Check((test.Principal == "delegated") == (test.Roles.Length > 0), path + ".roles",
                "delegated cases require roles and machine cases require an empty list.");
            Validation.Set(test.Roles, path + ".roles", name => manifest.Roles.Any(role => role.Name == name));
            Validation.Set(test.Allow, path + ".allow", permissions.Contains);
            Validation.Set(test.Deny, path + ".deny", permissions.Contains);
            Validation.Check(test.Allow.Length + test.Deny.Length > 0, path + ".allow", "supply at least one allow or deny assertion.");
            Validation.Check(!test.Allow.Intersect(test.Deny, StringComparer.Ordinal).Any(), path + ".deny", "permission is also allowed.");
        }
        Array.Sort(suite.Cases, (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return suite;
    }
}
