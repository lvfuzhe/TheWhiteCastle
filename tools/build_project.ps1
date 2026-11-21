param(
    [ValidateSet('Windows','Mac','Android','Validate')][string]$Target,
    [string]$EnginePath
)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot 'build_project.py'
$buildArgs = @()
if ($Target) { $buildArgs += @('--target', $Target) }
if ($EnginePath) { $buildArgs += @('--editor', $EnginePath) }
$python = if (Get-Command python -ErrorAction SilentlyContinue) { 'python' } else { 'python3' }
& $python $build @buildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
