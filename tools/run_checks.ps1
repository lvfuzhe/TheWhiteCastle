param([switch]$SkipAssets)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location $projectRoot
try {
    dotnet run --project tests/WhiteCastle.Rules.Tests/WhiteCastle.Rules.Tests.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Rules tests failed.' }
    if (-not $SkipAssets) {
        python tools/verify_bga_assets.py
        if ($LASTEXITCODE -ne 0) { throw 'Asset verification failed.' }
    }
} finally { Pop-Location }
