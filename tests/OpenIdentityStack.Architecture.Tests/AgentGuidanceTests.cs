using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Agent-facing files name only things that exist. #671 deleted .codex/hooks.json but left the
/// prompt-secrets.ps1 script it ran, and its replacement AGENTS.md cites paths and type names that nothing
/// checked until now.
/// </summary>
public sealed partial class AgentGuidanceTests
{
    private static readonly string[] AgentFiles = ["AGENTS.md"];

    [Fact]
    public void AgentFiles_NameOnlyPathsAndTypesThatExist()
    {
        string repoRoot = RepositoryFiles.Root;
        HashSet<string> codeNames = CodeNames(repoRoot);
        var violations = new List<string>();
        foreach (string agentFile in AgentFiles)
        {
            violations.AddRange(FindStaleReferences(
                agentFile,
                RepositoryFiles.ReadAllText(agentFile),
                path => File.Exists(Path.Combine(repoRoot, path)) || Directory.Exists(Path.Combine(repoRoot, path)),
                codeNames.Contains));
        }

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void StaleReferenceCheck_RejectsMissingPathsAndNames()
    {
        const string StaleLine = "Read `contracts/docs` and `contracts/domain/application` before changing `ApplicationPermissionAuditTests`.";
        Func<string, bool> pathExists = path => path == "contracts/openapi";
        Func<string, bool> typeExists = name => name == "ApplicationPermissionAuditTests";

        FindStaleReferences("AGENTS.md", StaleLine, pathExists, typeExists).Count().ShouldBe(2);
        FindStaleReferences("AGENTS.md", "Read `contracts/openapi`; see `ApplicationPermissionAuditTests`.", pathExists, typeExists).ShouldBeEmpty();
        FindStaleReferences("AGENTS.md", "enforced by `ApplicationPermissionTransaction`", pathExists, typeExists).ShouldHaveSingleItem();
    }

    [Fact]
    public void DeclaredTypeNames_IgnoresCommentsStringsAndUsages()
    {
        const string Source = """
            namespace Sample;
            // CommentedType
            /// <see cref="DocumentedType"/>
            public class RealClass
            {
                private const string Text = "class QuotedType { }";
                private UsedType field;
                private enum NestedEnum { EnumMember }
            }
            public record RealRecord;
            public record struct RealRecordStruct;
            public struct RealStruct;
            public interface IRealInterface;
            public delegate void RealDelegate();
            """;

        DeclaredTypeNames(Source).ShouldBe(
            ["RealClass", "NestedEnum", "RealRecord", "RealRecordStruct", "RealStruct", "IRealInterface", "RealDelegate"],
            ignoreOrder: true);
    }

    [Fact]
    public void CodexHookScripts_AreRunByACodexConfig()
    {
        string repoRoot = RepositoryFiles.Root;
        string codex = Path.Combine(repoRoot, ".codex");
        string hooks = Path.Combine(codex, "hooks");
        if (!Directory.Exists(hooks))
        {
            return;
        }

        string configs = string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(codex).Select(File.ReadAllText));
        var orphans = Directory
            .EnumerateFiles(hooks, "*", SearchOption.AllDirectories)
            .Select(file => SourceText.Relative(repoRoot, file))
            .Where(path => !configs.Contains(path, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        orphans.ShouldBeEmpty(
            "No .codex/hooks.json or .codex/config.toml runs these hook scripts. Delete them or register them."
            + Environment.NewLine
            + string.Join(Environment.NewLine, orphans));
    }

    private static IEnumerable<string> FindStaleReferences(
        string agentFile,
        string text,
        Func<string, bool> pathExists,
        Func<string, bool> typeExists)
    {
        foreach (Match span in CodeSpan().Matches(text))
        {
            string code = span.Groups["code"].Value;
            foreach (Match path in RepositoryPath().Matches(code))
            {
                string relative = path.Value.TrimEnd('/', '.', ';', ',');
                if (!pathExists(relative))
                {
                    yield return $"{agentFile}: `{code}` names {relative}, which does not exist. Fix or delete the reference.";
                }
            }

            if (TypeName().IsMatch(code) && !typeExists(code))
            {
                yield return $"{agentFile}: `{code}` is not a type declared in a .cs file or a project folder under src/ or tests/. Fix or delete the reference.";
            }
        }
    }

    private static HashSet<string> CodeNames(string repoRoot)
    {
        // Historical snapshots that the project file excludes from compilation.
        string fixtures = Path.Combine(repoRoot, "tests", "OpenIdentityStack.Architecture.Tests", "Fixtures") + Path.DirectorySeparatorChar;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in new[] { "src", "tests" })
        {
            foreach (string directory in Directory.EnumerateDirectories(Path.Combine(repoRoot, root)))
            {
                names.Add(Path.GetFileName(directory));
            }

            foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, root), "*.cs", SearchOption.AllDirectories))
            {
                if (!SourceText.IsUnderSkippedDirectory(repoRoot, file) && !file.StartsWith(fixtures, StringComparison.Ordinal))
                {
                    names.UnionWith(DeclaredTypeNames(File.ReadAllText(file)));
                }
            }
        }

        return names;
    }

    private static IEnumerable<string> DeclaredTypeNames(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
            .Select(node => node switch
            {
                BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                DelegateDeclarationSyntax type => type.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>();

    [GeneratedRegex(@"`(?<code>[^`\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"(?<![\w./-])(?:src|tests|scripts|docs|contracts|deploy|conformance|\.codex|\.github)/[\w./-]+")]
    private static partial Regex RepositoryPath();

    [GeneratedRegex(@"^[A-Z][A-Za-z0-9_]*[a-z][A-Za-z0-9_]*$")]
    private static partial Regex TypeName();
}
