using System.Text.RegularExpressions;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Api and Authentication call use cases and query handlers. Repository ports stay inside Application.
/// </summary>
public sealed class RepositoryBoundaryTests
{
    private static readonly IReadOnlyDictionary<string, string> HandlerToCall = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["IUserRepository"] = "GetUserQueryHandler",
        ["ISessionRepository"] = "GetSessionQueryHandler",
        ["IRoleRepository"] = "GetRoleQueryHandler",
        ["IGroupRepository"] = "GetGroupQueryHandler",
        ["IUpstreamProviderRepository"] = "ListProvidersQueryHandler",
        ["IAuthenticationSettingsRepository"] = "GetAuthenticationSettingsQueryHandler",
        ["IApplicationRepository"] = "GetApplicationQueryHandler",
        ["IApplicationPermissionRegistryRepository"] = "ApplicationPermissionMaintenanceUseCases",
        ["IResourceAccessRepository"] = "ResourcePermissionService",
    };

    private static readonly Regex RepositoryName = new(
        @"\b(?<name>I[A-Z][A-Za-z0-9]*Repository)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex RepositoryDeclaration = new(
        @"^(?<modifiers>(?:public|internal|protected|private|file|partial|new)\s+)*interface\s+(?<name>I[A-Z][A-Za-z0-9]*Repository)\b",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [Fact]
    public void ApplicationRepositories_AreInternal()
    {
        string repoRoot = FindRepositoryRoot();
        string applicationDirectory = Path.Combine(repoRoot, "src", "OpenIdentityStack.Application");
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(applicationDirectory, "*.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string source = File.ReadAllText(file);
            string relativePath = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            foreach (Match match in RepositoryDeclaration.Matches(source))
            {
                string declaration = match.Value;
                if (declaration.Contains("internal", StringComparison.Ordinal))
                {
                    continue;
                }

                string name = match.Groups["name"].Value;
                int line = SourceText.LineAt(source, match.Index);
                violations.Add(
                    $"{relativePath}:{line}: {name} must stay internal to Application. Declare it as 'internal interface {name}'.");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(
            "Repository ports stay internal to Application so Api cannot inject them."
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ApiAndAuthentication_DoNotReferenceRepositoryInterfaces()
    {
        string repoRoot = FindRepositoryRoot();
        string apiDirectory = Path.Combine(repoRoot, "src", "OpenIdentityStack.Api");
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(apiDirectory, "*.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            string relativePath = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            for (int index = 0; index < lines.Length; index++)
            {
                foreach (Match match in RepositoryName.Matches(lines[index]))
                {
                    string repository = match.Groups["name"].Value;
                    string hint = HandlerToCall.TryGetValue(repository, out string? handler)
                        ? $"Call {handler} instead."
                        : "Call the use case or query handler instead.";
                    violations.Add(
                        $"{relativePath}:{index + 1}: references {repository}. {hint}");
                }
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(
            "Api and Authentication must not reference a repository interface. Call the use case or query handler instead."
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenIdentityStack.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find repository root.");
    }
}
