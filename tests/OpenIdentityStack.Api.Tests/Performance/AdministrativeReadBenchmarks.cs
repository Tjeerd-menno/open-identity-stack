using System.Diagnostics;
using System.Globalization;
using System.Net;
using OpenIdentityStack.Api.Tests.Fixtures;

namespace OpenIdentityStack.Api.Tests.Performance;

public sealed class AdministrativeReadBenchmarks
{
    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OIS_BENCHMARK_CSV"));

    [Fact(Skip = "Set OIS_BENCHMARK_CSV to an output path to run the benchmark.", SkipUnless = nameof(Enabled))]
    public async Task MeasureAuthenticatedReads()
    {
        string output = Environment.GetEnvironmentVariable("OIS_BENCHMARK_CSV")!;

        string? postgres = Environment.GetEnvironmentVariable("OIS_BENCHMARK_POSTGRES");
        await using var fixture = new AppHostFixture("admin_benchmark", postgres);
        await fixture.InitializeAsync();
        using HttpClient client = await fixture.CreateAuthenticatedClientAsync("benchmark", Guid.NewGuid().ToString("N"));
        string[] routes = ["users", "roles", "groups", "applications", "applications/resources",
            "applications/policies/profiles", "sessions", "providers", "authentication-settings",
            "authentication-settings/providers", "audit-entries", "permissions/platform",
            "application-permissions/applications", "application-permissions/catalog"];
        Dictionary<string, List<double>> samples = routes.ToDictionary(route => route, _ => new List<double>());
        for (int round = -20; round < 100; round++)
        {
            for (int i = 0; i < routes.Length; i++)
            {
                string route = routes[(i + round + 20) % routes.Length];
                long start = Stopwatch.GetTimestamp();
                using HttpResponseMessage response = await client.GetAsync("/api/admin/" + route, TestContext.Current.CancellationToken);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                response.StatusCode.ShouldBe(HttpStatusCode.OK, route);
                if (round >= 0) { samples[route].Add(elapsed); }
            }
        }

        var rows = new List<string> { "route,p50_ms,p95_ms" };
        foreach ((string route, List<double> timings) in samples)
        {
            timings.Sort();
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{route},{timings[49]:F4},{timings[94]:F4}"));
        }
        await File.WriteAllLinesAsync(output, rows, TestContext.Current.CancellationToken);
    }
}
