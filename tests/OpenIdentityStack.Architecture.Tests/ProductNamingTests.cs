using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Enforces product naming and repository boundary rules:
/// - Product-facing code uses ApplicationProfile; ApplicationType stays at the OpenIddict boundary only.
/// - Split-repo rule: sample projects (Traceable Isotopes) do not live in the product repository.
/// </summary>
public sealed partial class ProductNamingTests
{
    private static readonly Regex ApplicationTypeToken = ApplicationTypePattern();

    [Fact]
    public void ApplicationType_IsRestrictedToOpenIddictBoundary()
    {
        string repoRoot = RepositoryFiles.Root;
        string[] productRoots =
        [
            Path.Combine(repoRoot, "src", "OpenIdentityStack.Domain"),
            Path.Combine(repoRoot, "src", "OpenIdentityStack.Application"),
            Path.Combine(repoRoot, "src", "OpenIdentityStack.Api"),
            Path.Combine(repoRoot, "src", "OpenIdentityStack.ManagementWeb", "src"),
            Path.Combine(repoRoot, "src", "frontend-packages"),
        ];

        var violations = new List<string>();
        foreach (string root in productRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                if (SourceText.IsUnderSkippedDirectory(repoRoot, file) || !IsSourceFile(file))
                {
                    continue;
                }

                string[] lines = File.ReadAllLines(file);
                string relative = SourceText.Relative(repoRoot, file);
                for (int index = 0; index < lines.Length; index++)
                {
                    if (ApplicationTypeToken.IsMatch(lines[index]))
                    {
                        violations.Add(
                            $"{relative}:{index + 1}: uses ApplicationType. Use ApplicationProfile in product-facing code; ApplicationType stays in OpenIddictApplicationProjection only.");
                    }
                }
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ProductRepository_DoesNotContainSampleProjects()
    {
        string repoRoot = RepositoryFiles.Root;
        Directory.Exists(Path.Combine(repoRoot, "samples")).ShouldBeFalse(
            "Sample projects belong in the separate samples repository, not in this product repository.");

        var offendingProjects = Directory
            .EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !SourceText.IsUnderSkippedDirectory(repoRoot, path))
            .Select(path => SourceText.Relative(repoRoot, path))
            .Where(relative => relative.Contains("Isotope", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToList();

        offendingProjects.ShouldBeEmpty(
            "Traceable Isotopes sample projects belong in the samples repository, not in this product repository."
            + Environment.NewLine
            + string.Join(Environment.NewLine, offendingProjects));
    }

    private static bool IsSourceFile(string path) =>
        Path.GetExtension(path) is ".cs" or ".ts" or ".tsx";

    [GeneratedRegex(@"\bApplicationType\b", RegexOptions.CultureInvariant)]
    private static partial Regex ApplicationTypePattern();
}
