param(
    [ValidateSet('Windows','Android','Validate')][string]$Target = 'Windows',
    [string]$EnginePath = 'C:\Program Files\Tuanjie 2022.3.61t14\Editor\Tuanjie.exe'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not (Test-Path -LiteralPath $EnginePath)) { throw "Engine not found. Pass -EnginePath: $EnginePath" }
$resourceSetup = Join-Path $PSScriptRoot 'setup_textmeshpro_resources.py'
python $resourceSetup --editor $EnginePath
if ($LASTEXITCODE -ne 0) { throw 'TextMeshPro essential asset setup failed.' }
$outputDirectory = Join-Path $projectRoot 'Builds/Validation'
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
$method = if ($Target -eq 'Validate') { 'Validate' } else { "Build$Target" }
$logName = if ($Target -eq 'Android') { 'unity-android-build.log' } else { 'unity-build.log' }
$logPath = Join-Path $outputDirectory $logName
$engineArgs = @('-batchmode','-nographics','-projectPath',('"' + $projectRoot + '"'),'-executeMethod',"WhiteCastle.Editor.WhiteCastleProject.$method",'-quit','-logFile',('"' + $logPath + '"'))
if ($Target -eq 'Android') { $engineArgs += @('-buildTarget','Android') }
$process = Start-Process -FilePath $EnginePath -ArgumentList $engineArgs -WindowStyle Hidden -PassThru
# Wait for the editor itself; Gradle and device-discovery helpers may outlive it.
$process.WaitForExit()
$process.Refresh()
if ($process.ExitCode -ne 0) { throw "Engine exited $($process.ExitCode). See $logPath" }
$marker = if ($Target -eq 'Validate') { 'WHITE_CASTLE_VALIDATION_OK' } elseif ($Target -eq 'Windows') { 'WHITE_CASTLE_BUILD_OK' } else { 'WHITE_CASTLE_ANDROID_BUILD_OK' }
if (-not (Select-String -LiteralPath $logPath -Pattern $marker -Quiet)) { throw "Validation marker missing. See $logPath" }
Write-Output "Success: $Target. Log: $logPath"
