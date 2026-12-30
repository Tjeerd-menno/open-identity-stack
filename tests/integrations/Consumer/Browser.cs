using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Playwright;

internal static class Browser
{
    public static async Task RunAsync(string bootstrap)
    {
        string cert = Environment.GetEnvironmentVariable("SAMPLE_PUBLIC_CERT")!;
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(cert));
        string pin = Convert.ToBase64String(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
        using IPlaywright playwright = await Playwright.CreateAsync();
        await using IBrowser browser = await playwright.Chromium.LaunchAsync(new()
        {
            Args = ["--ignore-certificate-errors-spki-list=" + pin],
            ExecutablePath = Environment.GetEnvironmentVariable("SAMPLE_CHROMIUM")
        });
        await AccountJourneys.RunAsync(browser, Environment.GetEnvironmentVariable("SAMPLE_PASSWORD")!);
        IPage page = await browser.NewPageAsync();
        page.SetDefaultTimeout(15000);
        const string origin = "https://localhost:7443/";
        await page.GotoAsync(origin);
        await page.GetByText("Sign in", new() { Exact = true }).ClickAsync();
        await page.Locator("input[name=Email]").FillAsync("reader@example.test");
        await page.Locator("input[name=Password]").FillAsync(Environment.GetEnvironmentVariable("SAMPLE_PASSWORD")!);
        await page.Locator("input[name=Password]").PressAsync("Enter");
        ILocator orders = page.Locator("#orders");
        ILocator reports = page.Locator("#reports");
        await orders.GetByText("Edit", new() { Exact = true }).WaitForAsync();
        await reports.GetByText("Read", new() { Exact = true }).WaitForAsync();
        if (await reports.GetByText("Edit", new() { Exact = true }).CountAsync() != 0) throw new Exception("Leaked permission");

        async Task<string> ReadAsync(ILocator panel, int port)
        {
            IRequest request = await page.RunAndWaitForRequestAsync(() => panel.GetByText("Read", new() { Exact = true }).ClickAsync(),
                r => r.Method == "GET" && r.Url == $"https://localhost:{port}/read");
            await panel.GetByText("read 200").WaitForAsync();
            string authorization = await request.HeaderValueAsync("authorization") ?? throw new Exception("Missing bearer");
            if (authorization.Count(character => character == '.') != 4) throw new Exception("Expected encrypted token");
            return authorization;
        }
        string ordersBearer = await ReadAsync(orders, 7441);
        string reportsBearer = await ReadAsync(reports, 7442);
        async Task ExpectAsync(string bearer, string path, int status)
        {
            int actual = await page.EvaluateAsync<int>("async ([token,path]) => (await fetch('https://localhost:7442/'+path, {headers:{Authorization:token}})).status",
                new[] { bearer, path });
            if (actual != status) throw new Exception($"Expected {status}, got {actual}");
        }
        await ExpectAsync(ordersBearer, "read", 401);
        await ExpectAsync(reportsBearer, "edit", 403);
        await ExpectAsync(reportsBearer, "user", 200);
        Console.WriteLine("Delegated APIs passed. Cross-audience 401, hidden edit 403.");
        using var revoke = Process.Start(new ProcessStartInfo("dotnet")
        {
            ArgumentList = { bootstrap, Path.GetDirectoryName(cert)!, "withdraw" },
            UseShellExecute = false, CreateNoWindow = true
        })!;
        await revoke.WaitForExitAsync();
        if (revoke.ExitCode != 0) throw new Exception("Grant withdrawal failed");
        await orders.GetByText("Read", new() { Exact = true }).ClickAsync();
        await orders.GetByText("read 401").WaitForAsync();
        await orders.GetByText("denied").WaitForAsync();
        await page.GetByText("Sign out", new() { Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Sign out?", Exact = true }).WaitForAsync();
        Task returnToApp = page.WaitForURLAsync(origin + "*", new() { WaitUntil = WaitUntilState.Commit });
        await page.Locator("button[type=submit]").ClickAsync();
        await returnToApp;
        await page.GetByText("Sign in", new() { Exact = true }).WaitForAsync();
        await ExpectAsync(reportsBearer, "read", 401);
        Console.WriteLine("Next request denied after grant withdrawal and session logout.");
    }
}
