using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Dockerfiles and GitHub Actions workflows pin the same Node.js major version.
/// At 6653c522 the Management Web Dockerfile built on node:22-alpine (npm 10) while ci.yml used
/// node-version: lts/* (Node 24, npm 11). npm 10 and npm 11 disagree on aliased TypeScript peer
/// dependencies in package-lock.json, so Dependabot PRs #729, #731, #732, #743, #744 and #745 passed
/// npm ci on the runner, failed docker build, and each needed a manual lockfile repair commit.
/// </summary>
public sealed class NodeVersionAlignmentTests
{
    private const string WorkflowDirectory = ".github/workflows";

    private const string Fix =
        "Pin the same Node major in Dockerfiles (node:<major>-...) and .github/workflows/*.yml (node-version: \"<major>\") so npm ci runs the same npm major on the runner and in Docker.";

    private static readonly Regex FromPattern = new(
        @"^[ \t]*FROM[ \t]+(?:--platform=\S+[ \t]+)?(?<image>\S+)",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NodeImage = new(
        @"^(?:\S+/)?node(?::(?<tag>[^@\s]+))?(?:@\S+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ImageMajor = new(
        @"^(?<major>\d+)(?:[.-]\S*)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NodeVersionLine = new(
        @"^[ \t]*(?:-[ \t]+)?node-version:[ \t]*(?<value>[^\r\n#]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WorkflowMajor = new(
        @"^v?(?<major>\d+)(?:\.(?:\d+|x|\*)){0,2}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly record struct NodePin(string File, int Line, string Value, string? Major, bool IsWorkflow);

    [Fact]
    public void DockerfilesAndWorkflows_PinTheSameNodeMajor()
    {
        string repoRoot = RepositoryFiles.Root;
        var dockerfiles = new List<NodePin>();
        foreach (string file in Directory.EnumerateFiles(repoRoot, "Dockerfile", SearchOption.AllDirectories))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            dockerfiles.AddRange(DockerfilePins(SourceText.Relative(repoRoot, file), File.ReadAllText(file)));
        }

        var workflows = new List<NodePin>();
        foreach (string file in Directory.EnumerateFiles(RepositoryFiles.PathTo(WorkflowDirectory)))
        {
            if (file.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            {
                workflows.AddRange(WorkflowPins(SourceText.Relative(repoRoot, file), File.ReadAllText(file)));
            }
        }

        dockerfiles.ShouldNotBeEmpty("Expected at least one Dockerfile stage FROM node:<major>.");
        workflows.ShouldNotBeEmpty($"Expected at least one node-version: entry in {WorkflowDirectory}.");

        List<string> problems = AlignmentProblems([.. dockerfiles, .. workflows]);

        problems.ShouldBeEmpty(string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void AlignmentCheck_RejectsTheHistoricalMismatch()
    {
        const string dockerfile = """
            ARG BUILDPLATFORM
            ARG TARGETPLATFORM

            FROM --platform=$BUILDPLATFORM node:22-alpine AS build

            WORKDIR /workspace

            FROM nginxinc/nginx-unprivileged:1.27-alpine
            USER nginx
            """;
        const string ci = """
                  - name: Setup Node.js
                    uses: actions/setup-node@8fccf151e3ba8038c300f83b40c8fd1e94f9c5ce # v6
                    with:
                      node-version: lts/*
            """;
        const string packaged = """
                  - name: Setup Node.js
                    uses: actions/setup-node@8fccf151e3ba8038c300f83b40c8fd1e94f9c5ce # v6
                    with:
                      node-version: "24"
            """;

        List<string> problems = AlignmentProblems(
        [
            .. DockerfilePins("src/OpenIdentityStack.ManagementWeb/Dockerfile", dockerfile),
            .. WorkflowPins(".github/workflows/ci.yml", ci),
            .. WorkflowPins(".github/workflows/packaged-integrations.yml", packaged),
        ]);

        problems.Count.ShouldBe(2);
        problems.ShouldContain(problem =>
            problem.Contains(".github/workflows/ci.yml:4: node-version 'lts/*'", StringComparison.Ordinal)
            && problem.Contains("not a pinned Node major", StringComparison.Ordinal));
        problems.ShouldContain(problem =>
            problem.Contains("disagree", StringComparison.Ordinal)
            && problem.Contains("src/OpenIdentityStack.ManagementWeb/Dockerfile:4: node:22-alpine (Node 22)", StringComparison.Ordinal)
            && problem.Contains(".github/workflows/packaged-integrations.yml:4: node-version '24' (Node 24)", StringComparison.Ordinal));
        problems.ShouldAllBe(problem => problem.Contains(Fix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("lts/*")]
    [InlineData("node")]
    [InlineData("current")]
    [InlineData("latest")]
    [InlineData("lts/iron")]
    [InlineData("${{ matrix.node }}")]
    [InlineData("")]
    public void AlignmentCheck_RejectsFloatingWorkflowVersions(string value)
    {
        List<string> problems = AlignmentProblems(
            [.. WorkflowPins(".github/workflows/ci.yml", $"      node-version: {value}\n")]);

        problems.ShouldHaveSingleItem().ShouldContain("not a pinned Node major", Case.Sensitive);
    }

    [Theory]
    [InlineData("node")]
    [InlineData("node:lts-alpine")]
    [InlineData("node:alpine")]
    [InlineData("node:${NODE_VERSION}-alpine")]
    public void AlignmentCheck_RejectsUnpinnedNodeImages(string image)
    {
        List<string> problems = AlignmentProblems([.. DockerfilePins("Dockerfile", $"FROM {image} AS build\n")]);

        problems.ShouldHaveSingleItem().ShouldContain("does not pin a Node major", Case.Sensitive);
    }

    [Fact]
    public void AlignmentCheck_AcceptsMatchingPins()
    {
        List<string> problems = AlignmentProblems(
        [
            .. DockerfilePins("Dockerfile", "FROM --platform=$BUILDPLATFORM docker.io/library/node:24.11-alpine AS build\nFROM nginx:1.27\n"),
            .. WorkflowPins(".github/workflows/a.yml", "  node-version: \"24\"\n"),
            .. WorkflowPins(".github/workflows/b.yml", "  node-version: 24.x # current LTS\n"),
            .. WorkflowPins(".github/workflows/c.yaml", "  - node-version: 'v24'\n"),
        ]);

        problems.ShouldBeEmpty(string.Join(Environment.NewLine, problems));
    }

    private static IEnumerable<NodePin> DockerfilePins(string relativePath, string text)
    {
        foreach (Match from in FromPattern.Matches(text))
        {
            Group image = from.Groups["image"];
            Match node = NodeImage.Match(image.Value);
            if (!node.Success)
            {
                continue;
            }

            Match major = ImageMajor.Match(node.Groups["tag"].Value);
            yield return new NodePin(
                relativePath,
                SourceText.LineAt(text, image.Index),
                image.Value,
                major.Success ? major.Groups["major"].Value : null,
                IsWorkflow: false);
        }
    }

    private static IEnumerable<NodePin> WorkflowPins(string relativePath, string text)
    {
        foreach (Match line in NodeVersionLine.Matches(text))
        {
            Group value = line.Groups["value"];
            string version = value.Value.Trim().Trim('"', '\'');
            Match major = WorkflowMajor.Match(version);
            yield return new NodePin(
                relativePath,
                SourceText.LineAt(text, value.Index),
                $"node-version '{version}'",
                major.Success ? major.Groups["major"].Value : null,
                IsWorkflow: true);
        }
    }

    private static List<string> AlignmentProblems(List<NodePin> pins)
    {
        var problems = new List<string>();
        foreach (NodePin pin in pins.Where(pin => pin.Major is null))
        {
            string reason = pin.IsWorkflow
                ?"is not a pinned Node major; floating values such as lts/*, node or current move to a new npm major without review"
                : "does not pin a Node major; use node:<major> or node:<major>-<variant>";
            problems.Add($"{pin.File}:{pin.Line}: {pin.Value} {reason}. {Fix}");
        }

        List<NodePin> pinned = [.. pins.Where(pin => pin.Major is not null)];
        if (pinned.Select(pin => pin.Major).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            IEnumerable<string> lines = pinned
                .Select(pin => $"  {pin.File}:{pin.Line}: {pin.Value} (Node {pin.Major})")
                .Order(StringComparer.Ordinal);
            problems.Add(
                "Dockerfiles and GitHub Actions workflows disagree on the Node major:"
                + Environment.NewLine
                + string.Join(Environment.NewLine, lines)
                + Environment.NewLine
                + Fix);
        }

        problems.Sort(StringComparer.Ordinal);
        return problems;
    }
}
