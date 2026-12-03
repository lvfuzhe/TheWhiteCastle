[CmdletBinding()]
param(
    [ValidateSet('weak', 'strong')]
    [string]$Mode = 'strong',
    [ValidateSet('2', 'multi')]
    [string]$Players = '2',
    [ValidateRange(1, 64)]
    [int]$Jobs = 4,
    [ValidateRange(4, 10000)]
    [int]$Pairs = 8,
    [ValidateRange(0, 20000)]
    [int]$Iterations = 320,
    [ValidateRange(0, 100000)]
    [int]$Milliseconds = 4000,
    [ValidateRange(0, 2147483647)]
    [int]$Seed = 0,
    [string]$Group,
    [string]$SelectedReport,
    [string]$CandidatePreset,
    [switch]$ApplyEligible
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $repoRoot 'tools/WhiteCastle.Ai/WhiteCastle.Ai.csproj'
$diagnostics = Join-Path $repoRoot 'Logs/ai-diagnostics'
$playerGroup = '2p'
$baselinePreset = Join-Path $repoRoot "assets/Resources/AI/$Mode-$playerGroup.json"
$tuningDirectory = Join-Path $repoRoot "Logs/ai-tuning/$Mode-$playerGroup"
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N')

if ($Mode -ne 'strong' -or $Players -ne '2') {
    throw 'The combined cycle supports -Mode strong -Players 2.'
}
if ($Pairs % 2 -ne 0) { throw 'Pairs must be even.' }
if ($CandidatePreset -and -not $SelectedReport) { throw '-CandidatePreset requires -SelectedReport.' }
if ($Group -and $SelectedReport) { throw '-Group selects a new tuning cycle. A selected report already defines its candidates.' }
if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw "AI project not found: $project" }
if (-not (Test-Path -LiteralPath $baselinePreset -PathType Leaf)) { throw "Preset not found: $baselinePreset" }

function Invoke-AiTool {
    param([Parameter(Mandatory)][string[]]$Arguments)
    Write-Host ('> dotnet run --project ' + $project + ' -c Release -- ' + ($Arguments -join ' '))
    Push-Location $repoRoot
    try {
        & dotnet run --project $project -c Release -- @Arguments
        if ($LASTEXITCODE -ne 0) { throw "AI tool failed with exit code $LASTEXITCODE." }
    } finally { Pop-Location }
}

Write-Host '[autotune-cycle 1/5] Freeze features and save a baseline snapshot.'
New-Item -ItemType Directory -Force -Path $diagnostics | Out-Null
$baselineSnapshot = Join-Path $diagnostics "baseline-$Mode-$playerGroup-$runId.json"
Copy-Item -LiteralPath $baselinePreset -Destination $baselineSnapshot

Write-Host '[autotune-cycle 2/5] Search weights or read a selected tuning report.'
if ($SelectedReport) {
    $report = (Resolve-Path -LiteralPath $SelectedReport).Path
} else {
    if ($Seed -eq 0) { $Seed = Get-Random -Minimum 1 -Maximum 2147483647 }
    $report = Join-Path $tuningDirectory "autotune-$runId.json"
    $searchArguments = @('autotune', 'run', '--mode', $Mode, '--players', $Players, '--jobs', $Jobs,
        '--seed', $Seed, '--no-apply', '--output', $report)
    if ($Group) { $searchArguments += @('--group', $Group) }
    Invoke-AiTool $searchArguments
}

Write-Host '[autotune-cycle 3/5] Collect reports and inspect the application gate.'
$data = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
if ($data.Preset -ne "$Mode-$playerGroup" -or @($data.Players).Count -ne 1 -or $data.Players[0] -ne 2) { throw 'Report does not match strong/2p.' }
$tuningSeed = [int]$data.Seed
$tuningGroup = $data.Group
$arenaSeed = if ($Seed -gt 0) { $Seed } else { $tuningSeed }
$baselineJson = $data.Incumbent | ConvertTo-Json -Compress -Depth 12
$finalistJson = $data.Challenger | ConvertTo-Json -Compress -Depth 12
$hasFinal = @($data.Stages | Where-Object Name -eq 'final').Count -gt 0
$candidateChanged = $hasFinal -and $baselineJson -ne $finalistJson
$eligible = [bool]$data.EligibleToApply
$manualPreset = if ($CandidatePreset) { (Resolve-Path -LiteralPath $CandidatePreset).Path }
Invoke-AiTool @('autotune', 'collect', '--limit', '200')
Write-Host "Tuning report: $report"
if ($tuningGroup) { Write-Host "Tuning group: $tuningGroup" }
Write-Host "EligibleToApply=$eligible CandidateChanged=$candidateChanged TuningSeed=$tuningSeed"

$arenaReport = $null
$divergenceHtml = $null
$candidateList = $null
$applied = $false
if ($candidateChanged -or $manualPreset) {
    Write-Host '[autotune-cycle 4/5] Run the same-seed swapped-seat arena.'
    $referencePreset = if ($manualPreset) { $manualPreset } else { "$report#challenger" }
    $arenaReport = Join-Path $repoRoot "Logs/ai-preset-match/arena-$runId.json"
    Invoke-AiTool @('autotune', 'arena', '--preset', 'current', '--preset', $referencePreset,
        '--pairs', $Pairs, '--iterations', $Iterations, '--milliseconds', $Milliseconds,
        '--seed', $arenaSeed, '--jobs', $Jobs, '--output', $arenaReport,
        '--checkpoints', (Join-Path $repoRoot "Logs/ai-preset-match/checkpoints-$runId"))
    if (-not (Test-Path -LiteralPath $arenaReport -PathType Leaf)) { throw 'Arena did not produce a report.' }

    Write-Host '[autotune-cycle 5/5] Generate the divergence report.'
    $divergenceHtml = [IO.Path]::ChangeExtension($arenaReport, '.divergence.html')
    Invoke-AiTool @('autotune', 'diverge', '--report', $arenaReport, '--output', $divergenceHtml)
    if (-not (Test-Path -LiteralPath $divergenceHtml -PathType Leaf)) { throw 'Divergence report was not written.' }
    if ($ApplyEligible -and $eligible -and $candidateChanged -and -not $manualPreset) {
        Invoke-AiTool @('apply', $report)
        $applied = $true
    }
} else {
    Write-Host '[autotune-cycle 4/5] Export trials for manual selection.'
    $rows = [System.Collections.Generic.List[object]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new()
    [void]$seen.Add($baselineJson)
    foreach ($entry in @($data.Stages | ForEach-Object { $_.Results })) {
        $preset = $entry.A
        if ($null -ne $preset -and $seen.Add(($preset | ConvertTo-Json -Compress -Depth 12))) {
            [void]$rows.Add([ordered]@{ Id = $rows.Count; Trial = $entry.NameA; Score = $entry.Summary.PairedReward; Preset = $preset })
        }
    }
    $listPath = Join-Path $diagnostics "candidate-list-$runId.json"
    [ordered]@{ Version = 1; Report = $report; Group = $tuningGroup; Candidates = $rows.ToArray() } |
        ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $listPath -Encoding UTF8
    $listHtml = [IO.Path]::ChangeExtension($listPath, '.html')
    $table = foreach ($row in $rows) {
        $trial = [Net.WebUtility]::HtmlEncode([string]$row.Trial)
        $presetJson = [Net.WebUtility]::HtmlEncode(($row.Preset | ConvertTo-Json -Depth 12))
        "<tr><td>$($row.Id)</td><td>$trial</td><td>$($row.Score)</td><td><pre>$presetJson</pre></td></tr>"
    }
    @('<!doctype html><meta charset="utf-8"><title>AI candidates</title><h1>AI candidates</h1>',
        "<p>Group: $([Net.WebUtility]::HtmlEncode([string]$tuningGroup))</p>",
        '<table><tr><th>ID</th><th>Trial</th><th>Score</th><th>Preset</th></tr>', $table, '</table>') |
        Set-Content -LiteralPath $listHtml -Encoding UTF8
    $candidateList = @($listPath, $listHtml)
    Write-Host "Candidate list: $listPath"
    Write-Host "Candidate HTML: $listHtml"
    Write-Host '[autotune-cycle 5/5] Pending candidate selection. Resume with -SelectedReport and -CandidatePreset.'
}

$manifestPath = Join-Path $diagnostics "autotune-cycle-$runId.json"
[ordered]@{
    Version = 1; CreatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    Mode = $Mode; Players = $Players; Jobs = $Jobs; Pairs = $Pairs
    Iterations = $Iterations; Milliseconds = $Milliseconds
    BaselinePreset = $baselinePreset; BaselineSnapshot = $baselineSnapshot
    TuningReport = $report; TuningSeed = $tuningSeed; Group = $tuningGroup
    ArenaReport = $arenaReport; ArenaSeed = $(if ($arenaReport) { $arenaSeed })
    DivergenceHtml = $divergenceHtml; CandidateList = $candidateList; CandidatePreset = $manualPreset
    CandidateChanged = $candidateChanged; EligibleToApply = $eligible; Applied = $applied
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Host "Cycle manifest: $manifestPath"
