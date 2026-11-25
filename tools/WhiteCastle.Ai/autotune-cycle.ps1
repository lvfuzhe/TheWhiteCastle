[CmdletBinding()]
param(
    [ValidateSet('weak', 'strong')]
    [string]$Mode = 'strong',
    [ValidateSet('2', 'multi')]
    [string]$Players = '2',
    [ValidateRange(1, 64)]
    [int]$Jobs = 4,
    [ValidateRange(4, 100000)]
    [int]$Pairs = 96,
    [ValidateRange(0, 20000)]
    [int]$Iterations = 3200,
    [ValidateRange(0, 30000)]
    [int]$Milliseconds = 5000,
    [ValidateRange(1, 2147483647)]
    [int]$Seed = 67331,
    [switch]$ApplyEligible
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repoRoot 'tools/WhiteCastle.Ai/WhiteCastle.Ai.csproj'
$diagnostics = Join-Path $repoRoot 'Logs/ai-diagnostics'
$group = if ($Players -eq '2') { '2p' } else { 'multi' }
$tuningDirectory = Join-Path $repoRoot "Logs/ai-tuning/$Mode-$group"
$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$baselinePath = Join-Path $repoRoot "assets/Resources/AI/$Mode-$group.json"

if ($Mode -ne 'strong' -or $Players -ne '2') { throw 'The combined cycle currently supports --mode strong --players 2.' }
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw "AI project not found: $project" }
if (-not (Test-Path -LiteralPath $baselinePath -PathType Leaf)) { throw "Preset not found: $baselinePath" }
if ($Pairs % 2 -ne 0) { throw 'Pairs must be even.' }

New-Item -ItemType Directory -Force -Path $diagnostics | Out-Null
$baselineSnapshot = Join-Path $diagnostics "baseline-$Mode-$group-$timestamp.json"
Copy-Item -LiteralPath $baselinePath -Destination $baselineSnapshot
$startedUtc = (Get-Date).ToUniversalTime()

function Invoke-AiTool {
    param([Parameter(Mandatory)][string[]]$Arguments)
    Write-Host ('> dotnet run --project tools/WhiteCastle.Ai -c Release -- ' + ($Arguments -join ' '))
    Push-Location $repoRoot
    try {
        & dotnet run --project $project -c Release -- @Arguments
        if ($LASTEXITCODE -ne 0) { throw "WhiteCastle.Ai failed with exit code $LASTEXITCODE." }
    } finally { Pop-Location }
}

function NewestReport {
    Get-ChildItem -LiteralPath $tuningDirectory -Filter '*.json' -File |
        Where-Object { $_.LastWriteTimeUtc -ge $startedUtc } |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
}

Write-Host '[autotune-cycle 1/5] Freeze feature set and save baseline.'
Write-Host '[autotune-cycle 2/5] Run one fixed-seed deep tuning cycle without applying.'
Invoke-AiTool @('autotune','run','--mode',$Mode,'--players',$Players,'--quality','deep','--seed',$Seed,'--jobs',$Jobs,'--no-apply')

$reportFile = NewestReport
if ($null -eq $reportFile) { throw "No tuning report was created in $tuningDirectory." }
$report = $reportFile.FullName
$data = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
$candidateChanged = (($data.Incumbent | ConvertTo-Json -Compress -Depth 12) -ne ($data.Challenger | ConvertTo-Json -Compress -Depth 12))
$eligible = [bool]$data.EligibleToApply

Write-Host '[autotune-cycle 3/5] Collect reports and inspect apply gate.'
Invoke-AiTool @('autotune','collect','--limit','200')
Write-Host "Report=$report EligibleToApply=$eligible CandidateChanged=$candidateChanged Seed=$Seed"

$arenaReport = $null
$divergenceHtml = $null
if ($candidateChanged) {
    Write-Host '[autotune-cycle 4/5] Run same-seed swapped-seat arena.'
    Invoke-AiTool @('autotune','arena','--mode',$Mode,'--players',$Players,'--preset','current','--preset',"$report#challenger",'--pairs',$Pairs,'--iterations',$Iterations,'--milliseconds',$Milliseconds,'--seed',$Seed,'--jobs',$Jobs,'--budget','fixed')
    $arenaReport = Get-ChildItem -LiteralPath (Join-Path $repoRoot 'Logs/ai-preset-match') -Filter '*.json' -File |
        Where-Object { $_.LastWriteTimeUtc -ge $startedUtc } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($null -eq $arenaReport) { throw 'Arena did not produce a report.' }
    $arenaReport = $arenaReport.FullName
    Invoke-AiTool @('autotune','collect','--limit','200')
    Write-Host '[autotune-cycle 5/5] Generate divergence HTML for manual review.'
    $divergenceHtml = [IO.Path]::ChangeExtension($arenaReport, '.divergence.html')
    Invoke-AiTool @('autotune','diverge','--report',$arenaReport,'--output',$divergenceHtml)
} else {
    Write-Host '[autotune-cycle 4/5] No changed candidate, skip arena.'
    Write-Host '[autotune-cycle 5/5] Generate divergence HTML from the tuning report.'
    $divergenceHtml = [IO.Path]::ChangeExtension($report, '.divergence.html')
    Invoke-AiTool @('autotune','diverge','--report',$report,'--output',$divergenceHtml)
}

$applied = $false
if ($ApplyEligible -and $candidateChanged -and $eligible) {
    Invoke-AiTool @('apply',$report)
    $applied = $true
}

$manifest = [ordered]@{
    Version = 1; CreatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    Mode = $Mode; Players = $Players; Seed = $Seed; Jobs = $Jobs; Pairs = $Pairs
    Iterations = $Iterations; Milliseconds = $Milliseconds; BaselineSnapshot = $baselineSnapshot
    TuningReport = $report; ArenaReport = $arenaReport; DivergenceHtml = $divergenceHtml
    CandidateChanged = $candidateChanged; EligibleToApply = $eligible; Applied = $applied
}
$manifestPath = Join-Path $diagnostics "autotune-cycle-$timestamp.json"
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Host "Cycle manifest: $manifestPath"
Write-Host 'Fixed seed cycle complete. A new seed requires an explicit new invocation.'
