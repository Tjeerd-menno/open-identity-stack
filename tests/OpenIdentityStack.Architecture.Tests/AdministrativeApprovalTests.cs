using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Turns recurring ablation failure modes into executable architecture checks instead of prose:
/// 1. Every use case calling IAdministrativeApproval.RequireAsync must be covered by UnrestrictedMutationTests.
/// 2. Every approval-protected use case must call CaptureAuthorityAsync before any repository access in ExecuteAsync.
/// </summary>
public sealed partial class AdministrativeApprovalTests
{
    private static readonly Regex UseCaseClassPattern = UseCaseClassRegex();
    private static readonly Regex RepositoryCallPattern = RepositoryCallRegex();

    [Fact]
    public void UnrestrictedApprovalUseCases_AreCoveredByUnrestrictedMutationTests()
    {
        string repoRoot = RepositoryFiles.Root;
        string applicationDir = Path.Combine(repoRoot, "src", "OpenIdentityStack.Application");
        string testFilePath = Path.Combine(
            repoRoot,
            "tests",
            "OpenIdentityStack.Application.Tests",
            "Authorization",
            "UnrestrictedMutationTests.cs");
        string testSource = File.ReadAllText(testFilePath);

        var missing = new List<string>();
        foreach (string file in Directory.EnumerateFiles(applicationDir, "*UseCase.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string source = File.ReadAllText(file);
            if (!source.Contains("approval.RequireAsync(", StringComparison.Ordinal))
            {
                continue;
            }

            Match classMatch = UseCaseClassPattern.Match(source);
            if (!classMatch.Success)
            {
                continue;
            }

            string className = classMatch.Groups["name"].Value;
            if (!testSource.Contains($"new {className}(", StringComparison.Ordinal))
            {
                string relative = SourceText.Relative(repoRoot, file);
                missing.Add(
                    $"{relative}: {className} calls IAdministrativeApproval.RequireAsync(...) but is not covered in tests/OpenIdentityStack.Application.Tests/Authorization/UnrestrictedMutationTests.cs.");
            }
        }

        missing.Sort(StringComparer.Ordinal);
        missing.ShouldBeEmpty(
            "Every use case enforcing unrestricted administrative approval must be added to UnrestrictedMutationTests."
            + Environment.NewLine
            + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void ApprovalProtectedUseCases_CaptureAuthorityBeforeRepositoryReads()
    {
        string repoRoot = RepositoryFiles.Root;
        string applicationDir = Path.Combine(repoRoot, "src", "OpenIdentityStack.Application");
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(applicationDir, "*UseCase.cs", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string source = File.ReadAllText(file);
            if (!source.Contains("approval.RequireAsync(", StringComparison.Ordinal)
                && !source.Contains("approval.RequireForUserAccessAsync(", StringComparison.Ordinal))
            {
                continue;
            }

            string relative = SourceText.Relative(repoRoot, file);
            Match classMatch = UseCaseClassPattern.Match(source);
            string classSource = classMatch.Success ? source[classMatch.Index..] : source;
            int executeIndex = classSource.IndexOf("ExecuteAsync(", StringComparison.Ordinal);
            if (executeIndex < 0)
            {
                violations.Add($"{relative}: could not locate ExecuteAsync method body.");
                continue;
            }

            string body = classSource[executeIndex..];
            int line = SourceText.LineAt(source, (classMatch.Success ? classMatch.Index : 0) + executeIndex);

            int captureIndex = body.IndexOf("CaptureAuthorityAsync(", StringComparison.Ordinal);
            if (captureIndex < 0)
            {
                violations.Add($"{relative}:{line}: must call CaptureAuthorityAsync before reading entities.");
                continue;
            }

            Match firstRepoCall = RepositoryCallPattern.Match(body);
            if (firstRepoCall.Success && firstRepoCall.Index < captureIndex)
            {
                violations.Add(
                    $"{relative}:{line}: calls {firstRepoCall.Value} before CaptureAuthorityAsync. Capture authority snapshot before any repository read.");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [GeneratedRegex(@"public\s+sealed\s+class\s+(?<name>[A-Za-z0-9_]+UseCase)\b", RegexOptions.CultureInvariant)]
    private static partial Regex UseCaseClassRegex();

    [GeneratedRegex(@"\b[a-zA-Z0-9_]*Repository\.", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryCallRegex();
}
