using System.Net.Http.Headers;

namespace OpenIdentityStack.Configuration.Cli;

internal static class Program
{
    private const string help = """
        ois config validate <manifest.yaml|json> [--json]
        ois config test <manifest> --tests <cases.yaml|json> [--overlay <file>] [--json]
        ois config export --issuer <https-url> --token-env <name>
        ois config diff <manifest> --issuer <https-url> --token-env <name> [--json]
        ois config plan <manifest> --issuer <https-url> --token-env <name> --out <plan.json> [--owner-group <guid>] [--json]
        ois config apply <manifest> --issuer <https-url> --token-env <name> --plan <plan.json> [--owner-group <guid>] [--confirm-reductions] [--json]

        Use --overlay <file> with validate, diff, plan or apply. Use --include-metadata with export for groups and providers.
        Only apply can write. Supply a target-local owner group when creating namespaces.
        Exit codes: 0 success, 1 error, 2 differences (diff) or failed assertions (test).
        """;

    public static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        return await RunAsync(args, Console.Out, Console.Error, null, stop.Token);
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, HttpClient? testClient,
        CancellationToken cancellationToken)
    {
        try
        {
            if (args.Length == 0 || args.Contains("--help"))
            {
                output.WriteLine(help);
                return 0;
            }

            Options options = Parse(args);
            Manifest? desired = options.Operation == "export" ? null
                : await Document.ReadAsync(args[2], options.Overlay, cancellationToken, forTests: options.Operation == "test");
            if (options.Operation == "test")
            {
                string file = options.Tests!;
                var suite = AuthorizationSuite.Parse(await File.ReadAllTextAsync(file, cancellationToken), Document.Yaml(file), desired!);
                return AuthorizationReport.Evaluate(desired!, suite).Write(output, options.Json);
            }
            if (options.Operation == "validate")
            {
                output.WriteLine(options.Json ? Document.Json(desired) : "Valid openidentitystack.io/v1 manifest.");
                return 0;
            }

            using HttpClient? owned = testClient is null ? Connect(options) : null;
            HttpClient http = testClient ?? owned!;
            return await ExecuteAsync(options, desired, http, output, error, cancellationToken);
        }
        catch (ConfigurationException ex)
        {
            error.WriteLine(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
            or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or FormatException or InvalidOperationException)
        {
            error.WriteLine(args is ["config", "test", ..] ? "Cannot read or evaluate the manifest and test files."
                : "Command failed. Check files, issuer, credentials and response format. Replan before retrying.");
        }
        return 1;
    }

    private sealed record Options(string Operation, bool Json, string? Issuer, string? TokenEnv, string? PlanPath,
        Guid? OwnerGroup, bool ConfirmReductions, string? Overlay, bool IncludeMetadata, string? Tests);

    private static Options Parse(string[] args)
    {
        var invalid = new ConfigurationException("Invalid arguments. Run ois config --help.");
        if (args.Length < 2 || args[0] != "config" || args[1] is not ("validate" or "test" or "export" or "diff" or "plan" or "apply"))
        {
            throw invalid;
        }
        string operation = args[1];
        if (operation != "export" && (args.Length < 3 || args[2].StartsWith('-'))) { throw invalid; }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = operation == "export" ? 2 : 3; i < args.Length; i++)
        {
            string key = args[i];
            bool flag = key is "--json" or "--confirm-reductions" or "--include-metadata";
            bool allowed = key switch
            {
                "--json" => true,
                "--overlay" => operation != "export",
                "--include-metadata" => operation == "export",
                "--tests" => operation == "test",
                "--issuer" or "--token-env" => operation is not ("validate" or "test"),
                "--owner-group" => operation is "plan" or "apply",
                "--confirm-reductions" or "--plan" => operation == "apply",
                "--out" => operation == "plan",
                _ => false
            };
            if (!allowed || (!flag && (++i >= args.Length || args[i].StartsWith('-'))) || !values.TryAdd(key, flag ? "" : args[i]))
            {
                throw invalid;
            }
        }

        string? path = values.GetValueOrDefault(operation == "apply" ? "--plan" : "--out");
        if (operation is "plan" or "apply" && path is null) { throw invalid; }
        if (operation == "test" && !values.ContainsKey("--tests")) { throw invalid; }
        Guid? owner = values.TryGetValue("--owner-group", out string? id)
            ? Guid.TryParse(id, out Guid group) && group != Guid.Empty ? group : throw invalid : null;
        return new(operation, values.ContainsKey("--json"), values.GetValueOrDefault("--issuer"), values.GetValueOrDefault("--token-env"),
            path, owner, values.ContainsKey("--confirm-reductions"), values.GetValueOrDefault("--overlay"),
            values.ContainsKey("--include-metadata"), values.GetValueOrDefault("--tests"));
    }

    private static HttpClient Connect(Options options)
    {
        if (!Uri.TryCreate(options.Issuer, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https"
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || string.IsNullOrWhiteSpace(options.TokenEnv) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(options.TokenEnv)))
        {
            throw new ConfigurationException("Supply an HTTPS issuer and a populated bearer token environment variable.");
        }

        var token = new AuthenticationHeaderValue("Bearer", Environment.GetEnvironmentVariable(options.TokenEnv));
        var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"),
            DefaultRequestHeaders = { Authorization = token }
        };
        return http;
    }

    private static async Task<int> ExecuteAsync(Options options, Manifest? desired, HttpClient http, TextWriter output,
        TextWriter error, CancellationToken cancellationToken)
    {
        Snapshot live = await Inventory.ReadAsync(http, cancellationToken, options.IncludeMetadata || desired?.Groups is { Length: > 0 },
            options.IncludeMetadata || desired?.Providers is { Length: > 0 });
        if (live.Excluded.Count != 0)
        {
            foreach (IGrouping<string, string> group in live.Excluded.GroupBy(key => key.Split('/')[0]))
            {
                error.WriteLine($"Excluded {group.Count()} administrative, inactive or unsupported {group.Key} entries and dependent grants.");
            }
        }
        if (options.Operation == "export")
        {
            output.WriteLine(Document.Json(live.Manifest));
            return 0;
        }

        var api = new OpenIdentityStack.Admin.Client.AdminClient(http);
        Plan plan = await Planning.ReviewAsync(api, http.BaseAddress!.AbsoluteUri, desired!, live, options.OwnerGroup, cancellationToken);
        if (options.Operation == "apply")
        {
            string reviewed = await File.ReadAllTextAsync(options.PlanPath!, cancellationToken);
            return await Deployment.ApplyAsync(api, live, plan, reviewed, options.ConfirmReductions, options.Json, output, cancellationToken);
        }

        bool diff = options.Operation == "diff";
        if (!diff)
        {
            await using var file = new FileStream(options.PlanPath!, FileMode.CreateNew, FileAccess.Write);
            await using var writer = new StreamWriter(file);
            await writer.WriteAsync(Document.Json(plan).AsMemory(), cancellationToken);
        }
        if (options.Json) { output.WriteLine(Document.Json(plan)); }
        else { Planning.Display(plan, output, diff); }
        return diff && plan.Steps.Any(s => s.Action != "unchanged") ? 2 : 0;
    }
}
