using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Denied application-permission attempts must keep their audit when the mutation rolls back.
/// Only ApplicationPermissionTransactions opens those transactions, and use cases that run them
/// write audits through ApplicationPermissionAudit instead of the raw writer.
/// </summary>
public sealed class ApplicationPermissionAuditTests
{
    private static readonly string[] RunnerOwners =
    [
        "src/OpenIdentityStack.Application/Abstractions/IApplicationPermissionTransactionRunner.cs",
        "src/OpenIdentityStack.Application/ApplicationPermissions/ApplicationPermissionTransactions.cs",
        "src/OpenIdentityStack.Infrastructure/ApplicationPermissions/ApplicationPermissionTransactionRunner.cs",
        "src/OpenIdentityStack.Infrastructure/ServiceCollectionExtensions.cs",
    ];

    private static readonly string[] AuditOwners =
    [
        "src/OpenIdentityStack.Application/DependencyInjection.cs",
        "src/OpenIdentityStack.Application/ApplicationPermissions/ApplicationPermissionAudit.cs",
        "src/OpenIdentityStack.Application/ApplicationPermissions/ApplicationPermissionTransactions.cs",
    ];

    [Fact]
    public void OnlyApplicationPermissionTransactions_UsesTheTransactionRunner()
    {
        List<string> violations = Violations(
            source => source.Contains("IApplicationPermissionTransactionRunner", StringComparison.Ordinal),
            RunnerOwners,
            "references IApplicationPermissionTransactionRunner. Depend on ApplicationPermissionTransactions instead, so refusal audits survive a rollback.");

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ApplicationPermissionTransactionUsers_DoNotWriteAuditsDirectly()
    {
        List<string> violations = Violations(
            source => source.Contains("ApplicationPermissionTransactions", StringComparison.Ordinal)
                && source.Contains("IApplicationPermissionAuditWriter", StringComparison.Ordinal),
            AuditOwners,
            "uses ApplicationPermissionTransactions and IApplicationPermissionAuditWriter. Write audits through ApplicationPermissionTransactions.Audit, or the ApplicationPermissionAudit passed to ExecuteAsync.");

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    private static List<string> Violations(Func<string, bool> isViolation, string[] allowed, string message)
    {
        string repoRoot = RepositoryFiles.Root;
        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(repoRoot, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string relativePath = SourceText.Relative(repoRoot, file);
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file) || allowed.Contains(relativePath, StringComparer.Ordinal))
            {
                continue;
            }

            if (isViolation(SourceText.StripComments(File.ReadAllText(file))))
            {
                violations.Add($"{relativePath} {message}");
            }
        }

        violations.Sort(StringComparer.Ordinal);
        return violations;
    }
}
