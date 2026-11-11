$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class FullscreenStartupCheck {
    [StructLayout(LayoutKind.Sequential)] public struct Rect {public int left,top,right,bottom;}
    [StructLayout(LayoutKind.Sequential)] public struct Monitor {public uint size;public Rect bounds,work;public uint flags;}
    public delegate bool WindowCallback(IntPtr window,IntPtr param);
    [DllImport("user32.dll")] public static extern bool EnumWindows(WindowCallback callback,IntPtr param);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] public static extern uint GetWindowLong(IntPtr window,int index);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr window,StringBuilder value,int length);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor,ref Monitor info);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr wparam,IntPtr lparam);
    public static IntPtr FindVisible(uint process) {
        IntPtr result=IntPtr.Zero;
        EnumWindows((window,param)=> {
            uint owner;GetWindowThreadProcessId(window,out owner);
            if(owner!=process || IsIconic(window)) return true;
            var name=new StringBuilder(256);GetClassName(window,name,256);
            if(name.ToString()!="UnityWndClass") return true;
            result=window;return false;
        },IntPtr.Zero);
        return result;
    }
}
'@
$outputDirectory = Join-Path $projectRoot 'Builds/Validation'
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$executable = Join-Path $projectRoot 'Builds/Windows/TheWhiteCastle.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build Windows before checking fullscreen startup.' }
if (Get-Process TheWhiteCastle -ErrorAction SilentlyContinue) { throw 'Close the running game before verifying startup.' }

# Reproduce the actual regression: a previous launch persisted windowed mode.
# Touch only existing display preferences and leave game data intact.
$displayKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Tabletop\The White Castle',$true)
if ($null -eq $displayKey) { throw 'Launch the game once to initialize display preferences before this check.' }
try {
    foreach ($preference in @(@('Screenmanager Fullscreen mode_h',3),@('Screenmanager Resolution Width_h',1280),@('Screenmanager Resolution Height_h',720),@('Screenmanager Resolution Use Native_h',0))) {
        $names = @($displayKey.GetValueNames() | Where-Object { $_.StartsWith($preference[0]) })
        if ($names.Count -ne 1) { throw "Display preference not found: $($preference[0])" }
        $displayKey.SetValue($names[0],[int]$preference[1],[Microsoft.Win32.RegistryValueKind]::DWord)
    }
} finally { $displayKey.Dispose() }

$reports = @()
foreach ($scenario in @('saved-windowed','relaunch-fullscreen')) {
    $logPath = Join-Path $outputDirectory "startup-$scenario.log"
    # Observe the requested interactive launch. No fullscreen or resolution overrides.
    $process = Start-Process -FilePath $executable -ArgumentList @('-logFile',('"'+$logPath+'"')) -WorkingDirectory $projectRoot -WindowStyle Normal -PassThru
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $samples = [Collections.Generic.List[object]]::new()
    $transitions = [Collections.Generic.List[object]]::new()
    $firstVisible = -1
    $firstFullscreen = -1
    $lastSignature = ''
    $lastWindow = [IntPtr]::Zero
    try {
        while ($timer.ElapsedMilliseconds -lt 30000) {
            if ($process.HasExited) { throw 'Player exited before startup observation completed.' }
            $window = [FullscreenStartupCheck]::FindVisible([uint32]$process.Id)
            if ($window -ne [IntPtr]::Zero) {
                $lastWindow = $window
                if ([FullscreenStartupCheck]::IsWindowVisible($window)) {
                    if ($firstVisible -lt 0) { $firstVisible = $timer.ElapsedMilliseconds }
                    $rect = [FullscreenStartupCheck+Rect]::new()
                    [void][FullscreenStartupCheck]::GetWindowRect($window,[ref]$rect)
                    $monitor = [FullscreenStartupCheck+Monitor]::new()
                    $monitor.size = [Runtime.InteropServices.Marshal]::SizeOf($monitor)
                    [void][FullscreenStartupCheck]::GetMonitorInfo([FullscreenStartupCheck]::MonitorFromWindow($window,2),[ref]$monitor)
                    $style = [FullscreenStartupCheck]::GetWindowLong($window,-16)
                    $fullscreen = $rect.left -eq $monitor.bounds.left -and $rect.top -eq $monitor.bounds.top -and $rect.right -eq $monitor.bounds.right -and $rect.bottom -eq $monitor.bounds.bottom -and ($style -band 0x00C40000) -eq 0
                    if ($fullscreen -and $firstFullscreen -lt 0) { $firstFullscreen = $timer.ElapsedMilliseconds }
                    $signature = "$($rect.left),$($rect.top),$($rect.right),$($rect.bottom),$style"
                    $sample = [pscustomobject]@{milliseconds=$timer.ElapsedMilliseconds;bounds=@($rect.left,$rect.top,$rect.right,$rect.bottom);fullscreen=$fullscreen}
                    $samples.Add($sample)
                    if ($signature -ne $lastSignature) { $transitions.Add($sample); $lastSignature=$signature }
                    if ($firstFullscreen -ge 0 -and $timer.ElapsedMilliseconds - $firstFullscreen -ge 5000 -and $samples.Count -ge 50) { break }
                }
            }
            Start-Sleep -Milliseconds 10
        }
        $failedAfterFullscreen = @($samples | Where-Object { $firstFullscreen -ge 0 -and $_.milliseconds -ge $firstFullscreen -and -not $_.fullscreen })
        $report = [pscustomobject]@{scenario=$scenario;passed=($firstFullscreen -ge 0 -and $failedAfterFullscreen.Count -eq 0 -and $samples.Count -ge 50);samples=$samples.Count;firstVisibleMilliseconds=$firstVisible;firstFullscreenMilliseconds=$firstFullscreen;transitions=$transitions.ToArray()}
        $reports += $report
        if (-not $report.passed) { throw "Fullscreen startup failed: $scenario" }
    } finally {
        if ($lastWindow -ne [IntPtr]::Zero) { [void][FullscreenStartupCheck]::PostMessage($lastWindow,0x0010,[IntPtr]::Zero,[IntPtr]::Zero) }
        if (-not $process.WaitForExit(30000)) { Stop-Process -Id $process.Id; $process.WaitForExit(); throw 'Startup player did not close normally.' }
        $reports | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $outputDirectory 'startup-window-result.json') -Encoding UTF8
    }
}
foreach ($report in $reports) {
    $logPath = Join-Path $outputDirectory "startup-$($report.scenario).log"
    $corrections = @(Select-String -LiteralPath $logPath -Pattern 'WHITE_CASTLE_STARTUP_FULLSCREEN:').Count
    if ($corrections -ne $(if ($report.scenario -eq 'saved-windowed') {1} else {0})) { throw "Unexpected display corrections: $($report.scenario): $corrections" }
    if (Select-String -LiteralPath $logPath -Pattern 'Exception|Missing artwork:' -Quiet) { throw "Startup runtime errors: $logPath" }
}
$reports | ConvertTo-Json -Depth 6
Write-Output 'WHITE_CASTLE_STARTUP_OK: saved windowed mode corrected; fullscreen relaunch needs no repeated switch.'
