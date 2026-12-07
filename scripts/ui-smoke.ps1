<#
.SYNOPSIS
    Navigates every NEXUS page in a running instance and records what rendered.

.DESCRIPTION
    Launches the published app, finds its window, then selects each navigation destination
    through UI Automation, waits for the page to settle, captures the window as a PNG and
    dumps the visible text. Afterwards it reports any unhandled exception that reached the
    application log.

    This is the closest thing to a desktop test that can run unattended. A rendered window
    and per-page text prove the XAML loaded and the page's view model produced content; they
    do not replace a human looking at layout, and the PNGs are evidence, not a verdict.

    Exit codes: 0 all pages visited with no logged exception, 1 window never appeared,
    2 not every page could be selected, 3 UI Automation unavailable.

.EXAMPLE
    ./scripts/ui-smoke.ps1
    ./scripts/ui-smoke.ps1 -AppDirectory dist -PageSettleSeconds 3
#>
[CmdletBinding()]
param(
    [string]$AppDirectory = 'dist',
    [string]$OutputDirectory = 'artifacts/ui',
    [int]$StartupTimeoutSeconds = 25,
    [int]$PageSettleSeconds = 3
)

$ErrorActionPreference = 'Stop'

try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
} catch {
    Write-Host "UI Automation is unavailable: $($_.Exception.Message)" -ForegroundColor Red
    exit 3
}

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class NexusWindowCapture
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
}
"@

$repo = Split-Path -Parent $PSScriptRoot
$appDir = if ([System.IO.Path]::IsPathRooted($AppDirectory)) { $AppDirectory } else { Join-Path $repo $AppDirectory }
$exe = Join-Path $appDir 'NEXUS.App.exe'
if (-not (Test-Path $exe)) {
    Write-Host "FAIL: $exe not found." -ForegroundColor Red
    exit 1
}

$outDir = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $repo $OutputDirectory }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$report = Join-Path $outDir 'report.txt'
Set-Content -Path $report -Value "NEXUS UI smoke - $((Get-Date).ToUniversalTime().ToString('o'))"

$pages = @(
    @{ Name = 'Dashboard';        Tag = 'dashboard' },
    @{ Name = 'Network Booster';  Tag = 'network' },
    @{ Name = 'Gaming Center';    Tag = 'gaming' },
    @{ Name = 'System Optimizer'; Tag = 'optimizer' },
    @{ Name = 'Hardware Monitor'; Tag = 'hardware' },
    @{ Name = 'Driver Manager';   Tag = 'drivers' },
    @{ Name = 'Uninstaller';      Tag = 'uninstaller' },
    @{ Name = 'Security Center';  Tag = 'security' },
    @{ Name = 'Settings';         Tag = 'settings' }
)

$logDir = Join-Path $env:LOCALAPPDATA 'NEXUS\logs'

Write-Host "Launching $exe ..." -ForegroundColor Cyan
$proc = Start-Process -FilePath $exe -WorkingDirectory $appDir -PassThru

$deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
$handle = [IntPtr]::Zero
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    $proc.Refresh()
    if ($proc.HasExited) {
        Write-Host "FAIL: the app exited during startup with code $($proc.ExitCode)." -ForegroundColor Red
        exit 1
    }
    if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $proc.MainWindowHandle; break }
}

if ($handle -eq [IntPtr]::Zero) {
    Write-Host 'FAIL: no main window appeared within the timeout.' -ForegroundColor Red
    Stop-Process -Id $proc.Id -Force
    exit 1
}

Add-Content -Path $report -Value "Window handle: $handle"
Write-Host "Window handle: $handle" -ForegroundColor Green

$root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
if ($null -eq $root) {
    Write-Host 'FAIL: the window could not be inspected through UI Automation.' -ForegroundColor Red
    Stop-Process -Id $proc.Id -Force
    exit 2
}

function Save-WindowShot([string]$path) {
    $rect = New-Object NexusWindowCapture+RECT
    if (-not [NexusWindowCapture]::GetWindowRect($handle, [ref]$rect)) { return $false }
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return $false }

    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    try {
        # PW_RENDERFULLCONTENT (2) is required for DirectComposition content such as WinUI 3.
        $ok = [NexusWindowCapture]::PrintWindow($handle, $hdc, 2)
    } finally {
        $graphics.ReleaseHdc($hdc)
        $graphics.Dispose()
    }
    if (-not $ok) { $bitmap.Dispose(); return $false }
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return $true
}

$visited = 0
$failed = @()

foreach ($page in $pages) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $page.Name)
    $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)

    if ($null -eq $element) {
        $failed += "$($page.Name): navigation item not found"
        Write-Host "  ! $($page.Name): item not found" -ForegroundColor Yellow
        continue
    }

    $pattern = $null
    $selected = $false
    if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
        $pattern.Select()
        $selected = $true
    } elseif ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
        $selected = $true
    }

    if (-not $selected) {
        $failed += "$($page.Name): no selection or invoke pattern"
        Write-Host "  ! $($page.Name): not selectable" -ForegroundColor Yellow
        continue
    }

    Start-Sleep -Seconds $PageSettleSeconds
    $proc.Refresh()
    if ($proc.HasExited) {
        $failed += "$($page.Name): the app exited after selecting the page (code $($proc.ExitCode))"
        Write-Host "  ! $($page.Name): app exited" -ForegroundColor Red
        break
    }

    $visited++

    $textCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)
    $names = @()
    foreach ($t in $texts) {
        $value = $t.Current.Name
        if (-not [string]::IsNullOrWhiteSpace($value)) { $names += $value }
    }
    $sample = ($names | Select-Object -Unique | Select-Object -First 25) -join ' | '

    $shot = Join-Path $outDir ("{0:D2}-{1}.png" -f $visited, $page.Tag)
    $captured = Save-WindowShot $shot

    Add-Content -Path $report -Value ''
    Add-Content -Path $report -Value "=== $($page.Name) ==="
    Add-Content -Path $report -Value ("text elements : {0}" -f $names.Count)
    Add-Content -Path $report -Value ("screenshot    : {0}" -f $(if ($captured) { (Split-Path $shot -Leaf) } else { 'capture failed' }))
    Add-Content -Path $report -Value ("text          : {0}" -f $sample)

    Write-Host ("  + {0}: {1} text elements, screenshot {2}" -f $page.Name, $names.Count, $(if ($captured) { 'ok' } else { 'failed' }))
}

Start-Sleep -Milliseconds 500
$proc.Refresh()
$exitedCleanly = $proc.HasExited
if (-not $exitedCleanly) {
    Stop-Process -Id $proc.Id -Force
    Start-Sleep -Milliseconds 800
}

# Any unhandled exception the app logged while pages were being visited is a failure.
$logAfter = @()
if (Test-Path $logDir) { $logAfter = Get-ChildItem $logDir -Filter '*.log' }
$errors = @()
foreach ($file in $logAfter) {
    $errorLines = Select-String -Path $file.FullName -Pattern 'ERROR' -SimpleMatch -ErrorAction SilentlyContinue
    foreach ($line in $errorLines) { $errors += $line.Line }
}

Add-Content -Path $report -Value ''
Add-Content -Path $report -Value ("pages visited : {0} of {1}" -f $visited, $pages.Count)
Add-Content -Path $report -Value ("log errors    : {0}" -f $errors.Count)
foreach ($line in $errors) { Add-Content -Path $report -Value ("  " + $line) }

Write-Host ''
Write-Host ("Pages visited: {0} of {1}" -f $visited, $pages.Count)
Write-Host ("Log errors   : {0}" -f $errors.Count)

if ($errors.Count -gt 0) {
    Write-Host 'FAIL: the application logged an error while pages were visited.' -ForegroundColor Red
    exit 2
}

if ($failed.Count -gt 0) {
    Write-Host 'FAIL: some pages could not be visited:' -ForegroundColor Red
    $failed | ForEach-Object { Write-Host "  - $_" }
    exit 2
}

Write-Host 'PASS: every page was selected and rendered without a logged error.' -ForegroundColor Green
exit 0
