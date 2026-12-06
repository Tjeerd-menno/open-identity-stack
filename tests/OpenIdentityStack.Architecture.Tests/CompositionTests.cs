using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Enforces single-registration composition rules:
/// - Exactly one AppHost project exists at src/OpenIdentityStack.AppHost/OpenIdentityStack.AppHost.csproj.
/// - Infrastructure does not call AddApplication() (each process entry point registers Application once).
/// </summary>
public sealed class CompositionTests
{
    [Fact]
    public void Solution_HasASingleAppHostProject()
    {
        string repoRoot = RepositoryFiles.Root;
        var appHostProjects = Directory
            .EnumerateFiles(repoRoot, "*AppHost*.csproj", SearchOption.AllDirectories)
            .Where(path => !SourceText.IsUnderSkippedDirectory(repoRoot, path))
            .Select(path => SourceText.Relative(repoRoot, path))
            .Order(StringComparer.Ordinal)
            .ToList();

        appHostProjects.ShouldBe(
            ["src/OpenIdentityStack.AppHost/OpenIdentityStack.AppHost.csproj"],
            "The repository must contain exactly one AppHost project under src/OpenIdentityStack.AppHost.");
    }

    [Fact]
    public void Infrastructure_DoesNotRegisterApplicationServices()
    {
        string repoRoot = RepositoryFiles.Root;
        string infrastructureDir = Path.Combine(repoRoot, "src", "OpenIdentityStack.Infrastructure");
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(infrastructureDir, "*.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            string relative = SourceText.Relative(repoRoot, file);
            for (int index = 0; index < lines.Length; index++)
            {
                if (lines[index].Contains(".AddApplication(", StringComparison.Ordinal))
                {
                    violations.Add(
                        $"{relative}:{index + 1}: Infrastructure must not call AddApplication(). Register Application once in each entry point (Api / DbMigrator).");
                }
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }
}
