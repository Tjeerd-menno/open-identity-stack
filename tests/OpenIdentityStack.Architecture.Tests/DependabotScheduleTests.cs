using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Dependabot runs at most weekly. With a daily schedule every run recomputed each group PR as new releases
/// landed, and Dependabot closed the previous one as "Superseded by #N" before anyone could merge it: 37 of
/// the 58 closed Dependabot PRs (#664, #665, #668, #669, #670, #672, #690, #691 among them), and #693 and #694
/// were opened for the same nuget-minor-patch group on the same day.
/// </summary>
public sealed class DependabotScheduleTests
{
    private const string ConfigPath = ".github/dependabot.yml";

    private static readonly Regex Entry = new(
        @"^\s*-\s*package-ecosystem:\s*[""']?(?<ecosystem>[\w-]+)[""']?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex Interval = new(
        @"^\s*interval:\s*[""']?(?<interval>[\w-]+)[""']?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex DirectoryLine = new(
        @"^\s*directory:\s*[""']?(?<directory>[^""'\r\n]+)[""']?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Compiled);

    [Fact]
    public void DependabotUpdates_RunAtMostWeekly()
    {
        List<string> violations = DailyUpdates(RepositoryFiles.ReadAllText(ConfigPath));

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ScheduleCheck_RejectsTheHistoricalDailyConfig()
    {
        string historical = RepositoryFiles.ReadAllText(
            "tests",
            "OpenIdentityStack.Architecture.Tests",
            "Fixtures",
            "historical-daily-dependabot.yml");

        List<string> violations = DailyUpdates(historical);

        violations.Count.ShouldBe(4);
        violations.ShouldContain(violation => violation.Contains("nuget (/)", StringComparison.Ordinal));
        violations.ShouldAllBe(violation => violation.Contains("'daily'", StringComparison.Ordinal));
    }

    private static List<string> DailyUpdates(string yaml)
    {
        var violations = new List<string>();
        MatchCollection entries = Entry.Matches(yaml);
        for (int i = 0; i < entries.Count; i++)
        {
            int start = entries[i].Index;
            int end = i + 1 < entries.Count ? entries[i + 1].Index : yaml.Length;
            string block = yaml[start..end];
            string name = entries[i].Groups["ecosystem"].Value;
            Match directory = DirectoryLine.Match(block);
            if (directory.Success)
            {
                name = $"{name} ({directory.Groups["directory"].Value.Trim()})";
            }

            string interval = Interval.Match(block).Groups["interval"].Value;
            if (interval is not ("weekly" or "monthly"))
            {
                violations.Add(
                    $"{ConfigPath}: {name} has schedule interval '{(interval.Length == 0 ? "missing" : interval)}'. Use 'weekly' or 'monthly'. A daily schedule rebuilds each group PR whenever a release lands, and Dependabot closes the previous group PR as superseded before it can be merged.");
            }
        }

        return violations;
    }
}