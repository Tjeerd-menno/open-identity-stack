[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$feed = "$repo/artifacts/integrations"
$build = "$repo/src/frontend-packages/integrations"
$spa = "$PSScriptRoot/spa"
$consumer = "$PSScriptRoot/Consumer"
$null = New-Item -ItemType Directory -Force -Path $feed
$flags = @('--ignore-scripts', '--no-audit', '--no-fund')
$restore = @()
if ($Offline) {
    $flags += '--offline'
    $restore += '-p:NuGetAudit=false'
}
Push-Location $repo
try {
    foreach ($id in 'Admin.Client','AspNetCore','Client','Testing') {
        dotnet pack "src/OpenIdentityStack.$id" -c Release -o $feed -m:1 -p:UseSharedCompilation=false @restore
        Get-Item "$feed/OpenIdentityStack.$id.1.0.0.nupkg" | ForEach-Object Name
    }
    # Force extraction of our packages into a fresh consumer cache, even on repeat runs.
    $cache = Join-Path $feed ([Guid]::NewGuid().ToString('N'))
    if ($Offline) {
        $fallback = ((dotnet nuget locals global-packages --list) -replace '^global-packages: ', '').TrimEnd('\','/')
        $restore += "-p:RestoreFallbackFolders=$fallback"
    }
    dotnet restore $consumer --configfile "$PSScriptRoot/NuGet.config" --packages $cache @restore -m:1
    dotnet build $consumer --no-restore -p:UseSharedCompilation=false -m:1
    npm --prefix $build ci @flags
    npm --prefix $build run build
    npm --prefix $build run type-check
    npm --prefix $build run lint
    npm --prefix $build test
    foreach ($package in 'client','react') {
        npm --cache "$feed/npm" pack "$build/$package" --pack-destination $feed @flags
    }
    npm --prefix $spa ci @flags
    npm --cache "$feed/npm" --prefix $spa install --no-save @flags "$feed/openidentitystack-client-1.0.0.tgz" "$feed/openidentitystack-react-1.0.0.tgz"
    npm --prefix $spa run build
    # Compare this packaged client with this checkout's API, not a release baseline.
    $previousOutput = $env:OIS_ADMIN_OPENAPI_OUTPUT
    try {
        $env:OIS_ADMIN_OPENAPI_OUTPUT = Join-Path $cache 'admin-api.json'
        dotnet build tests/OpenIdentityStack.Api.Tests -m:1 -p:UseSharedCompilation=false @restore
        dotnet test --test-modules "tests/OpenIdentityStack.Api.Tests/bin/Debug/net11.0/OpenIdentityStack.Api.Tests.dll" --no-build --no-restore -- --filter-class OpenIdentityStack.Api.Tests.Admin.AdminOpenApiExportTests
        if (!(Test-Path -LiteralPath $env:OIS_ADMIN_OPENAPI_OUTPUT -PathType Leaf)) {
            throw 'The current Admin API contract was not exported.'
        }
        dotnet "$consumer/bin/Debug/net11.0/Consumer.dll" check
    } finally {
        $env:OIS_ADMIN_OPENAPI_OUTPUT = $previousOutput
    }
} finally {
    Pop-Location
}
