using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Relative Markdown links resolve to a file in the repository, and links in docs/ stay inside docs/ because
/// MkDocs publishes only that folder. The docs site is built with --strict only when a release tag is pushed,
/// so #704 (docs/reference linking ../../scripts/) and #713 (README linking docs/GHCR-PUBLISHING.md after the
/// file moved to docs/reference) each needed a follow-up PR.
/// </summary>
public sealed partial class MarkdownLinkTests
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.Ordinal)
    {
        ".git", "bin", "obj", "node_modules", "dist", "site",
    };

    [Fact]
    public void RelativeMarkdownLinks_ResolveInsideThePublishedTree()
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();
        foreach (string file in EnumerateMarkdownFiles(repoRoot))
        {
            string relativeFile = SourceText.Relative(repoRoot, file);
            violations.AddRange(FindBrokenLinks(relativeFile, File.ReadAllText(file), path => File.Exists(path) || Directory.Exists(path), repoRoot));
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void LinkCheck_RejectsTheHistoricalBrokenLinks()
    {
        Func<string, bool> exists = path => path.Replace('\\', '/').EndsWith("docs/reference/GHCR-PUBLISHING.md", StringComparison.Ordinal)
            || path.Replace('\\', '/').EndsWith("/scripts", StringComparison.Ordinal);

        FindBrokenLinks("README.md", "See [GHCR publishing](docs/GHCR-PUBLISHING.md) for image names.", exists, "/repo")
            .ShouldHaveSingleItem().ShouldContain("does not exist");
        FindBrokenLinks("README.md", "See [GHCR publishing](docs/reference/GHCR-PUBLISHING.md) for image names.", exists, "/repo")
            .ShouldBeEmpty();
        FindBrokenLinks("docs/reference/CODE_COVERAGE_SUMMARY.md", "- [Scripts](../../scripts/)", exists, "/repo")
            .ShouldHaveSingleItem().ShouldContain("outside docs/");
        FindBrokenLinks("docs/reference/CODE_COVERAGE_SUMMARY.md", "- [Scripts](https://github.com/o/r/tree/main/scripts) [top](#top)", exists, "/repo")
            .ShouldBeEmpty();
    }

    private static IEnumerable<string> FindBrokenLinks(string relativeFile, string markdown, Func<string, bool> exists, string repoRoot)
    {
        string withoutCode = InlineCode().Replace(FencedCode().Replace(markdown, string.Empty), string.Empty);
        string fileDirectory = Path.GetDirectoryName(relativeFile.Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty;
        bool published = relativeFile.StartsWith("docs/", StringComparison.Ordinal);
        foreach (Match match in MarkdownLink().Matches(withoutCode))
        {
            string target = match.Groups["target"].Value;
            if (target.StartsWith('#') || UriScheme().IsMatch(target))
            {
                continue;
            }

            string path = Uri.UnescapeDataString(target.Split('#', '?')[0]);
            string resolved = Path.GetRelativePath(repoRoot, Path.GetFullPath(Path.Combine(repoRoot, fileDirectory, path))).Replace('\\', '/').TrimEnd('/');
            if (resolved.StartsWith("..", StringComparison.Ordinal) || !exists(Path.Combine(repoRoot, resolved)))
            {
                yield return $"{relativeFile}: link ({target}) points at {resolved}, which does not exist. Fix the path relative to {relativeFile}.";
            }
            else if (published && !resolved.StartsWith("docs/", StringComparison.Ordinal))
            {
                yield return $"{relativeFile}: link ({target}) points at {resolved}, outside docs/, which MkDocs does not publish. Link the file on GitHub with an absolute https://github.com/Tjeerd-menno/open-identity-stack/blob/main/... URL.";
            }
        }
    }

    private static IEnumerable<string> EnumerateMarkdownFiles(string directory)
    {
        foreach (string file in Directory.EnumerateFiles(directory, "*.md"))
        {
            yield return file;
        }

        foreach (string subdirectory in Directory.EnumerateDirectories(directory))
        {
            if (SkippedDirectories.Contains(Path.GetFileName(subdirectory)))
            {
                continue;
            }

            foreach (string file in EnumerateMarkdownFiles(subdirectory))
            {
                yield return file;
            }
        }
    }

    [GeneratedRegex(@"\[[^\]]*\]\((?<target>[^)\s]+)(?:\s+""[^""]*"")?\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"^\s*```.*?^\s*```", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex FencedCode();

    [GeneratedRegex(@"`[^`\n]*`")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*:")]
    private static partial Regex UriScheme();
}
