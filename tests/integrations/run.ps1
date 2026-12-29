[CmdletBinding()]
param([switch]$Offline, [switch]$NoBuild, [switch]$InstallBrowser)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$consumer = "$PSScriptRoot/Consumer/bin/Debug/net11.0"
$bootstrap = "$repo/tests/IntegrationIssuer/bin/Debug/net11.0/IntegrationIssuer.dll"
$issuer = "$repo/src/OpenIdentityStack.Api/bin/Debug/net11.0/OpenIdentityStack.Api.dll"
$run = "$repo/artifacts/integrations/session-$([Guid]::NewGuid().ToString('N'))"
$servers = [Collections.Generic.List[Diagnostics.Process]]::new()

function Invoke-SampleProcess([string[]]$Arguments, [hashtable]$Settings, [int]$Port = 0) {
    $info = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $info.WorkingDirectory = $repo
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardOutput = $true
    Write-Host "Starting $(Split-Path $Arguments[0] -Leaf) on port $Port"
    foreach ($arg in $Arguments) { $info.ArgumentList.Add($arg) }
    foreach ($key in $Settings.Keys) { $info.Environment[$key] = $Settings[$key] }
    $process = [Diagnostics.Process]::Start($info)
    $stderr = $process.StandardError.ReadToEndAsync()
    $stdout = $process.StandardOutput.ReadToEndAsync()
    if (!$Port) {
        if (!$process.WaitForExit(90000)) { $process.Kill($true); throw 'Sample process timed out.' }
        Write-Host $stdout.Result
        if ($process.ExitCode) { throw "Sample process failed ($($process.ExitCode)). $($stderr.Result)" }
        return
    }
    $servers.Add($process)
    for ($i=0; $i -lt 80; $i++) {
        if ($process.HasExited) { throw "Sample server failed to start on port $Port. $($stderr.Result)" }
        $socket = [Net.Sockets.TcpClient]::new()
        try {
            if ($socket.ConnectAsync('127.0.0.1',$Port).Wait(200) -and $socket.Connected) { return }
        } catch { Start-Sleep -Milliseconds 150 }
        finally { $socket.Dispose() }
    }
    throw "Timeout waiting for port $Port."
}

Push-Location $repo
try {
    if (!$NoBuild) {
        $flags = @('-p:UseSharedCompilation=false','-m:1')
        if ($Offline) { $flags += '-p:NuGetAudit=false' }
        dotnet build src/OpenIdentityStack.Api @flags
        dotnet build tests/IntegrationIssuer @flags
        if ($IsLinux) {
            dotnet pack src/OpenIdentityStack.Configuration.Cli -c Release -o artifacts/integrations/tools @flags
        }
        & "$PSScriptRoot/pack.ps1" -Offline:$Offline
    }
    if ($InstallBrowser) { & "$consumer/playwright.ps1" install chromium }
    $secrets = @{}
    foreach ($key in 'PFX','PASSWORD','ORDERS','REPORTS','WORKER','INVENTORY','DIRECTORY','ONBOARDING') {
        $secrets["SAMPLE_$key"] = 'Aa!3' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20))
    }
    Invoke-SampleProcess @($bootstrap, $run) $secrets
    $tls = @{
        ASPNETCORE_Kestrel__Certificates__Default__Path = "$run/https.pfx"
        ASPNETCORE_Kestrel__Certificates__Default__Password = $secrets.SAMPLE_PFX
        Logging__LogLevel__Default = 'None'
    }
    $cert = @{ SAMPLE_PUBLIC_CERT = "$run/https.pem" }
    Invoke-SampleProcess @($issuer) ($tls + @{
        Provisioning__Sources__0__Id = 'sample'
        Provisioning__Sources__0__ApplicationId = Get-Content -Raw "$run/directory.id"
        ASPNETCORE_WEBROOT = "$repo/src/OpenIdentityStack.Api/wwwroot"
        ASPNETCORE_URLS = 'https://localhost:7440'
        ASPNETCORE_ENVIRONMENT = 'Testing'
        DOTNET_ENVIRONMENT = 'Testing'
        ConnectionStrings__openidentitystack = "Data Source=$run/issuer.db"
        OpenIddict__Issuer = 'https://localhost:7440/'
        OpenIddict__EncryptDevelopmentAccessTokens = 'true'
        OpenIddict__Certificates__Signing__Path = "$run/signing.pfx"
        OpenIddict__Certificates__Signing__Password = $secrets.SAMPLE_PFX
        OpenIddict__Certificates__Encryption__Path = "$run/encryption.pfx"
        OpenIddict__Certificates__Encryption__Password = $secrets.SAMPLE_PFX
    }) 7440
    $dll = "$consumer/Consumer.dll"
    Invoke-SampleProcess @($dll,'orders') ($tls + $cert + @{ SAMPLE_ORDERS = $secrets.SAMPLE_ORDERS }) 7441
    Invoke-SampleProcess @($dll,'reports') ($tls + $cert + @{ SAMPLE_REPORTS = $secrets.SAMPLE_REPORTS }) 7442
    Invoke-SampleProcess @($dll,'spa',"$PSScriptRoot/spa/dist") $tls 7443
    $configuration = @{}
    # Linux supports an isolated trust bundle for just the CLI process. Never install a test root globally.
    if ($IsLinux) {
        dotnet tool install OpenIdentityStack.Configuration.Cli --version 1.0.0 --source "$repo/artifacts/integrations/tools" --tool-path "$run/tools"
        $configuration.SAMPLE_CLI = "$run/tools/ois"
    }
    Invoke-SampleProcess @($dll,'protocols') ($cert + $configuration + @{
        SAMPLE_INVENTORY = $secrets.SAMPLE_INVENTORY
        SAMPLE_ONBOARDING = $secrets.SAMPLE_ONBOARDING
        SAMPLE_DIRECTORY = $secrets.SAMPLE_DIRECTORY
    })
    $worker = $cert + @{ SAMPLE_WORKER = $secrets.SAMPLE_WORKER }
    Invoke-SampleProcess @($dll,'worker') $worker
    Invoke-SampleProcess @($dll,'browser',$bootstrap) ($cert + @{ SAMPLE_PASSWORD = $secrets.SAMPLE_PASSWORD })
    Invoke-SampleProcess @($dll,'worker') $worker
} finally {
    foreach ($server in $servers) {
        if (!$server.HasExited) { $server.Kill($true); $server.WaitForExit() }
        $server.Dispose()
    }
    if (Test-Path -LiteralPath $run) {
        $actual = (Resolve-Path -LiteralPath $run).Path
        if ($actual -eq [IO.Path]::GetFullPath($run) -and (Split-Path $actual -Leaf) -match '^session-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $actual -Recurse -Force
        }
    }
    Pop-Location
}
