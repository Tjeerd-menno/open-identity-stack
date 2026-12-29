using System.Diagnostics;
using System.Text.Json.Nodes;

internal static class ConfigurationJourney
{
    public static async Task RunAsync(Uri issuer, string token)
    {
        string tool = Environment.GetEnvironmentVariable("SAMPLE_CLI") ?? throw new InvalidOperationException("Missing packaged CLI.");
        string cert = Environment.GetEnvironmentVariable("SAMPLE_PUBLIC_CERT")!;
        string directory = Path.GetDirectoryName(cert)!;
        string manifest = Path.Combine(directory, "export.json");
        string plan = Path.Combine(directory, "review.json");

        async Task<string> RunToolAsync(int expected, params string[] args)
        {
            var start = new ProcessStartInfo(tool)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "config" }
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            foreach (string arg in new[] { "--issuer", issuer.AbsoluteUri, "--token-env", "OIS_TEST_TOKEN" })
                start.ArgumentList.Add(arg);
            start.Environment.Remove("SAMPLE_ONBOARDING");
            start.Environment.Remove("SAMPLE_DIRECTORY");
            start.Environment.Remove("SAMPLE_INVENTORY");
            start.Environment["OIS_TEST_TOKEN"] = token;
            start.Environment["SSL_CERT_FILE"] = cert;
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string output = await stdout;
            if (output.Contains(token) || (await stderr).Contains(token)) throw new InvalidOperationException("CLI disclosed a bearer.");
            if (process.ExitCode != expected)
                throw new InvalidOperationException($"CLI {args[0]} returned {process.ExitCode}, expected {expected}.");
            return output;
        }

        string snapshot = await RunToolAsync(0, "export");
        var data = JsonNode.Parse(snapshot)!;
        var orders = data["resources"]!.AsArray().Single(r => r!["scope"]!.ToString() == "orders")!;
        await File.WriteAllTextAsync(manifest, snapshot);
        await RunToolAsync(0, "diff", manifest);
        await RunToolAsync(0, "plan", manifest, "--out", plan);
        string result = await RunToolAsync(0, "apply", manifest, "--plan", plan);
        if (!result.Contains("skipped resource/orders") || result.Contains("applied "))
            throw new InvalidOperationException("An unchanged plan should skip all writes.");

        orders["displayName"] = "Changed orders";
        await File.WriteAllTextAsync(manifest, data.ToJsonString());
        string diff = await RunToolAsync(2, "diff", manifest);
        if (!diff.Contains("resource/orders")) throw new InvalidOperationException("Missing resource drift.");
        await RunToolAsync(1, "apply", manifest, "--plan", plan);
        if (await RunToolAsync(0, "export") != snapshot) throw new InvalidOperationException("Stale apply changed the issuer.");
        Console.WriteLine("Passed installed CLI export, no-op apply, drift exit status and stale plan rejection.");
    }
}
