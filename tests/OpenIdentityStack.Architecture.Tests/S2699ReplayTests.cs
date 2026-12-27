using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Replays one test Sonar S2699 rejected.
/// At 918be4aba673cde2ea06cc838e10a161b0e0cb47 (9120ea8bee3804b6c06850840323d75fae4b5569^, PR #427)
/// OverviewSurfacesLiveStatsAndRecentActivity only called WaitForAsync.
/// </summary>
public sealed partial class S2699ReplayTests
{
    private static readonly Regex Assertion = AssertionPattern();

    [Fact]
    public void OverviewSmokeTests_AssertTheOutcome()
    {
        string repoRoot = RepositoryFiles.Root;
        string path = Path.Combine(
            repoRoot,
            "tests",
            "OpenIdentityStack.ManagementWeb.E2ETests",
            "OverviewSmokeTests.cs");
        List<string> problems = MissingAssertions(SourceText.Relative(repoRoot, path), File.ReadAllText(path));

        problems.ShouldBeEmpty(
            "OverviewSurfacesLiveStatsAndRecentActivity must assert an outcome S2699 accepts."
            + Environment.NewLine
            + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void HistoricalOverviewSmokeTest_HasNoAssertionS2699Accepts()
    {
        string source = File.ReadAllText(Path.Combine(
            RepositoryFiles.Root,
            "tests",
            "OpenIdentityStack.Architecture.Tests",
            "Fixtures",
            "historical-s2699-overview-smoke.cs"));
        List<string> problems = MissingAssertions(
            "tests/OpenIdentityStack.ManagementWeb.E2ETests/OverviewSmokeTests.cs",
            source);

        problems.ShouldContain(problem =>
            problem.Contains("OverviewSurfacesLiveStatsAndRecentActivity", StringComparison.Ordinal)
            && problem.Contains("S2699", StringComparison.Ordinal));
        problems.ShouldNotContain(problem =>
            problem.Contains("OperatorCanOpenOverviewAndNavigateViaTheSidebar", StringComparison.Ordinal));
    }

    [Fact]
    public void EmptyStringLiteral_DoesNotHideTheAssertion()
    {
        const string source = """
            public sealed class Sample
            {
                [Fact]
                public void Example() { string value = ""; value.ShouldBeEmpty(); }
            }
            """;

        List<SourceText.TestMethod> methods = SourceText.TestMethods(source);
        methods.ShouldContain(method =>
            method.Name == "Example"
            && method.Body.Contains("ShouldBeEmpty", StringComparison.Ordinal));
        MissingAssertions("sample.cs", source).ShouldBeEmpty();
    }

    [Fact]
    public void TestMethods_PreservesOffsetsAndIgnoresAssertionsInsideComments()
    {
        const string source = """
            class Sample
            {
                /// [Fact] public void Fake() { Assert.Fail(); }
                [Theory]
                public void Example() => Call("https://example.test/"); // Assert.Fail();
            }
            """;

        SourceText.TestMethod method = SourceText.TestMethods(source).ShouldHaveSingleItem();
        method.Name.ShouldBe("Example");
        method.Line.ShouldBe(5);
        method.Body.ShouldBe("Call(\"https://example.test/\")");
        string stripped = SourceText.StripComments(source);
        stripped.ShouldNotContain("Assert.Fail");
        stripped.IndexOf("Example", StringComparison.Ordinal).ShouldBe(source.IndexOf("Example", StringComparison.Ordinal));
    }

    internal static List<string> MissingAssertions(string relativePath, string source)
    {
        var problems = new List<string>();
        foreach (SourceText.TestMethod method in SourceText.TestMethods(source))
        {
            if (Assertion.IsMatch(method.Body))
            {
                continue;
            }

            problems.Add($"{relativePath}:{method.Line}: {method.Name} has no assertion S2699 accepts.");
        }

        return problems;
    }

    [GeneratedRegex(
        @"\bAssert\s*\.|\bShould\s*\.|\.Should[A-Z]|\bexpect\s*\(|\.toBeInTheDocument\s*\(|\.Received\s*\(",
        RegexOptions.CultureInvariant)]
    private static partial Regex AssertionPattern();
}
