using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Tests find repository files through tests/TestSeedHelpers/RepositoryFiles.cs. Hand-written walks up
/// from AppContext.BaseDirectory had been copied into 25 test files in seven different shapes.
/// </summary>
public sealed class RepositoryFilesTests
{
    private const string SharedHelper = "tests/TestSeedHelpers/RepositoryFiles.cs";

    private static readonly Regex RootWalk = new(
        @"AppContext\.BaseDirectory|""OpenIdentityStack\.slnx""",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [Fact]
    public void Tests_FindRepositoryFilesThroughTheSharedHelper()
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, "tests"), "*.cs", SearchOption.AllDirectories))
        {
            string relativePath = SourceText.Relative(repoRoot, file);
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file) || relativePath == SharedHelper)
            {
                continue;
            }

            string source = SourceText.StripComments(File.ReadAllText(file));
            foreach (Match match in RootWalk.Matches(source))
            {
                violations.Add(
                    $"{relativePath}:{SourceText.LineAt(source, match.Index)}: locates the repository by hand. Use RepositoryFiles.Root, RepositoryFiles.PathTo(...) or RepositoryFiles.ReadAllText(...) from {SharedHelper}.");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }
}
