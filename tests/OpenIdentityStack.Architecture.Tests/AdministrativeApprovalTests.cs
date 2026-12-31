using System.Text;
using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Architecture.Tests;

/// <summary>
/// Turns recurring ablation failure modes into executable architecture checks instead of prose:
/// 1. Every use case calling IAdministrativeApproval.RequireAsync must be covered by UnrestrictedMutationTests.
/// 2. Every approval-protected use case must call CaptureAuthorityAsync before any repository access in ExecuteAsync.
/// 3. Every frontend client call to an approval-protected Admin API endpoint must pass an ApprovalSummary.
/// </summary>
public sealed partial class AdministrativeApprovalTests
{
    private const string ApprovalProblemMarker = "Produces<AdministrativeApprovalProblemDetails>";

    private static readonly Regex UseCaseClassPattern = UseCaseClassRegex();
    private static readonly Regex RepositoryCallPattern = RepositoryCallRegex();

    private readonly record struct ApprovalEndpoint(string Method, string Route, string Source);

    private readonly record struct CSharpFile(string Relative, string Source);

    private readonly record struct GroupExtension(int File, string Name, string Parameter, int BodyStart, int BodyEnd);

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

    /// <summary>
    /// AdministrativeApprovalDialog renders its confirmation button only when the request carries an
    /// ApprovalSummary. PR #790 before 20d152f sent email settings changes without one, and 6653c522
    /// still did so for invitation updates and required password changes, so the admin could not approve.
    /// </summary>
    [Fact]
    public void ApprovalProtectedEndpoints_SupplyApprovalSummaryInFrontendClient()
    {
        string repoRoot = RepositoryFiles.Root;
        Dictionary<string, ApprovalEndpoint> endpoints = FindApprovalProtectedEndpoints(repoRoot);
        var violations = new List<string>();
        int matched = 0;
        foreach (string file in FrontendClientFiles(repoRoot))
        {
            violations.AddRange(FindMissingApprovalSummaries(
                endpoints,
                SourceText.Relative(repoRoot, file),
                File.ReadAllText(file),
                out int fileMatched));
            matched += fileMatched;
        }

        matched.ShouldBeGreaterThanOrEqualTo(
            15,
            "Too few frontend client calls matched approval-protected Admin API endpoints, so the route matching is broken.");
        violations.Sort(StringComparer.Ordinal);
        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ApprovalSummaryCheck_RejectsUsersCallsFrom6653c522()
    {
        // src/frontend-packages/admin-api-client/src/users.ts at 6653c522.
        const string historical = """
            export function createUsersContract(client: AdminApiClient): UsersContract {
              return {
                updateInvitation: (id, operation) => client.post<void>(`/api/admin/users/${id}/invitations/${operation}`),
                requirePasswordChange: (id) => client.post<void>(`/api/admin/users/${id}/require-password-change`),
              };
            }
            """;

        List<string> violations = FindMissingApprovalSummaries(
            FindApprovalProtectedEndpoints(RepositoryFiles.Root), "users.ts@6653c522", historical, out int matched);

        matched.ShouldBe(2);
        violations.Count.ShouldBe(2, string.Join(Environment.NewLine, violations));
        violations.ShouldContain(violation => violation.StartsWith(
            "users.ts@6653c522:3: POST /api/admin/users/{id:guid}/invitations/{operation} ", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.StartsWith(
            "users.ts@6653c522:4: POST /api/admin/users/{id:guid}/require-password-change ", StringComparison.Ordinal));
        violations.ShouldAllBe(violation => violation.Contains(
            "ApprovalSummary with action and effect", StringComparison.Ordinal));
    }

    [Fact]
    public void ApprovalSummaryCheck_RejectsEmailSettingsCallsFromPr790Before20d152f()
    {
        // src/frontend-packages/admin-api-client/src/settings.ts in PR #790 before 20d152f.
        const string historical = """
            export function createSettingsContract(client: AdminApiClient): SettingsContract {
              return {
                saveMailTemplate: draft => client.put<MailTemplateView>('/api/admin/email-settings/templates', draft),
                saveEmailSettings: (settings, password) => client.put<EmailSettings>('/api/admin/email-settings', { settings, password }),
                sendTestEmail: (revision, recipient) => client.post<void>('/api/admin/email-settings/test', { revision, recipient }),
              };
            }
            """;

        List<string> violations = FindMissingApprovalSummaries(
            FindApprovalProtectedEndpoints(RepositoryFiles.Root), "settings.ts@pr790", historical, out int matched);

        matched.ShouldBe(3);
        violations.Count.ShouldBe(3, string.Join(Environment.NewLine, violations));
        violations.ShouldContain(violation => violation.StartsWith(
            "settings.ts@pr790:3: PUT /api/admin/email-settings/templates ", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.StartsWith(
            "settings.ts@pr790:4: PUT /api/admin/email-settings ", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.StartsWith(
            "settings.ts@pr790:5: POST /api/admin/email-settings/test ", StringComparison.Ordinal));
    }

    private static IEnumerable<string> FrontendClientFiles(string repoRoot)
    {
        string clientDir = Path.Combine(repoRoot, "src", "frontend-packages", "admin-api-client", "src");
        foreach (string file in Directory.EnumerateFiles(clientDir, "*.ts", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (!file.EndsWith(".test.ts", StringComparison.Ordinal) && !SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                yield return file;
            }
        }

        yield return Path.Combine(repoRoot, "src", "OpenIdentityStack.ManagementWeb", "src", "lib", "api.ts");
    }

    /// <summary>
    /// Maps "METHOD /normalized/route" to every Admin API endpoint declaring
    /// Produces&lt;AdministrativeApprovalProblemDetails&gt;, with route group prefixes resolved,
    /// including groups handed to RouteGroupBuilder extension methods such as MapOnboarding.
    /// </summary>
    private static Dictionary<string, ApprovalEndpoint> FindApprovalProtectedEndpoints(string repoRoot)
    {
        string apiDir = Path.Combine(repoRoot, "src", "OpenIdentityStack.Api");
        var files = new List<CSharpFile>();
        foreach (string file in Directory.EnumerateFiles(apiDir, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            if (SourceText.IsUnderSkippedDirectory(repoRoot, file))
            {
                continue;
            }

            string source = File.ReadAllText(file);
            if (source.Contains("MapGroup(", StringComparison.Ordinal)
                || source.Contains("RouteGroupBuilder", StringComparison.Ordinal)
                || source.Contains(ApprovalProblemMarker, StringComparison.Ordinal))
            {
                files.Add(new CSharpFile(SourceText.Relative(repoRoot, file), SourceText.StripComments(source)));
            }
        }

        var extensions = new List<GroupExtension>();
        for (int i = 0; i < files.Count; i++)
        {
            foreach (Match match in GroupExtensionRegex().Matches(files[i].Source))
            {
                int open = files[i].Source.IndexOf('{', match.Index + match.Length);
                if (open >= 0)
                {
                    extensions.Add(new GroupExtension(
                        i, match.Groups["name"].Value, match.Groups["param"].Value, open, BlockEnd(files[i].Source, open + 1)));
                }
            }
        }

        var endpoints = new Dictionary<string, ApprovalEndpoint>(StringComparer.Ordinal);
        var unresolved = new List<string>();
        for (int i = 0; i < files.Count; i++)
        {
            string source = files[i].Source;
            int declared = CountOccurrences(source, ApprovalProblemMarker);
            if (declared == 0)
            {
                continue;
            }

            int recognised = 0;
            foreach (Match match in EndpointMapRegex().Matches(source))
            {
                string statement = source[match.Index..StatementEnd(source, match.Index)];
                int markers = CountOccurrences(statement, ApprovalProblemMarker);
                if (markers == 0)
                {
                    continue;
                }

                recognised += markers;
                string method = match.Groups["verb"].Value.ToUpperInvariant();
                string location = $"{files[i].Relative}:{SourceText.LineAt(source, match.Index)}";
                Group template = match.Groups["route"];
                if (!template.Success)
                {
                    unresolved.Add($"{location}: {method} route template is not a string literal.");
                    continue;
                }

                string route = string.Equals(template.Value, "string.Empty", StringComparison.Ordinal) ? "" : template.Value.Trim('"');
                List<string> prefixes = RoutePrefixes(files, extensions, i, match.Groups["receiver"].Value, match.Index, 0);
                foreach (string full in prefixes.Select(prefix => CombineRoute(prefix, route)))
                {
                    if (!full.StartsWith("/api/", StringComparison.Ordinal))
                    {
                        unresolved.Add($"{location}: {method} {full} did not resolve to an /api/ route; its route group prefix is missing.");
                        continue;
                    }

                    endpoints[EndpointKey(method, full)] = new ApprovalEndpoint(method, full, location);
                }

                if (prefixes.Count == 0)
                {
                    unresolved.Add($"{location}: {method} {route} is mapped on a route group that is never registered.");
                }
            }

            if (recognised != declared)
            {
                unresolved.Add(
                    $"{files[i].Relative}: declares {ApprovalProblemMarker} outside a recognised MapGet/MapPost/MapPut/MapPatch/MapDelete call.");
            }
        }

        unresolved.ShouldBeEmpty(
            "Extend AdministrativeApprovalTests so it can resolve these approval-protected endpoints."
            + Environment.NewLine
            + string.Join(Environment.NewLine, unresolved));
        return endpoints;
    }

    private static List<string> RoutePrefixes(
        List<CSharpFile> files, List<GroupExtension> extensions, int fileIndex, string receiver, int position, int depth)
    {
        if (depth > 8)
        {
            return [];
        }

        string source = files[fileIndex].Source;
        Match? declaration = null;
        foreach (Match candidate in GroupDeclarationRegex().Matches(source[..position]))
        {
            if (string.Equals(candidate.Groups["var"].Value, receiver, StringComparison.Ordinal)
                && BlockEnd(source, candidate.Index) >= position)
            {
                declaration = candidate;
            }
        }

        if (declaration is not null)
        {
            string prefix = declaration.Groups["prefix"].Value;
            return
            [
                .. RoutePrefixes(files, extensions, fileIndex, declaration.Groups["parent"].Value, declaration.Index, depth + 1)
                    .Select(parent => CombineRoute(parent, prefix)),
            ];
        }

        foreach (GroupExtension extension in extensions)
        {
            if (extension.File != fileIndex
                || !string.Equals(extension.Parameter, receiver, StringComparison.Ordinal)
                || position < extension.BodyStart
                || position > extension.BodyEnd)
            {
                continue;
            }

            var prefixes = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                foreach (Match call in GroupExtensionCallRegex().Matches(files[i].Source))
                {
                    if (!string.Equals(call.Groups["name"].Value, extension.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string argument = call.Groups["argument"].Value;
                    string group = argument.Length > 0 ? argument : call.Groups["receiver"].Value;
                    prefixes.AddRange(RoutePrefixes(files, extensions, i, group, call.Index, depth + 1));
                }
            }

            return prefixes;
        }

        // An endpoint builder such as app or endpoints adds no prefix.
        return [""];
    }

    private static List<string> FindMissingApprovalSummaries(
        IReadOnlyDictionary<string, ApprovalEndpoint> endpoints, string relativePath, string source, out int matched)
    {
        var constants = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match constant in ConstStringRegex().Matches(source))
        {
            constants[constant.Groups["name"].Value] = constant.Groups["value"].Value;
        }

        var violations = new List<string>();
        matched = 0;
        foreach (Match call in ClientCallRegex().Matches(source))
        {
            int open = OpeningParenthesis(source, call.Index + call.Length);
            if (open < 0)
            {
                continue;
            }

            List<string> arguments = SplitArguments(source, open);
            if (arguments.Count == 0 || !TryReadClientRoute(arguments[0], constants, out string route))
            {
                continue;
            }

            string verb = call.Groups["verb"].Value;
            string method = verb.ToUpperInvariant();
            if (!endpoints.TryGetValue(EndpointKey(method, route), out ApprovalEndpoint endpoint))
            {
                continue;
            }

            matched++;
            int summaryIndex = method switch { "POST" => 3, "PUT" => 2, _ => -1 };
            if (summaryIndex >= 0 && arguments.Count > summaryIndex && IsApprovalSummary(arguments[summaryIndex]))
            {
                continue;
            }

            string fix = summaryIndex < 0
                ? $"add an ApprovalSummary parameter to AdminApiClient.{verb} and pass an ApprovalSummary with action and effect"
                : $"pass an ApprovalSummary with action and effect as argument {summaryIndex + 1} of client.{verb}";
            violations.Add(
                $"{relativePath}:{SourceText.LineAt(source, call.Index)}: {method} {endpoint.Route} requires administrative approval "
                + $"({endpoint.Source}) but the client call supplies no ApprovalSummary. "
                + $"Fix: {fix} so AdministrativeApprovalDialog renders its confirmation button.");
        }

        return violations;
    }

    private static bool IsApprovalSummary(string argument) =>
        !string.Equals(argument, "undefined", StringComparison.Ordinal)
        && SummaryActionRegex().IsMatch(argument)
        && SummaryEffectRegex().IsMatch(argument);

    private static bool TryReadClientRoute(string argument, Dictionary<string, string> constants, out string route)
    {
        route = "";
        if (argument.Length < 2 || argument[0] != argument[^1] || argument[0] is not ('\'' or '"' or '`'))
        {
            return false;
        }

        var text = new StringBuilder();
        for (int i = 1; i < argument.Length - 1; i++)
        {
            if (argument[0] == '`' && argument[i] == '$' && argument[i + 1] == '{')
            {
                int end = SkipTemplateExpression(argument, i + 2);
                string expression = argument[(i + 2)..end].Trim();
                text.Append(constants.TryGetValue(expression, out string? value) ? value : "{param}");
                i = end;
            }
            else
            {
                text.Append(argument[i]);
            }
        }

        string path = text.ToString();
        int query = path.IndexOf('?', StringComparison.Ordinal);
        route = query < 0 ? path : path[..query];
        return route.StartsWith('/');
    }

    private static string CombineRoute(string prefix, string template) =>
        "/" + string.Join('/', new[] { prefix, template }.Select(part => part.Trim('/')).Where(part => part.Length > 0));

    private static string EndpointKey(string method, string route) =>
        $"{method} {RouteParameterRegex().Replace(route.TrimEnd('/'), "{param}").ToUpperInvariant()}";

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        for (int index = source.IndexOf(value, StringComparison.Ordinal); index >= 0;
             index = source.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>Returns the index of the brace closing the block that contains <paramref name="start"/>.</summary>
    private static int BlockEnd(string source, int start)
    {
        int depth = 0;
        for (int i = start; i < source.Length; i++)
        {
            char c = source[i];
            if (c is '"' or '\'')
            {
                i = SkipCSharpLiteral(source, i);
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && --depth < 0)
            {
                return i;
            }
        }

        return source.Length;
    }

    private static int StatementEnd(string source, int start)
    {
        int depth = 0;
        for (int i = start; i < source.Length; i++)
        {
            char c = source[i];
            if (c is '"' or '\'')
            {
                i = SkipCSharpLiteral(source, i);
            }
            else if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (c == ';' && depth == 0)
            {
                return i;
            }
        }

        return source.Length;
    }

    private static int SkipCSharpLiteral(string source, int start)
    {
        char quote = source[start];
        bool verbatim = quote == '"' && start > 0 && source[start - 1] == '@';
        for (int i = start + 1; i < source.Length; i++)
        {
            if (!verbatim && source[i] == '\\')
            {
                i++;
            }
            else if (source[i] == quote)
            {
                if (verbatim && i + 1 < source.Length && source[i + 1] == quote)
                {
                    i++;
                    continue;
                }

                return i;
            }
        }

        return source.Length;
    }

    private static int OpeningParenthesis(string source, int start)
    {
        int i = start;
        while (i < source.Length && char.IsWhiteSpace(source[i]))
        {
            i++;
        }

        if (i < source.Length && source[i] == '<')
        {
            for (int depth = 0; i < source.Length; i++)
            {
                if (source[i] == '<')
                {
                    depth++;
                }
                else if (source[i] == '>' && --depth == 0)
                {
                    i++;
                    break;
                }
            }
        }

        return i < source.Length && source[i] == '(' ? i : -1;
    }

    private static List<string> SplitArguments(string source, int open)
    {
        var arguments = new List<string>();
        var closers = new Stack<char>();
        int start = open + 1;
        for (int i = start; i < source.Length; i++)
        {
            char c = source[i];
            if (c is '\'' or '"' or '`')
            {
                i = SkipTypeScriptString(source, i);
            }
            else if (c is '(' or '[' or '{')
            {
                closers.Push(c switch { '(' => ')', '[' => ']', _ => '}' });
            }
            else if (closers.Count > 0)
            {
                if (c == closers.Peek())
                {
                    closers.Pop();
                }
            }
            else if (c is ',' or ')')
            {
                string argument = source[start..i].Trim();
                if (argument.Length > 0)
                {
                    arguments.Add(argument);
                }

                if (c == ')')
                {
                    break;
                }

                start = i + 1;
            }
        }

        return arguments;
    }

    private static int SkipTypeScriptString(string source, int start)
    {
        char quote = source[start];
        for (int i = start + 1; i < source.Length; i++)
        {
            if (source[i] == '\\')
            {
                i++;
            }
            else if (quote == '`' && source[i] == '$' && i + 1 < source.Length && source[i + 1] == '{')
            {
                i = SkipTemplateExpression(source, i + 2);
            }
            else if (source[i] == quote)
            {
                return i;
            }
        }

        return source.Length;
    }

    /// <summary>Returns the index of the brace closing a template literal ${...} expression.</summary>
    private static int SkipTemplateExpression(string source, int start)
    {
        int depth = 0;
        for (int i = start; i < source.Length; i++)
        {
            char c = source[i];
            if (c is '\'' or '"' or '`')
            {
                i = SkipTypeScriptString(source, i);
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && depth-- == 0)
            {
                return i;
            }
        }

        return source.Length;
    }

    [GeneratedRegex(
        @"\bstatic\s+[\w<>?.]+\s+(?<name>Map\w+)\s*\(\s*(?:this\s+)?RouteGroupBuilder\s+(?<param>\w+)\s*\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex GroupExtensionRegex();

    [GeneratedRegex(@"\b(?<receiver>\w+)\s*\.\s*(?<name>Map\w+)\(\s*(?<argument>\w*)\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex GroupExtensionCallRegex();

    [GeneratedRegex(
        @"\b(?<var>\w+)\s*=\s*(?<parent>\w+)\s*\.\s*MapGroup\(\s*""(?<prefix>[^""]*)""\s*\)",
        RegexOptions.CultureInvariant)]
    private static partial Regex GroupDeclarationRegex();

    [GeneratedRegex(
        @"\b(?<receiver>\w+)\s*\.\s*Map(?<verb>Get|Post|Put|Patch|Delete)\(\s*(?<route>string\.Empty|""[^""]*"")?",
        RegexOptions.CultureInvariant)]
    private static partial Regex EndpointMapRegex();

    [GeneratedRegex(@"\bclient\s*\.\s*(?<verb>post|put|patch|delete)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClientCallRegex();

    [GeneratedRegex(@"\bconst\s+(?<name>\w+)\s*=\s*['""](?<value>[^'""]*)['""]", RegexOptions.CultureInvariant)]
    private static partial Regex ConstStringRegex();

    [GeneratedRegex(@"\{[^}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex RouteParameterRegex();

    [GeneratedRegex(@"\baction\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryActionRegex();

    [GeneratedRegex(@"\beffect\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryEffectRegex();

    [GeneratedRegex(@"public\s+sealed\s+class\s+(?<name>[A-Za-z0-9_]+UseCase)\b", RegexOptions.CultureInvariant)]
    private static partial Regex UseCaseClassRegex();

    [GeneratedRegex(@"\b[a-zA-Z0-9_]*Repository\.", RegexOptions.CultureInvariant)]
    private static partial Regex RepositoryCallRegex();
}
