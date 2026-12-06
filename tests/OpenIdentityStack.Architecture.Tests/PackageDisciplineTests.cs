using System.Text.Json;
using System.Xml.Linq;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Enforces package discipline rules in executable form instead of prose:
/// - Disallowed NuGet packages (Newtonsoft.Json, Swashbuckle, AutoMapper, MediatR).
/// - Central Package Management (Directory.Packages.props owns versions; no Version on PackageReference).
/// - Contract tests do not pull in Aspire, AppHost, or EF Core/database providers.
/// - Management Web pins vitest and @vitest/coverage-v8 to the exact same version.
/// </summary>
public sealed class PackageDisciplineTests
{
    private static readonly (string Prefix, string Replacement)[] DisallowedPackages =
    [
        ("Newtonsoft.Json", "System.Text.Json"),
        ("Swashbuckle", "Microsoft.AspNetCore.OpenApi and Scalar.AspNetCore"),
        ("AutoMapper", "explicit DTO mapping"),
        ("MediatR", "direct use-case and query-handler injection"),
    ];

    private static readonly string[] DisallowedContractTestDependencies =
    [
        "Aspire.",
        "OpenIdentityStack.AppHost",
        "Microsoft.EntityFrameworkCore",
        "Npgsql",
    ];

    [Fact]
    public void DisallowedPackages_AreNotReferenced()
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();

        string packagesProps = Path.Combine(repoRoot, "Directory.Packages.props");
        CheckXmlPackages(repoRoot, packagesProps, "PackageVersion", violations);

        foreach (string csproj in Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, csproj))
            {
                continue;
            }

            CheckXmlPackages(repoRoot, csproj, "PackageReference", violations);
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(
            "Disallowed packages must not be introduced without an explicit, documented exception."
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Projects_UseCentralPackageManagement()
    {
        string repoRoot = RepositoryFiles.Root;
        var props = XDocument.Load(Path.Combine(repoRoot, "Directory.Packages.props"));
        bool cpmEnabled = props
            .Descendants("ManagePackageVersionsCentrally")
            .Any(element => string.Equals(element.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase));
        cpmEnabled.ShouldBeTrue("Directory.Packages.props must enable ManagePackageVersionsCentrally.");

        var violations = new List<string>();
        foreach (string csproj in Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, csproj))
            {
                continue;
            }

            var doc = XDocument.Load(csproj);
            string relative = SourceText.Relative(repoRoot, csproj);
            foreach (XElement reference in doc.Descendants("PackageReference"))
            {
                if (reference.Attribute("Version") is not null || reference.Element("Version") is not null)
                {
                    string include = reference.Attribute("Include")?.Value ?? "(unknown)";
                    violations.Add($"{relative}: PackageReference '{include}' specifies a Version. Move the version to Directory.Packages.props.");
                }
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(
            "All NuGet package versions must be managed centrally in Directory.Packages.props."
            + Environment.NewLine
            + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ContractTests_DoNotDependOnRuntimeHostingOrDatabase()
    {
        string repoRoot = RepositoryFiles.Root;
        string csproj = Path.Combine(
            repoRoot,
            "tests",
            "OpenIdentityStack.Contract.Tests",
            "OpenIdentityStack.Contract.Tests.csproj");
        var doc = XDocument.Load(csproj);
        var violations = new List<string>();

        foreach (XElement element in doc.Descendants("PackageReference").Concat(doc.Descendants("ProjectReference")))
        {
            string include = element.Attribute("Include")?.Value ?? string.Empty;
            foreach (string forbidden in DisallowedContractTestDependencies)
            {
                if (include.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(
                        $"OpenIdentityStack.Contract.Tests must stay static/Pact-only and not reference '{include}'.");
                }
            }
        }

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ManagementWeb_PinsVitestAndCoverageToSameVersion()
    {
        string repoRoot = RepositoryFiles.Root;
        string packageJsonPath = Path.Combine(repoRoot, "src", "OpenIdentityStack.ManagementWeb", "package.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath));
        JsonElement devDeps = doc.RootElement.GetProperty("devDependencies");
        string vitestVersion = devDeps.GetProperty("vitest").GetString() ?? string.Empty;
        string coverageVersion = devDeps.GetProperty("@vitest/coverage-v8").GetString() ?? string.Empty;

        vitestVersion.ShouldNotBeNullOrWhiteSpace();
        coverageVersion.ShouldBe(
            vitestVersion,
            "vitest and @vitest/coverage-v8 must stay on the exact same version in ManagementWeb/package.json.");
    }

    private static void CheckXmlPackages(string repoRoot, string path, string elementName, List<string> violations)
    {
        var doc = XDocument.Load(path);
        string relative = SourceText.Relative(repoRoot, path);
        foreach (XElement element in doc.Descendants(elementName))
        {
            string include = element.Attribute("Include")?.Value ?? string.Empty;
            foreach ((string prefix, string replacement) in DisallowedPackages)
            {
                if (include.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add($"{relative}: '{include}' is disallowed. Use {replacement} instead.");
                }
            }
        }
    }
}
