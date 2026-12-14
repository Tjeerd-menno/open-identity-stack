using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Api endpoints fetch remote permission manifests through IRemotePermissionManifestFetcher, which enforces
/// HTTPS, the destination policy, a deadline, the size limit, no redirects and the content type.
/// A raw HttpClient in Api skips those checks.
/// </summary>
public sealed class ManifestFetchBoundaryTests
{
    private static readonly Regex RawHttpClient = new(
        @"\bIHttpClientFactory\b|\bnew\s+HttpClient\s*\(|\bHttpClient\s+(?=[A-Za-z_])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [Fact]
    public void Api_DoesNotUseRawHttpClients()
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, "src", "OpenIdentityStack.Api"), "*.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string source = SourceText.StripComments(File.ReadAllText(file));
            foreach (Match match in RawHttpClient.Matches(source))
            {
                violations.Add(
                    $"{SourceText.Relative(repoRoot, file)}:{SourceText.LineAt(source, match.Index)}: '{match.Value.Trim()}' bypasses the manifest fetch guards. Inject IRemotePermissionManifestFetcher instead.");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }
}
