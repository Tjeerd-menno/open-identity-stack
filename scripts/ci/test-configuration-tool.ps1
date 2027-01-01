# Run from the repository root with the locally packed .NET tool installed.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tool = Join-Path $PWD 'artifacts/installed/ois'
$schema = Join-Path $PWD 'contracts/configuration/identity-v1.schema.json'
$sample = Get-Content -Raw 'contracts/configuration/examples/identity.json'

& $tool config --help
if ($LASTEXITCODE -ne 0) { throw 'Help failed.' }
foreach ($format in 'yaml', 'json') {
    $text = (& $tool config validate "contracts/configuration/examples/identity.$format" --json) -join "`n"
    if ($LASTEXITCODE -ne 0 -or $text.Trim() -cne $sample.Replace("`r`n", "`n").Trim()) { throw "Normalization failed for $format." }
    if (-not (Test-Json -Json $text -SchemaFile $schema)) { throw "Schema rejected $format." }
}

foreach ($overlay in 'staging.yaml', 'production.json') {
    $resolved = (& $tool config validate contracts/configuration/examples/identity.yaml --overlay "contracts/configuration/examples/$overlay" --json) -join "`n"
    $environment = [System.IO.Path]::GetFileNameWithoutExtension($overlay)
    if ($LASTEXITCODE -ne 0 -or !(Test-Json -Json $resolved -SchemaFile $schema)) { throw "Invalid overlay $overlay." }
    if (($resolved | ConvertFrom-Json).applications[0].redirectUris[0] -ne "https://$environment.example.test/callback") { throw "Wrong target for $overlay." }
}
$metadata = (& $tool config validate contracts/configuration/examples/metadata.yaml --json) -join "`n"
if ($LASTEXITCODE -ne 0 -or !(Test-Json -Json $metadata -SchemaFile $schema)) { throw 'Metadata validation failed.' }

$path = Join-Path $PWD 'artifacts/rejected.json'
$cases = @(
    $sample.Replace('openidentitystack.io/v1', 'openidentitystack.io/v2')
    $sample.Replace('orders:order:process', '*')
    $sample.Replace('SinglePage', 'MachineToMachine')
    $sample.Replace('orders-reader', ('r' * 101))
    $sample.Replace('Orders reader', ('R' * 101))
    $sample.Replace('"apiVersion":', '"password":"seeded-secret","apiVersion":')
)
try {
    foreach ($case in $cases) {
        if (Test-Json -Json $case -SchemaFile $schema -ErrorAction SilentlyContinue) { throw 'Schema accepted an invalid fixture.' }
        Set-Content -LiteralPath $path -Value $case
        $result = & $tool config validate $path 2>&1
        if ($LASTEXITCODE -ne 1 -or ($result -join '') -match 'seeded-secret') { throw 'Expected a redacted validation failure.' }
    }
}
finally {
    Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
}
exit 0
