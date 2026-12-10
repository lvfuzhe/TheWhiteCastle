param([int]$TimeoutSeconds = 900)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$executable = Join-Path $projectRoot 'Builds/Windows/TheWhiteCastle.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build Windows first using tools/build_project.ps1.' }
$outputDirectory = Join-Path $projectRoot 'Builds/Validation'
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$logPath = Join-Path $outputDirectory 'player-smoke.log'
$result = Join-Path $outputDirectory 'smoke-result.txt'
if (Test-Path -LiteralPath $result) { Remove-Item -LiteralPath $result }
$arguments = @('-whiteCastleSmoke','-screen-fullscreen','0','-screen-width','3840','-screen-height','2160','-logFile',('"' + $logPath + '"'))
# Unity persists command-line window settings too. Preserve only its display values;
# running validation must not leave the production game configured as windowed.
$displayKeyPath = 'Software\Tabletop\The White Castle'
$savedDisplay = @{}
$displayKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($displayKeyPath)
if ($null -ne $displayKey) {
    try {
        foreach ($name in $displayKey.GetValueNames()) {
            if ($name.StartsWith('Screenmanager ')) {
                $savedDisplay[$name] = @{ value=$displayKey.GetValue($name); kind=$displayKey.GetValueKind($name) }
            }
        }
    } finally { $displayKey.Dispose() }
}
try {
    $process = Start-Process -FilePath $executable -ArgumentList $arguments -WorkingDirectory $projectRoot -WindowStyle Hidden -PassThru
    # Includes all starting cards, workstations, stacks, bridge confirmations and a full match.
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) { Stop-Process -Id $process.Id; $process.WaitForExit(); throw 'Player smoke timed out. See Builds/Validation/player-smoke.log.' }
    if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $result)) { throw "Smoke failed. See $logPath" }
    if (Select-String -LiteralPath $logPath -Pattern '(?i)exception|Missing artwork:|NullReference|InvalidOperation' -Quiet) { throw "Runtime errors detected. See $logPath" }
    Get-Content -LiteralPath $result
    Write-Output "Screenshots and logs: $outputDirectory"
} finally {
    $displayKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($displayKeyPath)
    try {
        foreach ($name in $displayKey.GetValueNames()) {
            if ($name.StartsWith('Screenmanager ') -and -not $savedDisplay.ContainsKey($name)) { $displayKey.DeleteValue($name) }
        }
        foreach ($entry in $savedDisplay.GetEnumerator()) { $displayKey.SetValue($entry.Key,$entry.Value.value,$entry.Value.kind) }
    } finally { $displayKey.Dispose() }
}
