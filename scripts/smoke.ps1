<#
.SYNOPSIS
    Launches the published NEXUS app and records whether it really started.

.DESCRIPTION
    Start-up is the one part of the UI that can be checked without a human looking at the
    screen, so this records: process alive after N seconds, main window title/handle,
    exit code if it died, whether the data directory and log file were created, and the tail
    of the log. A non-zero exit or an immediate death is reported as a failure.

    It never deletes or rewrites %LOCALAPPDATA%\NEXUS: it records state before and after.

.EXAMPLE
    ./scripts/smoke.ps1
    ./scripts/smoke.ps1 -AppDirectory dist -Seconds 25
#>
[CmdletBinding()]
param(
    [string]$AppDirectory = 'dist',
    [int]$Seconds = 20
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$appDir = if ([System.IO.Path]::IsPathRooted($AppDirectory)) { $AppDirectory } else { Join-Path $repo $AppDirectory }
$exe = Join-Path $appDir 'NEXUS.App.exe'

if (-not (Test-Path $exe)) {
    Write-Host "FAIL: $exe not found. Run: dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist" -ForegroundColor Red
    exit 1
}

$dataDir = Join-Path $env:LOCALAPPDATA 'NEXUS'
$logDir = Join-Path $dataDir 'logs'
$dataBefore = Test-Path (Join-Path $dataDir 'data\nexus.db')

Write-Host "Launching $exe ..." -ForegroundColor Cyan
$proc = Start-Process -FilePath $exe -WorkingDirectory $appDir -PassThru

Start-Sleep -Seconds $Seconds
$proc.Refresh()

$alive = -not $proc.HasExited
$title = if ($alive) { $proc.MainWindowTitle } else { '' }
$handle = if ($alive) { $proc.MainWindowHandle } else { 0 }

Write-Host ''
Write-Host ('Alive after {0}s : {1}' -f $Seconds, $alive)
if ($alive) {
    Write-Host ('Window title     : "{0}"' -f $title)
    Write-Host ('Window handle    : {0}' -f $handle)
} else {
    Write-Host ('Exit code        : {0}' -f $proc.ExitCode)
}

Write-Host ('DB existed before: {0}' -f $dataBefore)
Write-Host ('DB exists now    : {0}' -f (Test-Path (Join-Path $dataDir 'data\nexus.db')))

$latestLog = $null
if (Test-Path $logDir) {
    $latestLog = Get-ChildItem -Path $logDir -Filter '*.log' |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

if ($latestLog) {
    Write-Host ''
    Write-Host "Log tail ($($latestLog.Name)):" -ForegroundColor Cyan
    Get-Content -Path $latestLog.FullName -Tail 25
} else {
    Write-Host ''
    Write-Host 'No log file was written.' -ForegroundColor Yellow
}

if ($alive -and $handle -ne 0) {
    Write-Host ''
    Write-Host 'PASS: process alive with a top-level window.' -ForegroundColor Green
    Stop-Process -Id $proc.Id -Force
    Write-Host 'Process stopped by the smoke test.'
    exit 0
}

if ($alive) {
    Write-Host ''
    Write-Host 'PARTIAL: process alive but no top-level window after the wait.' -ForegroundColor Yellow
    Stop-Process -Id $proc.Id -Force
    exit 2
}

Write-Host ''
Write-Host 'FAIL: the process exited before the check.' -ForegroundColor Red
exit 1
