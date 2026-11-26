[CmdletBinding()]
param(
    [ValidateSet('weak', 'strong')]
    [string]$Mode = 'strong',
    [ValidateSet('2', 'multi')]
    [string]$Players = '2',
    [ValidateRange(1, 64)]
    [int]$Jobs = 4,
    [ValidateRange(4, 100000)]
    [int]$Pairs = 8,
    [ValidateRange(0, 20000)]
    [int]$Iterations = 320,
    [ValidateRange(0, 30000)]
    [int]$Milliseconds = 0,
    [ValidateRange(0, 2147483647)]
    [int]$Seed = 0,

    [string]$SelectedReport,

    [string]$CandidatePreset,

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
if ($CandidatePreset -and -not $SelectedReport) { throw '-CandidatePreset requires -SelectedReport.' }

function Invoke-AiTool {
    param([Parameter(Mandatory)][string[]]$Arguments)
    Write-Host ('> dotnet run --project tools/WhiteCastle.Ai -c Release -- ' + ($Arguments -join ' '))
    Push-Location $repoRoot
    try {
        & dotnet run --project $project -c Release -- @Arguments
        if ($LASTEXITCODE -ne 0) { throw "WhiteCastle.Ai failed with exit code $LASTEXITCODE." }
    } finally { Pop-Location }
}

function Export-CandidateList {
    param([Parameter(Mandatory)]$ReportObject, [Parameter(Mandatory)][string]$ReportPath)
    $rows = [System.Collections.Generic.List[object]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new()
    [void]$seen.Add(($ReportObject.Incumbent | ConvertTo-Json -Compress -Depth 12))
    foreach ($stage in @($ReportObject.Stages)) {
        foreach ($result in @($stage.Results)) {
            if ($null -ne $result.A -and $seen.Add(($result.A | ConvertTo-Json -Compress -Depth 12))) {
                [void]$rows.Add([ordered]@{ Id = $rows.Count; Stage = $stage.Name; Name = $result.NameA; Summary = $result.Summary; Preset = $result.A })
            }
        }
    }
    $listPath = Join-Path $diagnostics "candidate-list-$timestamp.json"
    [ordered]@{ Version = 1; Report = $ReportPath; Candidates = $rows } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $listPath -Encoding UTF8
    $htmlPath = [IO.Path]::ChangeExtension($listPath, '.html')
    $table = $rows | ForEach-Object { '<tr><td>' + $_.Id + '</td><td>' + $_.Stage + '</td><td>' + $_.Name + '</td><td><pre>' + [System.Net.WebUtility]::HtmlEncode(($_.Preset | ConvertTo-Json -Depth 12)) + '</pre></td></tr>' }
    @("<!doctype html><meta charset='utf-8'><title>White Castle AI candidates</title><style>body{font:15px system-ui;background:#182126;color:#e9f0f2;padding:24px}table{border-collapse:collapse;width:100%}td,th{border:1px solid #53636e;padding:8px;vertical-align:top}pre{white-space:pre-wrap}</style><h1>候选列表</h1><p>将选中的 Preset 导出为 JSON 后使用 -CandidatePreset 继续步骤 4。</p><table><tr><th>ID</th><th>阶段</th><th>候选</th><th>Preset</th></tr>", $table, '</table>') | Set-Content -LiteralPath $htmlPath -Encoding UTF8
    Write-Host "Candidate list: $listPath"
    Write-Host "Candidate HTML: $htmlPath"
    return @($listPath, $htmlPath)
}

Write-Host '[autotune-cycle 1/5] Freeze feature set and save baseline.'
Write-Host '[autotune-cycle 2/5] Run one fixed-seed deep tuning cycle without applying.'
if ($SelectedReport) {
    if (-not (Test-Path -LiteralPath $SelectedReport -PathType Leaf)) { throw "Tuning report not found: $SelectedReport" }
    $report = (Resolve-Path -LiteralPath $SelectedReport).Path
} else {
    if ($Seed -eq 0) { $Seed = Get-Random -Minimum 1 -Maximum 2147483647 }
    $report = Join-Path $tuningDirectory "autotune-$timestamp-$([Guid]::NewGuid().ToString('N')).json"
    Invoke-AiTool @('autotune','run','--mode',$Mode,'--players',$Players,'--jobs',$Jobs,'--seed',$Seed,'--no-apply','--output',$report)
}
$data = Get-Content -LiteralPath $report -Raw -Encoding UTF8 | ConvertFrom-Json
if ($data.Preset -ne "$Mode-$group" -or @($data.Players).Count -ne 1 -or $data.Players[0] -ne 2) { throw 'Report does not match strong/2p.' }
$tuningSeed = [int]$data.Seed
$arenaSeed = if ($Seed -gt 0) { $Seed } else { $tuningSeed }
$hasFinal = @($data.Stages | Where-Object Name -eq 'final').Count -gt 0
$candidateChanged = $hasFinal -and (($data.Incumbent | ConvertTo-Json -Compress -Depth 12) -ne ($data.Challenger | ConvertTo-Json -Compress -Depth 12))
$candidatePresetResolved = if ($CandidatePreset) { if (-not (Test-Path -LiteralPath $CandidatePreset -PathType Leaf)) { throw "Candidate preset not found: $CandidatePreset" }; (Resolve-Path -LiteralPath $CandidatePreset).Path } else { $null }
$eligible = [bool]$data.EligibleToApply

Write-Host '[autotune-cycle 3/5] Collect reports and inspect apply gate.'
Invoke-AiTool @('autotune','collect','--limit','200')
Write-Host "Report=$report EligibleToApply=$eligible CandidateChanged=$candidateChanged TuningSeed=$tuningSeed ArenaSeed=$arenaSeed"

$arenaReport = $null
$divergenceHtml = $null
$candidateList = $null
if ($candidateChanged -or $candidatePresetResolved) {
    Write-Host '[autotune-cycle 4/5] Run same-seed swapped-seat arena.'
    $referencePreset = if ($candidatePresetResolved) { $candidatePresetResolved } else { "$report#challenger" }
    $arenaReport = Join-Path $repoRoot "Logs/ai-preset-match/arena-$timestamp-$([Guid]::NewGuid().ToString('N')).json"
    Invoke-AiTool @('autotune','arena','--mode',$Mode,'--players',$Players,'--preset','current','--preset',$referencePreset,'--pairs',$Pairs,'--iterations',$Iterations,'--milliseconds',$Milliseconds,'--seed',$arenaSeed,'--jobs',$Jobs,'--budget','fixed','--output',$arenaReport)
    if (-not (Test-Path -LiteralPath $arenaReport -PathType Leaf)) { throw 'Arena did not produce a report.' }
    Invoke-AiTool @('autotune','collect','--limit','200')
    Write-Host '[autotune-cycle 5/5] Generate divergence HTML for manual review.'
    $divergenceHtml = [IO.Path]::ChangeExtension($arenaReport, '.divergence.html')
    Invoke-AiTool @('autotune','diverge','--report',$arenaReport,'--output',$divergenceHtml)
} else {
    Write-Host '[autotune-cycle 4/5] No final candidate, export stage candidates for manual selection.'
    $candidateList = Export-CandidateList $data $report
    Write-Host '[autotune-cycle 5/5] Rerun with -SelectedReport and -CandidatePreset to continue arena and divergence diagnosis.'
}

$applied = $false
if ($ApplyEligible -and $candidateChanged -and $eligible -and -not $candidatePresetResolved) {
    Invoke-AiTool @('apply',$report)
    $applied = $true
}

$manifest = [ordered]@{
    Version = 1; CreatedUtc = (Get-Date).ToUniversalTime().ToString('o')
    Mode = $Mode; Players = $Players; TuningSeed = $tuningSeed; ArenaSeed = $(if ($arenaReport) { $arenaSeed }); Jobs = $Jobs; Pairs = $Pairs
    Iterations = $Iterations; Milliseconds = $Milliseconds; BaselineSnapshot = $baselineSnapshot
    TuningReport = $report; ArenaReport = $arenaReport; DivergenceHtml = $divergenceHtml
    CandidateList = $candidateList
    CandidateChanged = $candidateChanged; EligibleToApply = $eligible; Applied = $applied
}
$manifestPath = Join-Path $diagnostics "autotune-cycle-$timestamp.json"
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Host "Cycle manifest: $manifestPath"
Write-Host 'Fixed seed cycle complete. A new seed requires an explicit new invocation.'
