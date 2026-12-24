<#
.SYNOPSIS
    Runs the VALIDATION.md checks that can be driven through UI Automation and records the evidence.

.DESCRIPTION
    Launches the published NEXUS app on a Windows desktop where unsigned builds load (a clean VM
    or the GitHub Actions windows-latest runner), drives the pages and operations listed in
    VALIDATION.md through UI Automation, and writes:

      report.txt           every observation, in order
      checks.md            one row per check with the observed result and evidence
      machine.txt          OS, elevation, physical disks and video controllers of the machine
      NN-<page>.png        a screenshot of each page and of key steps

    The script never reports a check as passed because it was not observed: anything it could
    not reach is recorded as Partial or Not verified.

    Exit codes: 0 every executed section completed with no 'Fail' row (Partial and Not verified
    rows may remain), 1 the app did not start, 2 at least one check failed, 3 UI Automation is
    unavailable.

.EXAMPLE
    ./scripts/ui-validation.ps1 -AppDirectory dist -OutputDirectory artifacts/validation
#>
[CmdletBinding()]
param(
    [string]$AppDirectory = 'dist',
    [string]$OutputDirectory = 'artifacts/validation',
    [int]$StartupTimeoutSeconds = 35
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Windows.Forms
} catch {
    Write-Host "UI Automation is unavailable: $($_.Exception.Message)"
    exit 3
}

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class NexusValidationNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);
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
$checksFile = Join-Path $outDir 'checks.md'
$machineFile = Join-Path $outDir 'machine.txt'
Set-Content -Path $report -Value ("NEXUS UI validation - " + (Get-Date).ToUniversalTime().ToString('o')) -Encoding UTF8

$dataDir = Join-Path $env:LOCALAPPDATA 'NEXUS'
$dbPath = Join-Path $dataDir 'data\nexus.db'
$logDir = Join-Path $dataDir 'logs'

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

$script:app = $null
$script:results = New-Object System.Collections.ArrayList
$script:diskRows = @()
$script:videoInfo = @()

function Write-Report([string]$text) {
    Add-Content -Path $report -Value $text -Encoding UTF8
    Write-Host $text
}

function Write-Section([string]$title) {
    Write-Report ''
    Write-Report "=== $title ==="
}

function Add-Check([string]$id, [string]$check, [string]$result, [string]$evidence) {
    $single = ($evidence -replace '\s*\r?\n\s*', ' / ').Trim()
    [void]$script:results.Add([pscustomobject]@{ Id = $id; Check = $check; Result = $result; Evidence = $single })
    Write-Report ("CHECK {0} [{1}] {2} - {3}" -f $id, $result, $check, $single)
}

function First-Match($texts, [string]$pattern) {
    foreach ($t in @($texts)) {
        if ($null -ne $t -and $t -match $pattern) { return $t }
    }
    return $null
}

function All-Matches($texts, [string]$pattern) {
    $out = @()
    foreach ($t in @($texts)) {
        if ($null -ne $t -and $t -match $pattern) { $out += $t }
    }
    return $out
}

function Get-Missing($texts, [string[]]$required) {
    $joined = (@($texts) -join "`n")
    $missing = @()
    foreach ($r in $required) { if ($joined -notmatch $r) { $missing += $r } }
    return $missing
}

function Get-DesktopTexts([int]$processId) {
    $names = @()
    try {
        $c1 = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
        $c2 = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text)
        $cond = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($c1, $c2))
        $found = $AE::RootElement.FindAll($TS::Descendants, $cond)
        foreach ($t in $found) {
            try {
                $n = $t.Current.Name
                if (-not [string]::IsNullOrWhiteSpace($n)) { $names += $n }
            } catch {}
        }
    } catch {}
    return @($names | Select-Object -Unique)
}

# Text from the main window and from every popup window the process owns (dialogs are popups).
function Get-AllProcessTexts {
    $all = @()
    $all += @(Get-Texts (Get-Root))
    if ($null -ne $script:app) { $all += @(Get-DesktopTexts $script:app.Id) }
    return @($all | Select-Object -Unique)
}

function Wait-ForProcessText {
    param([string]$Pattern, [int]$TimeoutSeconds = 10)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        foreach ($t in @(Get-AllProcessTexts)) {
            if ($t -match $Pattern) { return $t }
        }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

# ---------------------------------------------------------------- application control

function Start-Nexus {
    $script:app = Start-Process -FilePath $exe -WorkingDirectory $appDir -PassThru
    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        try {
            $script:app.Refresh()
            if ($script:app.HasExited) { return $false }
            if ($script:app.MainWindowHandle -ne [IntPtr]::Zero) {
                Start-Sleep -Milliseconds 800
                return $true
            }
        } catch {
            return $false
        }
    }
    return $false
}

function Stop-Nexus {
    if ($null -eq $script:app) { return }
    try {
        $script:app.Refresh()
        if (-not $script:app.HasExited) {
            $root = Get-Root
            if ($null -ne $root) {
                $wp = $null
                if ($root.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$wp)) {
                    $wp.Close()
                }
            }
            $deadline = (Get-Date).AddSeconds(12)
            while ((Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 400
                $script:app.Refresh()
                if ($script:app.HasExited) { break }
            }
            if (-not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force -ErrorAction SilentlyContinue }
        }
    } catch {
        try { Stop-Process -Id $script:app.Id -Force -ErrorAction SilentlyContinue } catch {}
    }
    Start-Sleep -Milliseconds 1200
}

# ---------------------------------------------------------------- UIA helpers

function Get-Root {
    if ($null -eq $script:app) { return $null }
    try {
        $script:app.Refresh()
        if ($script:app.HasExited) { return $null }
        $handle = $script:app.MainWindowHandle
        if ($handle -eq [IntPtr]::Zero) { return $null }
        return $AE::FromHandle($handle)
    } catch {
        return $null
    }
}

function Find-ByName($root, [string]$name) {
    if ($null -eq $root) { return $null }
    try {
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
        return $root.FindFirst($TS::Descendants, $cond)
    } catch {
        return $null
    }
}

function Get-ElementsOfType($root, $controlType) {
    if ($null -eq $root) { return @() }
    try {
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
        $found = $root.FindAll($TS::Descendants, $cond)
        $out = @()
        foreach ($e in $found) { $out += $e }
        return $out
    } catch {
        return @()
    }
}

function Get-Texts($root) {
    if ($null -eq $root) { return @() }
    $names = @()
    foreach ($t in @(Get-ElementsOfType $root $CT::Text)) {
        try {
            $n = $t.Current.Name
            if (-not [string]::IsNullOrWhiteSpace($n)) { $names += $n }
        } catch {}
    }
    return @($names | Select-Object -Unique)
}

function Get-Buttons($root) {
    return @(Get-ElementsOfType $root $CT::Button)
}

# Texts plus button labels: page-render checks look for button captions such as 'Refresh'.
function Get-PageTexts($root) {
    $names = @()
    $names += @(Get-Texts $root)
    foreach ($b in @(Get-Buttons $root)) {
        try {
            $n = $b.Current.Name
            if (-not [string]::IsNullOrWhiteSpace($n)) { $names += $n }
        } catch {}
    }
    return @($names | Select-Object -Unique)
}

function Find-Button($root, [string]$pattern, [string]$exclude = '') {
    foreach ($b in @(Get-Buttons $root)) {
        try {
            $n = $b.Current.Name
            if ($n -match $pattern -and (-not $exclude -or $n -notmatch $exclude)) { return $b }
        } catch {}
    }
    return $null
}

function Find-ButtonDesktop([int]$processId, [string]$pattern, [string]$exclude = '') {
    try {
        $c1 = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $processId)
        $c2 = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button)
        $cond = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($c1, $c2))
        $found = $AE::RootElement.FindAll($TS::Descendants, $cond)
        foreach ($b in $found) {
            try {
                $n = $b.Current.Name
                if ($n -match $pattern -and (-not $exclude -or $n -notmatch $exclude)) { return $b }
            } catch {}
        }
    } catch {}
    return $null
}

function Find-ButtonAnywhere([string]$pattern, [string]$exclude = '') {
    $b = Find-Button (Get-Root) $pattern $exclude
    if ($null -ne $b) { return $b }
    if ($null -ne $script:app) { return (Find-ButtonDesktop $script:app.Id $pattern $exclude) }
    return $null
}

function Invoke-Element($element) {
    if ($null -eq $element) { return $false }
    try {
        $pattern = $null
        if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke()
            return $true
        }
    } catch {}
    return $false
}

function Click-Button {
    param([string]$Pattern, [string]$Exclude = '', [int]$TimeoutSeconds = 15)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $b = Find-ButtonAnywhere $Pattern $Exclude
        if ($null -ne $b) {
            try {
                if ($b.Current.IsEnabled) {
                    if (Invoke-Element $b) { return $true }
                }
            } catch {}
        }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Wait-ButtonState {
    param([string]$Pattern, [string]$Exclude = '', [int]$TimeoutSeconds = 30, [switch]$WaitForEnabled, [int]$InitialDelayMs = 250)
    Start-Sleep -Milliseconds $InitialDelayMs
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $b = Find-Button (Get-Root) $Pattern $Exclude
        if ($null -ne $b) {
            try {
                if ($b.Current.IsEnabled -eq [bool]$WaitForEnabled) { return $true }
            } catch {}
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Select-NavItem($root, [string]$name) {
    if ($null -eq $root) { return $false }
    try {
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
        $found = $root.FindAll($TS::Descendants, $cond)
        foreach ($el in $found) {
            try {
                $pattern = $null
                if ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
                    $pattern.Select()
                    return $true
                }
            } catch {}
        }
    } catch {}
    return $false
}

function Open-Page {
    param([string]$NavName, [string]$ReadyPattern, [int]$TimeoutSeconds = 35)
    if (-not (Select-NavItem (Get-Root) $NavName)) { Write-Report "  could not select nav item '$NavName'"; return $false }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 700
        $texts = @(Get-Texts (Get-Root))
        if (($texts -join "`n") -match $ReadyPattern) { return $true }
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Wait-ForText {
    param([string]$Pattern, [int]$TimeoutSeconds = 30, [int]$PollMs = 400)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $texts = @(Get-Texts (Get-Root))
        foreach ($t in $texts) {
            if ($t -match $Pattern) { return $t }
        }
        Start-Sleep -Milliseconds $PollMs
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Save-WindowShot([string]$name) {
    try {
        $script:app.Refresh()
        $handle = $script:app.MainWindowHandle
        if ($handle -eq [IntPtr]::Zero) { return $false }
        $path = Join-Path $outDir $name
        $rect = New-Object NexusValidationNative+RECT
        if (-not [NexusValidationNative]::GetWindowRect($handle, [ref]$rect)) { return $false }
        $width = $rect.Right - $rect.Left
        $height = $rect.Bottom - $rect.Top
        if ($width -le 0 -or $height -le 0) { return $false }
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $hdc = $graphics.GetHdc()
        try {
            # PW_RENDERFULLCONTENT (2) is required for DirectComposition content such as WinUI 3.
            $ok = [NexusValidationNative]::PrintWindow($handle, $hdc, 2)
        } finally {
            $graphics.ReleaseHdc($hdc)
            $graphics.Dispose()
        }
        if (-not $ok) { $bitmap.Dispose(); return $false }
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        return $true
    } catch {
        return $false
    }
}

# NumberBox does not expose a single pattern consistently: try RangeValue, then Value on the
# spinner itself, then the Edit child it hosts. Reading and writing use the same order.
function Get-NumberValue($element) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$pattern)) {
        return [string]$pattern.Current.Value
    }
    if ($element.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
        return $pattern.Current.Value
    }
    $editCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Edit)
    $edit = $element.FindFirst($TS::Descendants, $editCondition)
    if ($null -ne $edit) {
        if ($edit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
            return $pattern.Current.Value
        }
    }
    return $null
}

function Set-NumberValue($element, [string]$value) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$pattern)) {
        $pattern.SetValue([double]$value)
        return 'RangeValue'
    }
    if ($element.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
        $pattern.SetValue($value)
        return 'Value'
    }
    $editCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Edit)
    $edit = $element.FindFirst($TS::Descendants, $editCondition)
    if ($null -ne $edit) {
        if ($edit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
            $pattern.SetValue($value)
            return 'Edit.Value'
        }
    }
    return $null
}

function Get-Spinner($root, [string]$namePattern) {
    foreach ($s in @(Get-ElementsOfType $root $CT::Spinner)) {
        try { if ($s.Current.Name -match $namePattern) { return $s } } catch {}
    }
    return $null
}

function Set-TextInput($root, [string]$namePattern, [string]$value) {
    foreach ($e in @(Get-ElementsOfType $root $CT::Edit)) {
        try {
            if ($e.Current.Name -match $namePattern) {
                $p = $null
                if ($e.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) {
                    $p.SetValue($value)
                    Start-Sleep -Milliseconds 300
                    return $true
                }
            }
        } catch {}
    }
    return $false
}

function Get-TextInput($root, [string]$namePattern) {
    foreach ($e in @(Get-ElementsOfType $root $CT::Edit)) {
        try {
            if ($e.Current.Name -match $namePattern) {
                $p = $null
                if ($e.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$p)) { return $p.Current.Value }
            }
        } catch {}
    }
    return $null
}

function Get-ToggleInfo($root) {
    $list = @()
    try {
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::IsTogglePatternAvailableProperty, $true)
        $found = $root.FindAll($TS::Descendants, $cond)
        foreach ($e in $found) {
            try {
                $tp = $null
                if ($e.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$tp)) {
                    $list += [pscustomobject]@{
                        Element = $e
                        Name = $e.Current.Name
                        Type = ($e.Current.ControlType.ProgrammaticName -replace '^ControlType\.', '')
                        State = $tp.Current.ToggleState.ToString()
                    }
                }
            } catch {}
        }
    } catch {}
    return $list
}

function Set-ToggleState($root, [string]$namePattern, [bool]$on, [int]$fallbackIndex = -1) {
    $toggles = @(Get-ToggleInfo $root)
    $target = $null
    foreach ($t in $toggles) { if ($t.Name -match $namePattern) { $target = $t; break } }
    if ($null -eq $target -and $fallbackIndex -ge 0 -and $fallbackIndex -lt $toggles.Count) { $target = $toggles[$fallbackIndex] }
    if ($null -eq $target) { return $false }
    $want = if ($on) { 'On' } else { 'Off' }
    if ($target.State -ne $want) {
        $tp = $null
        if ($target.Element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$tp)) {
            $tp.Toggle()
            Start-Sleep -Milliseconds 500
        }
    }
    $check = $null
    if ($target.Element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$check)) {
        return ($check.Current.ToggleState.ToString() -eq $want)
    }
    return $false
}

function Select-ComboItem($combo, [string]$itemPattern) {
    try {
        $ep = $null
        if (-not $combo.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$ep)) { return $false }
        $ep.Expand()
        Start-Sleep -Milliseconds 900
        $candidates = @()
        $c1 = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $script:app.Id)
        $c2 = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::ListItem)
        $cond = [System.Windows.Automation.AndCondition]::new([System.Windows.Automation.Condition[]]@($c1, $c2))
        foreach ($scope in @((Get-Root), $combo, $AE::RootElement)) {
            if ($null -eq $scope) { continue }
            try {
                $found = $scope.FindAll($TS::Descendants, $cond)
                foreach ($it in $found) {
                    try { if ($it.Current.Name -match $itemPattern) { $candidates += $it } } catch {}
                }
            } catch {}
            if ($candidates.Count -gt 0) { break }
        }
        foreach ($it in $candidates) {
            $sp = $null
            if ($it.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$sp)) {
                $sp.Select()
                Start-Sleep -Milliseconds 600
                try { $ep.Collapse() } catch {}
                return $true
            }
        }
        try { $ep.Collapse() } catch {}
    } catch {}
    return $false
}

# ---------------------------------------------------------------- logs

function Get-AllLogText {
    $lines = @()
    if (-not (Test-Path $logDir)) { return $lines }
    foreach ($f in @(Get-ChildItem $logDir -Filter '*.log' -ErrorAction SilentlyContinue)) {
        try { $lines += @(Get-Content -Path $f.FullName -ErrorAction SilentlyContinue) } catch {}
    }
    return $lines
}

function Get-LogErrors {
    $errs = @()
    foreach ($l in @(Get-AllLogText)) { if ($l -match 'ERROR|Unhandled UI exception') { $errs += $l.Trim() } }
    return $errs
}

function Get-LastLogMatch([string]$pattern) {
    $lines = @(Get-AllLogText | Where-Object { $_ -match $pattern })
    if ($lines.Count -eq 0) { return $null }
    return $lines[-1].Trim()
}

function Get-LogCount([string]$pattern) {
    return @(Get-AllLogText | Where-Object { $_ -match $pattern }).Count
}

# ---------------------------------------------------------------- machine information

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$osCaption = ''
$osVersion = ''
try {
    $os = Get-CimInstance Win32_OperatingSystem
    $osCaption = [string]$os.Caption
    $osVersion = "$($os.Version) build $($os.BuildNumber)"
} catch {}
try {
    $script:diskRows = @(Get-PhysicalDisk | Select-Object FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, @{ n = 'SizeGB'; e = { [math]::Round($_.Size / 1GB, 1) } })
} catch {}
try {
    $script:videoInfo = @(Get-CimInstance Win32_VideoController | ForEach-Object { [string]$_.Name })
} catch {}

$machine = @()
$machine += "Collected: $((Get-Date).ToUniversalTime().ToString('o'))"
$machine += "Computer: $env:COMPUTERNAME  User: $env:USERNAME  Elevated: $isAdmin"
$machine += "OS: $osCaption ($osVersion)"
$machine += 'Physical disks (Get-PhysicalDisk):'
foreach ($d in $script:diskRows) {
    $machine += "  $($d.FriendlyName) | Media=$($d.MediaType) | Bus=$($d.BusType) | Health=$($d.HealthStatus) | Operational=$($d.OperationalStatus) | Size=$($d.SizeGB) GB"
}
$machine += 'Video controllers (Win32_VideoController):'
foreach ($v in $script:videoInfo) { $machine += "  $v" }
Set-Content -Path $machineFile -Value $machine -Encoding UTF8
Write-Section 'Machine'
foreach ($m in $machine) { Write-Report $m }
Write-Report 'Build and test counts are recorded by the CI job that builds this commit.'

# ---------------------------------------------------------------- launch and dashboard

Write-Section 'Launch and Dashboard'
$dbBefore = Test-Path $dbPath
Write-Report ("Database existed before launch: {0}" -f $dbBefore)
if (-not (Start-Nexus)) {
    Write-Report 'FAIL: the app did not open a main window.'
    Add-Check '4' 'Smoke launch (alive, window title, DB created)' 'Fail' 'No main window appeared; see report.txt'
    Set-Content -Path $checksFile -Value @('# NEXUS validation checks', '', '| # | Check | Result | Evidence |', '| --- | --- | --- | --- |', '| 4 | Smoke launch | **Fail** | No main window appeared |') -Encoding UTF8
    exit 1
}
Start-Sleep -Milliseconds 1500
$script:app.Refresh()
$handle = $script:app.MainWindowHandle
$title = $script:app.MainWindowTitle
Write-Report ("Process id: {0}; window handle: {1}; title: '{2}'" -f $script:app.Id, $handle, $title)

$dashReady = Wait-ForText -Pattern 'Quick actions' -TimeoutSeconds 30
if ($null -eq $dashReady) { Write-Report 'WARN: Dashboard content did not appear within 30 s.' }
$null = Wait-ForText -Pattern '1\.1\.1\.1:443 \(Tcp\)' -TimeoutSeconds 30
Start-Sleep -Seconds 2
$dashTexts = @(Get-Texts (Get-Root))
$dashPageTexts = @(Get-PageTexts (Get-Root))
$shotDash = Save-WindowShot '01-dashboard.png'
Write-Report ('Dashboard text: ' + (($dashTexts | Select-Object -First 55) -join ' | '))

$dbAfter = Test-Path $dbPath
$telLog = Get-LastLogMatch 'Telemetry started:'
$profileLabel = First-Match $dashTexts '^(ELEVATED|STANDARD USER)$'
$cpuValue = First-Match $dashTexts '^\d+%$'
$memValue = First-Match $dashTexts '/ \d+(\.\d+)? GB'
$diskFree = First-Match $dashTexts 'GB free'
$latValue = First-Match $dashTexts '^\d+\.\d ms$'
$targetValue = First-Match $dashTexts '1\.1\.1\.1:443 \(Tcp\)'
$overall = First-Match $dashTexts '^(System healthy|Measuring network|System under load|Network degraded|Starting up)$'
$conn = First-Match $dashTexts 'Mbps$|^No connected adapter$'

$smokeOk = ($null -ne $handle -and $handle -ne [IntPtr]::Zero) -and $dbAfter -and ($null -ne $telLog)
Add-Check '4' 'Smoke launch (alive, window title, DB created)' $(if ($smokeOk) { 'Pass' } else { 'Fail' }) "Window handle $handle, title '$title', profile $profileLabel; database existed before=$dbBefore, exists after=$dbAfter; log line: $telLog"

$dashMissing = @(Get-Missing $dashPageTexts @('System overview', 'CPU', 'MEMORY', 'SYSTEM DRIVE', 'LATENCY', 'Connection quality', 'System status', 'Recommendations', 'Quick actions', 'Refresh readings', 'ACTIVE GAME', 'GRAPHICS', 'UPTIME', 'PACKET LOSS', 'JITTER'))
$dashOk = ($null -ne $cpuValue) -and ($null -ne $memValue) -and ($null -ne $diskFree) -and ($null -ne $latValue) -and ($null -ne $targetValue) -and ($null -ne $overall) -and ($dashMissing.Count -eq 0)
Add-Check '5' 'Dashboard renders real values' $(if ($dashOk) { 'Pass' } else { 'Partial' }) "CPU $cpuValue; memory $memValue; system drive $diskFree; latency $latValue to $targetValue; overall status '$overall'; adapter '$conn'; missing tokens: $(if ($dashMissing.Count -eq 0) { 'none' } else { $dashMissing -join ', ' }); screenshot 01-dashboard.png"
Add-Check 'C1' 'Dashboard page renders (tiles, latency panel, game panel, sparkline, quick actions)' $(if ($dashMissing.Count -eq 0 -and $dashOk) { 'Pass' } else { 'Partial' }) "$($dashTexts.Count) text elements, $($null -ne $latValue), screenshot 01-dashboard.png"

# ---------------------------------------------------------------- Gaming Center

Write-Section 'Gaming Center'
$gamingReady = Open-Page 'Gaming Center' 'Session history' 30
Start-Sleep -Seconds 2
$gamingTexts = @(Get-Texts (Get-Root))
Save-WindowShot '03-gaming.png' | Out-Null
Write-Report ('Gaming text: ' + (($gamingTexts | Select-Object -First 30) -join ' | '))
$gamingMissing = @(Get-Missing $gamingTexts @('No games detected', 'Selected game', 'No game selected', 'Session history', 'No sessions recorded yet'))
Add-Check 'C3' 'Gaming Center page renders (empty states for game library and sessions)' $(if ($gamingReady -and $gamingMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 03-gaming.png; missing tokens: " + $(if ($gamingMissing.Count -eq 0) { 'none' } else { $gamingMissing -join ', ' }))

# ---------------------------------------------------------------- Network Booster

Write-Section 'Network Booster'
$netReady = Open-Page 'Network Booster' 'Route evaluation' 30
$state = $null; $sample = $null; $comboName = '(none)'; $dnsDone = $false; $dnsHosts = @(); $dnsIps = @()
$routeHeadline = $null; $routeDetail = $null; $notMonitoring = $false; $stateAfterStart = $null; $targetSelection = 'not attempted'
try {
    Start-Sleep -Seconds 2
    $netTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '02-network.png' | Out-Null
    Write-Report ('Network text: ' + (($netTexts | Select-Object -First 70) -join ' | '))
    $state = First-Match $netTexts '^(Monitoring .+|Not monitoring)$'
    $sample = First-Match $netTexts '^\d+ samples|^No samples yet'
    $netMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Measurement target', 'DNS resolution', 'Run DNS check', 'Network adapters', 'Connection', 'Route evaluation', 'Compare paths', 'Relay endpoints', 'Start monitoring', 'LATENCY', 'JITTER', 'PACKET LOSS', 'STATE'))
    Add-Check 'C2' 'Network Booster page renders (target list, metrics, diagnostics, route comparison)' $(if ($netReady -and $netMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 02-network.png; missing tokens: " + $(if ($netMissing.Count -eq 0) { 'none' } else { $netMissing -join ', ' }))

    $combos = @(Get-ElementsOfType (Get-Root) $CT::ComboBox)
    Write-Report ('ComboBox names: ' + (($combos | ForEach-Object { try { $_.Current.Name } catch { '' } }) -join ' | '))
    $targetCombo = $combos | Where-Object { try { $_.Current.Name -notmatch 'Validation relay|^Relay' } catch { $false } } | Select-Object -First 1
    if ($null -eq $targetCombo -and $combos.Count -gt 0) { $targetCombo = $combos[0] }
    if ($null -ne $targetCombo) { try { $comboName = $targetCombo.Current.Name } catch {} }
    Write-Report "Selected measurement target shown by the selector: '$comboName'; state line: '$state'; sample line: '$sample'"

    # DNS check
    $dnsClicked = Click-Button -Pattern '^Run DNS check$' -TimeoutSeconds 10
    if ($dnsClicked) {
        $dnsHostText = Wait-ForText -Pattern 'steampowered\.com' -TimeoutSeconds 45
        $dnsDone = ($null -ne $dnsHostText)
    }
    Start-Sleep -Milliseconds 800
    $netTexts2 = @(Get-Texts (Get-Root))
    $dnsHosts = @(All-Matches $netTexts2 '^(steampowered\.com|cloudflare\.com|microsoft\.com)$')
    $dnsIps = @(All-Matches $netTexts2 '^\d+\.\d+\.\d+\.\d+(, .+)?$')
    Write-Report "DNS check: clicked=$dnsClicked completed=$dnsDone hosts='$($dnsHosts -join ', ')' addresses='$(($dnsIps | Select-Object -First 3) -join ' ; ')'"

    # Route comparison against a relay endpoint that this user configures (same endpoint, TCP 443)
    $relayHostSet = Set-TextInput (Get-Root) '^Host$' '1.1.1.1'
    $relayNameSet = Set-TextInput (Get-Root) '^Name$' 'Validation relay'
    $relayPortSet = Set-TextInput (Get-Root) '^Port$' '443'
    $editNames = @(Get-ElementsOfType (Get-Root) $CT::Edit | ForEach-Object { try { $_.Current.Name } catch { '' } })
    Write-Report ("Relay fields set: name=$relayNameSet host=$relayHostSet port=$relayPortSet; edits on page: " + ($editNames -join ' | '))
    $relayAdded = $false; $relayMsg = $null
    if ($relayHostSet -and $relayPortSet) {
        if (Click-Button -Pattern '^Add endpoint$' -TimeoutSeconds 8) {
            $relayMsg = Wait-ForText -Pattern 'Added relay endpoint' -TimeoutSeconds 10
            $relayAdded = ($null -ne $relayMsg)
        }
    }
    Write-Report "Relay endpoint added: $relayAdded$(if ($relayMsg) { " ($relayMsg)" })"
    $winSpinner = Get-Spinner (Get-Root) 'Measurement window'
    $windowSet = $null
    if ($null -ne $winSpinner) { $windowSet = Set-NumberValue $winSpinner '5'; Start-Sleep -Milliseconds 400 }
    if ($relayAdded) {
        if (Click-Button -Pattern '^Compare paths$' -TimeoutSeconds 8) {
            $routeDetail = Wait-ForText -Pattern 'Direct: avg' -TimeoutSeconds 75
            if ($null -eq $routeDetail) { $routeDetail = Wait-ForText -Pattern 'Comparison failed|Comparison cancelled|Select both a measurement target' -TimeoutSeconds 5 }
        }
    }
    $netTexts3 = @(Get-Texts (Get-Root))
    Save-WindowShot '02b-network-route.png' | Out-Null
    $routeHeadline = First-Match $netTexts3 '^(Relay measured faster|Direct connection preferred|No meaningful difference|Not enough data|Comparison failed|Comparison cancelled|Measuring)'
    Write-Report ("Route comparison (window set to 5: $windowSet): headline='$routeHeadline' detail='" + ($routeDetail -replace '\s*\r?\n\s*', ' / ') + "'")

    # Stop and start the monitor
    $stopClicked = Click-Button -Pattern '^Stop$' -TimeoutSeconds 8
    if ($stopClicked) { $notMonitoring = ($null -ne (Wait-ForText -Pattern '^Not monitoring$' -TimeoutSeconds 15)) }
    $startClicked = Click-Button -Pattern '^Start monitoring$' -TimeoutSeconds 8
    if ($startClicked) { $stateAfterStart = Wait-ForText -Pattern '^Monitoring 1\.1\.1\.1:443 \(Tcp\)' -TimeoutSeconds 20 }
    Write-Report "Monitor stop/start: stopClicked=$stopClicked stateNotMonitoring=$notMonitoring startClicked=$startClicked stateAfterStart='$stateAfterStart'"

    # Choose a different target in the selector, start monitoring and read the dashboard
    if ($stopClicked) { [void](Click-Button -Pattern '^Stop$' -TimeoutSeconds 8); [void](Wait-ForText -Pattern '^Not monitoring$' -TimeoutSeconds 12) }
    $r0 = Get-Root
    $allCombos = @(Get-ElementsOfType $r0 $CT::ComboBox)
    $tc = $null
    foreach ($c in $allCombos) { try { if ($c.Current.Name -notmatch 'Validation relay|^Relay') { $tc = $c; break } } catch {} }
    if ($null -eq $tc -and $allCombos.Count -gt 0) { $tc = $allCombos[0] }
    $selected = $false
    if ($null -ne $tc) { $selected = Select-ComboItem $tc 'Google DNS' }
    Write-Report "Selector: chose 'Google DNS' through UI Automation: $selected"
    if ($selected) {
        if (Click-Button -Pattern '^Start monitoring$' -TimeoutSeconds 8) {
            $stateGoogle = Wait-ForText -Pattern '^Monitoring 8\.8\.8\.8' -TimeoutSeconds 15
            $comboGoogle = $null
            try { $comboGoogle = (Get-ElementsOfType (Get-Root) $CT::ComboBox | Select-Object -First 1).Current.Name } catch {}
            Write-Report "After choosing Google DNS and starting: state='$stateGoogle' selector='$comboGoogle'"
            if ($null -ne $stateGoogle) {
                $null = Open-Page 'Dashboard' 'Quick actions' 25
                $googleTarget = Wait-ForText -Pattern '8\.8\.8\.8 \(Icmp\)' -TimeoutSeconds 15
                Write-Report "Dashboard target after choosing Google DNS: '$googleTarget'"
                $targetSelection = "selected 'Google DNS'; state '$stateGoogle'; selector '$comboGoogle'; dashboard target '$googleTarget'"
            } else { $targetSelection = "selected 'Google DNS' but the state did not become 8.8.8.8 (saw '$stateGoogle')" }
        } else { $targetSelection = "selected 'Google DNS' but 'Start monitoring' could not be clicked" }
    } else { $targetSelection = 'ComboBox item selection did not work through UI Automation' }
} catch {
    Write-Report "ERROR in Network section: $($_.Exception.Message)"
}
$dnsText = if ($dnsDone) { "DNS check completed (hosts: $($dnsHosts -join ', '); first address: $(($dnsIps | Select-Object -First 1)))" } else { 'DNS check not completed' }
$routeText = if ($routeDetail) { "route comparison: '$routeHeadline' - " + ($routeDetail -replace '\s*\r?\n\s*', ' / ') } else { 'route comparison not completed' }
$selectorMatches = ($comboName -match '1\.1\.1\.1:443' -and $comboName -match 'Cloudflare') -or ($targetSelection -match '8\.8\.8\.8')
$netPass = ($state -match 'Monitoring 1\.1\.1\.1:443 \(Tcp\)') -and $notMonitoring -and ($null -ne $stateAfterStart) -and $dnsDone -and ($null -ne $routeDetail) -and $selectorMatches
Add-Check '6' 'Network diagnostics and monitoring' $(if ($netPass) { 'Pass' } else { 'Partial' }) "state '$state' ($sample); selector '$comboName'; $dnsText; $routeText; stop/start: 'Not monitoring'=$notMonitoring then state '$stateAfterStart'; target selection: $targetSelection"

# ---------------------------------------------------------------- System Optimizer

# The scroll pattern of the page (the largest vertically scrollable area). Rows below the fold
# report an empty rectangle, so the caller scrolls in steps until the wanted row is on screen.
function Get-PageScroller {
    $root = Get-Root
    if ($null -eq $root) { return $null }
    try {
        $cond = New-Object System.Windows.Automation.PropertyCondition($AE::IsScrollPatternAvailableProperty, $true)
        $candidates = @()
        foreach ($e in $root.FindAll($TS::Descendants, $cond)) {
            try {
                $sp = $null
                if ($e.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref]$sp)) {
                    if ($sp.Current.VerticallyScrollable) {
                        $h = 0
                        try { $h = $e.Current.BoundingRectangle.Height } catch {}
                        $candidates += [pscustomobject]@{ Element = $e; Pattern = $sp; Height = $h }
                    }
                }
            } catch {}
        }
        if ($candidates.Count -eq 0) { return $null }
        return ($candidates | Sort-Object -Property Height -Descending | Select-Object -First 1).Pattern
    } catch {
        return $null
    }
}

# Text elements with their current on-screen rectangles.
function Get-PageTextElements {
    $out = @()
    $root = Get-Root
    if ($null -eq $root) { return $out }
    foreach ($t in @(Get-ElementsOfType $root $CT::Text)) {
        try {
            $n = $t.Current.Name
            if (-not [string]::IsNullOrWhiteSpace($n)) {
                $r = $t.Current.BoundingRectangle
                $out += [pscustomobject]@{ Name = $n; Top = $r.Top; Bottom = $r.Bottom; Left = $r.Left; Width = $r.Width }
            }
        } catch {}
    }
    return $out
}

# True when a visible process-list row shows the given process name and PID text on one line.
function Test-ProcessRowListed([string]$processName, [string]$pidText) {
    $els = @(Get-PageTextElements)
    foreach ($p in @($els | Where-Object { $_.Name -eq $pidText -and $_.Width -gt 0 })) {
        $py = ($p.Top + $p.Bottom) / 2
        foreach ($e in $els) {
            if ($e.Name -eq $processName -and $e.Width -gt 0 -and [math]::Abs((($e.Top + $e.Bottom) / 2) - $py) -le 14) { return $true }
        }
    }
    return $false
}

function Find-CloseButtonForProcess([string]$pidText, [switch]$Log) {
    $root = Get-Root
    if ($null -eq $root) { return $null }
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $pidText)
    $found = $root.FindAll($TS::Descendants, $cond)
    $pidEl = $null
    foreach ($e in $found) {
        try {
            $r = $e.Current.BoundingRectangle
            if (-not $r.IsEmpty -and $r.Width -gt 0 -and $r.Height -gt 0) { $pidEl = $e; break }
        } catch {}
    }
    if ($null -eq $pidEl) {
        if ($Log) { Write-Report "Close button match: no PID text element with an on-screen rectangle (matches: $($found.Count))." }
        return $null
    }
    try {
        $pidRect = $pidEl.Current.BoundingRectangle
        $pidY = $pidRect.Top + ($pidRect.Height / 2)
    } catch {
        return $null
    }
    # WinUI panels (Grid) are not UI Automation nodes, so parent walking cannot isolate one row.
    # Match the 'Close' button on the same visual row as the PID text instead.
    $best = $null
    $bestDelta = [double]::MaxValue
    $closeCount = 0
    $withRect = 0
    foreach ($b in @(Get-Buttons $root)) {
        try {
            if ($b.Current.Name -ne 'Close') { continue }
            $closeCount++
            $r = $b.Current.BoundingRectangle
            if ($r.IsEmpty -or $r.Width -le 0) { continue }
            $withRect++
            $delta = [math]::Abs(($r.Top + ($r.Height / 2)) - $pidY)
            if ($delta -lt $bestDelta) { $bestDelta = $delta; $best = $b }
        } catch {}
    }
    $deltaText = if ($bestDelta -eq [double]::MaxValue) { 'n/a' } else { ('{0:N1}' -f $bestDelta) }
    if ($Log) { Write-Report "Close button match: PID text at y=$([int]$pidY), Close buttons $closeCount (with rectangle $withRect), nearest delta $deltaText px." }
    if ($null -ne $best -and $bestDelta -le 12) { return $best }
    return $null
}

Write-Section 'System Optimizer'
$optReady = $false
$scanClicked = $false; $scanDisabledSeen = $false; $scanStatus = $null; $scanSummary = $null; $scanWinPaths = @(); $removableOff = 0
$cleanupClicked = $false; $cleanupConfirmSeen = $false; $cleanupSummary = $null; $cleanupError = $null; $cleanupHistory = $false
$helper = $null; $helperPid = $null; $pidShown = $null; $dialogTitle = $null
$script:d2Gone = $false; $script:d2Status = $null; $script:d2After = 'not reached'; $script:d2ManualRefresh = 'not needed'
try {
    $optReady = Open-Page 'System Optimizer' 'Background applications' 30
    Start-Sleep -Seconds 3
    $optTexts0 = @(Get-Texts (Get-Root))
    Save-WindowShot '04-optimizer.png' | Out-Null
    Write-Report ('Optimizer text (before scan): ' + (($optTexts0 | Select-Object -First 50) -join ' | '))
    $privText = First-Match $optTexts0 'Running elevated|Standard user|administrator'
    $startupSummary = First-Match $optTexts0 '^\d+ of \d+ enabled|^No startup entries found'
    $recycleText = First-Match $optTexts0 '^\d+ items .* B$|Unavailable for this account'
    Write-Report "Privilege: '$privText'; startup: '$startupSummary'; recycle bin: '$recycleText'"
    $optMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Cleanup preview', 'Startup applications', 'Recycle Bin', 'Background applications', 'Operation history', 'Scan', 'Refresh'))
    Add-Check 'C4' 'System Optimizer page renders (scan, startup, Recycle Bin, processes, history)' $(if ($optReady -and $optMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 04-optimizer.png; privilege '$privText'; startup '$startupSummary'; missing tokens: " + $(if ($optMissing.Count -eq 0) { 'none' } else { $optMissing -join ', ' }))

    # Scan with administrator locations OFF (default settings)
    $scanClicked = Click-Button -Pattern '^Scan$' -TimeoutSeconds 8
    if ($scanClicked) {
        $deadlineBusy = (Get-Date).AddSeconds(3)
        while ((Get-Date) -lt $deadlineBusy) {
            $b = Find-Button (Get-Root) '^Scan$'
            if ($null -ne $b) { try { if (-not $b.Current.IsEnabled) { $scanDisabledSeen = $true; break } } catch {} }
            Start-Sleep -Milliseconds 60
        }
    }
    $null = Wait-ForText -Pattern 'Scan finished in' -TimeoutSeconds 120
    Start-Sleep -Milliseconds 1200
    $optTexts1 = @(Get-Texts (Get-Root))
    Save-WindowShot '04b-optimizer-scan.png' | Out-Null
    $scanStatus = First-Match $optTexts1 '^Scan finished in'
    $scanSummary = First-Match $optTexts1 '^\d+ removable items|^Nothing to clean in the scanned locations'
    $scanWinPaths = @(All-Matches $optTexts1 '^[A-Za-z]:\\Windows\\(Temp|SoftwareDistribution)')
    if ($scanSummary -match '^(\d+) removable') { $removableOff = [int]$Matches[1] }
    Write-Report "Scan (administrator locations off): clicked=$scanClicked disabledWhileRunning=$scanDisabledSeen status='$scanStatus' summary='$scanSummary' windowsPaths=$($scanWinPaths.Count)"

    # Cleanup (all removable items are selected by default; confirm through the dialog)
    if ($removableOff -gt 0) {
        $cleanupClicked = Click-Button -Pattern '^Move selected to Recycle Bin$' -TimeoutSeconds 8
        if ($cleanupClicked) {
            $confirmBtn = $null
            $deadline = (Get-Date).AddSeconds(10)
            do { Start-Sleep -Milliseconds 300; $confirmBtn = Find-ButtonAnywhere '^Move to Recycle Bin$' } while ($null -eq $confirmBtn -and (Get-Date) -lt $deadline)
            if ($null -ne $confirmBtn) {
                $cleanupConfirmSeen = $true
                $dialogText = First-Match @(Get-AllProcessTexts) 'Move selected items to the Recycle Bin'
                Write-Report "Cleanup confirmation dialog text: '$dialogText'"
                [void](Invoke-Element $confirmBtn)
                $deadline = (Get-Date).AddSeconds(120)
                do {
                    Start-Sleep -Seconds 1
                    $txt = @(Get-Texts (Get-Root))
                    $cleanupSummary = First-Match $txt '^\d+ items? removed'
                    $cleanupError = First-Match $txt 'could not be removed'
                    $busy = First-Match $txt 'Removing selected items'
                    if (($null -ne $cleanupSummary -or $null -ne $cleanupError) -and $null -eq $busy) { break }
                } while ((Get-Date) -lt $deadline)
                Start-Sleep -Seconds 1
                $optTexts2 = @(Get-Texts (Get-Root))
                Save-WindowShot '04c-optimizer-cleanup.png' | Out-Null
                $cleanupHistory = (@(All-Matches $optTexts2 '^Delete to Recycle Bin$').Count -gt 0)
                $historyScan = First-Match $optTexts2 'items found'
                Write-Report "Cleanup: summary='$cleanupSummary' error='$cleanupError' historyDeleteEntries=$cleanupHistory historyScanEntry='$historyScan'"
            } else { Write-Report 'Cleanup: the confirmation dialog did not appear.' }
        }
    } else { Write-Report 'Cleanup skipped: the scan found no removable items.' }

    # D2: close a process from the background list and watch the list refresh
    # 1.2 GB working set: the list is ordered by working set, so the helper stays near the top rows.
    $helper = Start-Process -FilePath 'powershell.exe' -ArgumentList @('-NoProfile', '-Command', '$a = New-Object byte[] 1200MB; for($i=0;$i -lt $a.Length;$i+=4096){$a[$i]=1}; Start-Sleep -Seconds 900') -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 5
    $helperPid = $helper.Id
    Write-Report "Started helper powershell.exe PID $helperPid for the close-process check."
    $refreshed = Click-Button -Pattern '^Refresh$' -TimeoutSeconds 8
    $pidShown = Wait-ForText -Pattern ('^' + $helperPid + '$') -TimeoutSeconds 25
    Write-Report "Helper PID $helperPid shown in the background list after Refresh: $($null -ne $pidShown)"
    if ($null -ne $pidShown) {
        $closeBtn = $null
        $scrollSteps = 0
        $scroller = Get-PageScroller
        if ($null -ne $scroller) {
            try { $scroller.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0) } catch {}
            Start-Sleep -Milliseconds 500
            for ($s = 0; $s -le 20; $s++) {
                $closeBtn = Find-CloseButtonForProcess ([string]$helperPid)
                if ($null -ne $closeBtn) { break }
                $before = $scroller.Current.VerticalScrollPercent
                try { $scroller.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, [System.Windows.Automation.ScrollAmount]::LargeIncrement) } catch {}
                Start-Sleep -Milliseconds 400
                $after = $scroller.Current.VerticalScrollPercent
                $scrollSteps++
                if ([math]::Abs($after - $before) -lt 0.5) { break }
            }
        }
        [void](Find-CloseButtonForProcess ([string]$helperPid) -Log)
        Write-Report "Page scroll steps to find the process row: $scrollSteps; row 'Close' button found for PID ${helperPid}: $($null -ne $closeBtn)"
        if ($null -ne $closeBtn) {
            [void](Invoke-Element $closeBtn)
            $confirm = $null
            $deadline = (Get-Date).AddSeconds(12)
            do { Start-Sleep -Milliseconds 300; $confirm = Find-ButtonAnywhere '^Close application$' } while ($null -eq $confirm -and (Get-Date) -lt $deadline)
            $dialogTitle = Wait-ForProcessText -Pattern 'Close powershell|will be asked to close' -TimeoutSeconds 5
            Write-Report "Close confirmation dialog title: '$dialogTitle'"
            if ($null -ne $confirm -and $null -ne $dialogTitle) {
                [void](Invoke-Element $confirm)
                $gone = $false; $exited = $false
                $deadline = (Get-Date).AddSeconds(30)
                do {
                    Start-Sleep -Milliseconds 700
                    try { $helper.Refresh(); $exited = $helper.HasExited } catch { $exited = $true }
                    $rowStill = Test-ProcessRowListed 'powershell' ([string]$helperPid)
                    if ($exited -and -not $rowStill) { $gone = $true; break }
                } while ((Get-Date) -lt $deadline)
                Start-Sleep -Milliseconds 800
                $deadline = (Get-Date).AddSeconds(10)
                do {
                    Start-Sleep -Milliseconds 500
                    $optTexts3 = @(Get-Texts (Get-Root))
                    $busyText = First-Match $optTexts3 'Reading startup entries'
                } while ($null -ne $busyText -and (Get-Date) -lt $deadline)
                $script:d2Status = First-Match $optTexts3 '^powershell closed\.$|did not close'
                $script:d2Gone = $gone
                Save-WindowShot '04e-optimizer-after-close.png' | Out-Null
                $pidNamed = @(Get-PageTextElements | Where-Object { $_.Name -eq [string]$helperPid })
                $psNamed = @(Get-PageTextElements | Where-Object { $_.Name -eq 'powershell' })
                $livePid = '(none)'
                try {
                    $lp = Get-Process -Id $helperPid -ErrorAction SilentlyContinue
                    if ($null -ne $lp) { $livePid = "$($lp.ProcessName) PID $($lp.Id)" }
                } catch {}
                $rowTexts = @()
                $onPid = @($pidNamed | Where-Object { $_.Width -gt 0 })
                if ($onPid.Count -gt 0) {
                    $rowTexts = @(Get-PageTextElements | Where-Object { $_.Width -gt 0 -and [math]::Abs($_.Top - $onPid[0].Top) -lt 16 } | ForEach-Object { $_.Name } | Select-Object -Unique)
                }
                $script:d2After = "helper exited=$exited; powershell row with PID $helperPid still listed=$(Test-ProcessRowListed 'powershell' ([string]$helperPid)); text elements named '$helperPid': $($pidNamed.Count); text elements named 'powershell': $($psNamed.Count); row text at the PID position: $(if ($rowTexts.Count -gt 0) { $rowTexts -join ' / ' } else { '(none on screen)' }); live process with PID $helperPid now: $livePid; screenshot 04e-optimizer-after-close.png"
                Write-Report ("After close: " + $script:d2After + "; status line text='$($script:d2Status)'")
                $whyTexts = @($optTexts3 | Where-Object { $_ -match 'closed\.|Reading startup entries|could not|denied access|failed|error' })
                $histClose = @($optTexts3 | Where-Object { $_ -eq 'Close application' }).Count
                Write-Report ("After close, status-related texts: " + $(if ($whyTexts.Count -gt 0) { $whyTexts -join ' | ' } else { '(none)' }) + "; history 'Close application' entries: $histClose; text count: $($optTexts3.Count)")
                Write-Report ('After close, page text: ' + (($optTexts3 | Select-Object -First 120) -join ' | '))
                if (-not $gone) {
                    $manualRefresh = Click-Button -Pattern '^Refresh$' -TimeoutSeconds 8
                    Start-Sleep -Seconds 3
                    $rowAfterManual = Test-ProcessRowListed 'powershell' ([string]$helperPid)
                    $script:d2ManualRefresh = "clicked=$manualRefresh; row still listed after manual Refresh=$rowAfterManual"
                    Write-Report ('Manual Refresh after the failed wait: ' + $script:d2ManualRefresh)
                }
            } elseif ($null -ne $confirm) {
                $cancel = Find-ButtonAnywhere '^Cancel$'
                if ($null -ne $cancel) { [void](Invoke-Element $cancel) }
                Write-Report 'Close dialog did not match the helper process; cancelled.'
            }
        }
    }
} catch {
    Write-Report "ERROR in Optimizer section: $($_.Exception.Message)"
}
$optResult = 'Partial'
if ($scanClicked -and $scanSummary -and ($removableOff -eq 0 -or $cleanupSummary -or $cleanupError)) { $optResult = 'Pass' }
Add-Check '7' 'Optimizer scan -> cleanup -> history' $optResult "scan: '$scanStatus' / '$scanSummary' (Windows paths listed with administrator locations off: $($scanWinPaths.Count)); cleanup: clicked=$cleanupClicked confirmDialog=$cleanupConfirmSeen result='$cleanupSummary' error='$cleanupError'; history delete entries shown: $cleanupHistory; scan disabled while running: $scanDisabledSeen"
$procEvidence = "background list showed helper powershell PID ${helperPid}: $($null -ne $pidShown); close dialog: '$dialogTitle'; removed from list without manual refresh: $($script:d2Gone); status line after close: '$($script:d2Status)'; after close: $($script:d2After); manual refresh after wait: $($script:d2ManualRefresh)"
Add-Check '8' 'Processes list and close' $(if ($script:d2Gone) { 'Pass' } else { 'Fail' }) $procEvidence
Add-Check '15' 'D2 process list refresh' $(if (-not $script:d2Gone -and $null -eq $helperPid) { 'Not verified' } elseif ($script:d2Gone -and $script:d2Status) { 'Pass' } elseif ($script:d2Gone) { 'Partial' } else { 'Fail' }) $procEvidence

# ---------------------------------------------------------------- Hardware Monitor

Write-Section 'Hardware Monitor'
$hwReady = $false; $hwStatus = $null; $hwModelTexts = @(); $healthTexts = @(); $hwGpuName = $null; $noGpuState = $false
try {
    $hwReady = Open-Page 'Hardware Monitor' 'Network adapters' 30
    Start-Sleep -Seconds 2
    $hwTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '05-hardware.png' | Out-Null
    Write-Report ('Hardware text: ' + (($hwTexts | Select-Object -First 70) -join ' | '))
    $hwMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('MACHINE', 'PROCESSOR', 'MEMORY', 'UPTIME', 'CPU', 'Graphics', 'Storage', 'Network adapters', 'Refresh'))
    Add-Check 'C5' 'Hardware Monitor page renders (tables, disk health, adapters)' $(if ($hwReady -and $hwMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 05-hardware.png; missing tokens: " + $(if ($hwMissing.Count -eq 0) { 'none' } else { $hwMissing -join ', ' }))
    foreach ($d in $script:diskRows) {
        $hit = First-Match $hwTexts ([regex]::Escape([string]$d.FriendlyName))
        if ($null -eq $hit) {
            $key = ([string]$d.FriendlyName -split '\s+')[0]
            if ($key.Length -ge 4) { $hit = First-Match $hwTexts ([regex]::Escape($key)) }
        }
        $hwModelTexts += "$($d.FriendlyName) -> " + $(if ($hit) { 'shown' } else { 'not found' })
    }
    $healthTexts = @(All-Matches $hwTexts '^(OK|Warning|Failed|Unknown|Healthy|Degraded)$')
    Write-Report ("Disk models on page: " + ($hwModelTexts -join ' ; ') + "; health texts: " + ($healthTexts -join ', '))
    foreach ($g in $script:videoInfo) {
        $hit = First-Match $hwTexts ([regex]::Escape($g))
        if ($null -ne $hit) { $hwGpuName = $hit }
    }
    $noGpuState = (@(All-Matches $hwTexts 'No graphics adapter was reported by Windows').Count -gt 0)
    Write-Report "Graphics: Windows reports '$($script:videoInfo -join ', ')'; page shows adapter '$hwGpuName'; empty-state text shown: $noGpuState"
    $hwRefresh = Click-Button -Pattern '^Refresh$' -TimeoutSeconds 8
    if ($hwRefresh) { $hwStatus = Wait-ForText -Pattern '^Captured at ' -TimeoutSeconds 25 }
    Write-Report "Hardware refresh: clicked=$hwRefresh status='$hwStatus'"
} catch {
    Write-Report "ERROR in Hardware section: $($_.Exception.Message)"
}
$allDisksHealthy = (@($script:diskRows | Where-Object { $_.HealthStatus -ne 'Healthy' }).Count -eq 0)
$hwTablesShown = ($hwModelTexts.Count -eq $script:diskRows.Count -and @($hwModelTexts | Where-Object { $_ -notmatch '-> shown$' }).Count -eq 0)
$hwOk = $hwReady -and ($hwMissing.Count -eq 0) -and $hwTablesShown -and ($healthTexts.Count -ge 1) -and ($hwStatus -match '^Captured at ') -and ($noGpuState -or $null -ne $hwGpuName)
Add-Check '9' 'Hardware tables and disk health' $(if ($hwOk) { 'Pass' } elseif ($hwReady) { 'Partial' } else { 'Fail' }) "disks: $($hwModelTexts -join ' ; '); health texts on page: $($healthTexts -join ', '); refresh status '$hwStatus'; GPU: Windows reports '$($script:videoInfo -join ', ')', page shows '$hwGpuName', empty state shown=$noGpuState"
Add-Check '16' 'D3 disk health colours' 'Partial' "Get-PhysicalDisk health: $(($script:diskRows | ForEach-Object { "$($_.FriendlyName)=$($_.HealthStatus)/$($_.OperationalStatus)" }) -join '; '); page health texts: $($healthTexts -join ', '); screenshot 05-hardware.png; every disk on this machine is healthy, so the non-healthy colour path was not reachable"
if ($noGpuState) {
    Add-Check '17' 'D4 GPU empty state' 'Pass' "The page showed 'No graphics adapter was reported by Windows' (Windows reported no video controller)."
} else {
    Add-Check '17' 'D4 GPU empty state' 'Not verified' "Windows reports video controller(s) '$($script:videoInfo -join ', '); the page showed '$hwGpuName', so the empty state cannot appear on this machine"
}

# ---------------------------------------------------------------- Driver Manager

Write-Section 'Driver Manager'
$drvSummary = $null; $drvDisabled = $false; $wuClicked = $false; $wuDisabled = $false; $wuFinished = $false; $wuNew = @()
try {
    $drvReady = Open-Page 'Driver Manager' 'Installed drivers' 30
    $drvSummary = Wait-ForText -Pattern 'devices.*signed drivers.*reporting a problem' -TimeoutSeconds 60
    Start-Sleep -Milliseconds 800
    $drvTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '06-drivers.png' | Out-Null
    Write-Report ("Drivers: summary='$drvSummary'; text: " + (($drvTexts | Select-Object -First 30) -join ' | '))
    $drvMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Installed drivers', 'Device identifiers', 'Windows Update', 'Check Windows Update', 'Refresh inventory'))
    Add-Check 'C6' 'Driver Manager page renders (inventory, identifiers, Windows Update)' $(if ($drvReady -and $drvMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 06-drivers.png; summary '$drvSummary'; missing tokens: " + $(if ($drvMissing.Count -eq 0) { 'none' } else { $drvMissing -join ', ' }))

    # Busy state: refresh inventory and poll the button
    $drvRefreshClicked = Click-Button -Pattern '^Refresh inventory$' -TimeoutSeconds 8
    if ($drvRefreshClicked) {
        $deadline = (Get-Date).AddSeconds(3)
        do {
            Start-Sleep -Milliseconds 70
            $b = Find-Button (Get-Root) '^Refresh inventory$'
            if ($null -ne $b) { try { if (-not $b.Current.IsEnabled) { $drvDisabled = $true; break } } catch {} }
        } while ((Get-Date) -lt $deadline)
        [void](Wait-ButtonState -Pattern '^Refresh inventory$' -WaitForEnabled -TimeoutSeconds 45 -InitialDelayMs 100)
        Start-Sleep -Milliseconds 500
    }
    $drvTextsAfter = @(Get-Texts (Get-Root))
    $drvRefreshStatus = First-Match @($drvTextsAfter | Where-Object { $_ -notmatch '^ELEVATED$|^Running elevated' }) 'elevated|administrator rights|denied access'
    $drvSummary2 = First-Match $drvTextsAfter 'devices.*signed drivers.*reporting a problem'
    Write-Report "Driver inventory refresh: clicked=$drvRefreshClicked disabledWhileRunning=$drvDisabled summary='$drvSummary2' status line text='$drvRefreshStatus' (the elevation hint is only set for a standard user)"

    # Windows Update driver search
    $drvTextsBefore = @(Get-Texts (Get-Root))
    $wuClicked = Click-Button -Pattern '^Check Windows Update$' -TimeoutSeconds 8
    if ($wuClicked) {
        $deadline = (Get-Date).AddSeconds(3)
        do {
            Start-Sleep -Milliseconds 100
            $b = Find-Button (Get-Root) '^Check Windows Update$'
            if ($null -ne $b) { try { if (-not $b.Current.IsEnabled) { $wuDisabled = $true; break } } catch {} }
        } while (-not $wuDisabled -and (Get-Date) -lt $deadline)
        $wuFinished = Wait-ButtonState -Pattern '^Check Windows Update$' -WaitForEnabled -TimeoutSeconds 150 -InitialDelayMs 300
        Start-Sleep -Milliseconds 700
    }
    $drvTextsAfterWu = @(Get-Texts (Get-Root))
    Save-WindowShot '06b-drivers-updates.png' | Out-Null
    $wuNew = @($drvTextsAfterWu | Where-Object { $drvTextsBefore -notcontains $_ })
    Write-Report "Windows Update driver search: clicked=$wuClicked disabledWhileRunning=$wuDisabled finished=$wuFinished new text: $(($wuNew | Select-Object -First 10) -join ' | ')"
} catch {
    Write-Report "ERROR in Drivers section: $($_.Exception.Message)"
}
$wuText = First-Match $wuNew 'No driver-class updates|driver update\(s\) are offered|could not|not available|error|failed|Windows Update'
$drvResult = 'Partial'
if ($drvSummary -and $wuFinished -and ($wuText -match 'No driver-class updates|driver update\(s\) are offered')) { $drvResult = 'Pass' }
Add-Check '11' 'Drivers inventory and update search' $drvResult "inventory: '$drvSummary'; refresh: disabled while running=$drvDisabled; Windows Update query: clicked=$wuClicked disabled while running=$wuDisabled finished=$wuFinished result: '$wuText'; new text on page: $(($wuNew | Select-Object -First 6) -join ' | ')"

# ---------------------------------------------------------------- Uninstaller

Write-Section 'Uninstaller'
$unSummary = $null; $selDone = $false; $detail = $null; $loSummary = $null
try {
    $unReady = Open-Page 'Uninstaller' 'Installed applications' 30
    $unSummary = Wait-ForText -Pattern 'applications registered' -TimeoutSeconds 60
    Start-Sleep -Milliseconds 800
    $unTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '07-uninstaller.png' | Out-Null
    Write-Report ("Uninstaller: summary='$unSummary'; sample: " + (($unTexts | Select-Object -First 25) -join ' | '))
    $unMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Installed applications', 'Details', 'Uninstall', 'Scan for leftovers', 'LEFTOVERS'))
    Add-Check 'C7' 'Uninstaller page renders (inventory, details, uninstall, leftovers)' $(if ($unReady -and $unMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 07-uninstaller.png; summary '$unSummary'; missing tokens: " + $(if ($unMissing.Count -eq 0) { 'none' } else { $unMissing -join ', ' }))

    # The navigation rail is also made of ListItems; pick the first list row in the content area.
    $navWidth = 120
    try {
        $navRights = @(Get-ElementsOfType (Get-Root) $CT::ListItem | Where-Object {
            try { $_.Current.Name -match '^(Dashboard|Gaming Center|Network Booster|System Optimizer|Hardware Monitor|Driver Manager|Uninstaller|Security Center|Settings)$' -and $_.Current.BoundingRectangle.Left -lt 100 } catch { $false }
        } | ForEach-Object { $_.Current.BoundingRectangle.Right })
        if ($navRights.Count -gt 0) { $navWidth = [math]::Max($navWidth, ($navRights | Measure-Object -Maximum).Maximum) }
    } catch {}
    $pickedName = $null
    foreach ($it in @(Get-ElementsOfType (Get-Root) $CT::ListItem)) {
        try {
            $rect = $it.Current.BoundingRectangle
            if ($rect.IsEmpty -or $rect.Width -le 0 -or $rect.Left -lt $navWidth) { continue }
            if ([string]::IsNullOrWhiteSpace($it.Current.Name)) { continue }
            $sp = $null
            if ($it.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$sp)) {
                $sp.Select()
                $pickedName = $it.Current.Name
                $selDone = $true
                break
            }
        } catch {}
    }
    if ($selDone) {
        $deadline = (Get-Date).AddSeconds(6)
        do {
            Start-Sleep -Milliseconds 300
            $detail = First-Match @(Get-Texts (Get-Root)) '^Version:'
        } while ($null -eq $detail -and (Get-Date) -lt $deadline)
    }
    Write-Report ("Selected first application '$pickedName': $selDone; details: '" + ($detail -replace '\s*\r?\n\s*', ' / ') + "'")
    if (Click-Button -Pattern '^Scan for leftovers$' -TimeoutSeconds 8) {
        $loSummary = Wait-ForText -Pattern 'still registered as installed|verified remnant' -TimeoutSeconds 25
    }
    Write-Report "Leftover scan: summary='$loSummary'"
} catch {
    Write-Report "ERROR in Uninstaller section: $($_.Exception.Message)"
}
Add-Check '10' 'Software inventory and uninstall' 'Partial' "inventory: '$unSummary'; first program selected=$selDone ('$pickedName'); details: '$(($detail -replace '\s*\r?\n\s*', ' / '))'; leftover scan: '$loSummary'; the uninstall itself was not run: it starts a third-party uninstaller and changes the shared runner"

# ---------------------------------------------------------------- Security Center

Write-Section 'Security Center'
$secSummary = $null; $secDate = $null; $openSettingsCount = 0; $hBefore = 0; $hAfter = 0; $counts = @(); $firstAvg = $null; $lastAvg = $null
try {
    $secReady = Open-Page 'Security Center' 'Privacy settings' 30
    $secSummary = Wait-ForText -Pattern 'checks passed.*need attention.*unavailable' -TimeoutSeconds 90
    Start-Sleep -Milliseconds 800
    $secTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '08-security.png' | Out-Null
    $secDate = First-Match $secTexts '^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$'
    $openSettingsCount = @(Get-Buttons (Get-Root) | Where-Object { try { $_.Current.Name -eq 'Open Windows settings' } catch { $false } }).Count
    Write-Report "Security audit: summary='$secSummary' time='$secDate' findings with settings links=$openSettingsCount"
    Write-Report ('Security text: ' + (($secTexts | Select-Object -First 40) -join ' | '))
    $secMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Findings', 'Privacy settings', 'Run audit'))
    Add-Check 'C8' 'Security Center page renders (findings, privacy rows, audit)' $(if ($secReady -and $secMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 08-security.png; summary '$secSummary'; findings with links $openSettingsCount; missing tokens: " + $(if ($secMissing.Count -eq 0) { 'none' } else { $secMissing -join ', ' }))

    # D5: 20 refreshes of the security audit, with the process handle count after each one
    $p = Get-Process -Id $script:app.Id
    $hBefore = $p.HandleCount
    for ($i = 1; $i -le 20; $i++) {
        if (-not (Click-Button -Pattern '^Run audit$' -TimeoutSeconds 8)) { break }
        Start-Sleep -Milliseconds 250
        [void](Wait-ButtonState -Pattern '^Run audit$' -WaitForEnabled -TimeoutSeconds 40 -InitialDelayMs 60)
        Start-Sleep -Milliseconds 150
        $p.Refresh()
        $counts += $p.HandleCount
    }
    Start-Sleep -Seconds 2
    $p.Refresh()
    $hAfter = $p.HandleCount
    if ($counts.Count -ge 5) {
        $firstAvg = [math]::Round((($counts[0..4] | Measure-Object -Average).Average), 1)
        $lastAvg = [math]::Round((($counts[($counts.Count - 5)..($counts.Count - 1)] | Measure-Object -Average).Average), 1)
    }
    Write-Report "D5 handles: before=$hBefore after=$hAfter; counts after each refresh: $($counts -join ', '); first-five avg=$firstAvg last-five avg=$lastAvg"
} catch {
    Write-Report "ERROR in Security section: $($_.Exception.Message)"
}
Add-Check '12' 'Security audit findings' $(if ($secSummary) { 'Pass' } else { 'Partial' }) "summary '$secSummary'; audit time '$secDate'; findings with Windows settings links: $openSettingsCount; privacy rows observed; screenshot 08-security.png"
Add-Check '18' 'D5 registry handles' 'Partial' "handle count before=$hBefore, after=$hAfter; 20 refreshes: $($counts -join ', '); first-five avg $firstAvg, last-five avg $lastAvg; Process Explorer and handle.exe are not available on the runner, so the per-handle check on RebootPending was not done"

# ---------------------------------------------------------------- Settings

function Save-Settings {
    $before = Get-LogCount 'Telemetry started:'
    if (-not (Click-Button -Pattern '^Save and restart monitoring$' -TimeoutSeconds 10)) {
        return [pscustomobject]@{ Clicked = $false; LogLine = $null; Message = $null }
    }
    $deadline = (Get-Date).AddSeconds(25)
    $line = $null
    do {
        Start-Sleep -Milliseconds 400
        $lines = @(Get-AllLogText | Where-Object { $_ -match 'Telemetry started:' })
        if ($lines.Count -gt $before) { $line = $lines[-1].Trim(); break }
    } while ((Get-Date) -lt $deadline)
    Start-Sleep -Milliseconds 800
    $msg = First-Match @(Get-Texts (Get-Root)) 'Settings saved and monitoring restarted|Operation cancelled|Windows denied access'
    return [pscustomobject]@{ Clicked = $true; LogLine = $line; Message = $msg }
}

Write-Section 'Settings'
$versionText = $null; $logA = $null; $logB = $null; $logC = $null; $msgA = $null; $msgB = $null; $msgC = $null
$targetA = $null; $latA = $null; $s1 = -1; $s2 = -1; $targetB = $null; $latB = $null; $stateB = $null; $samplesB = $null
$intCValue = $null; $portCValue = $null; $hostEdit = $null; $s30a = -1; $s30b = -1
$t1 = $false; $logD = $null; $scanDsummary = $null; $winPathsD = @()
$t0 = $false; $t2 = $false; $logE = $null; $minimized = $false; $windowStateE = $null
$t3 = $false; $logF = $null; $defaultsMsg = $null; $intFv = $null; $portFv = $null
try {
    $settingsReady = Open-Page 'Settings' 'Capability status' 30
    Start-Sleep -Seconds 1
    $settingsTexts = @(Get-Texts (Get-Root))
    Save-WindowShot '09-settings.png' | Out-Null
    Write-Report ('Settings text: ' + (($settingsTexts | Select-Object -First 60) -join ' | '))
    $versionText = First-Match $settingsTexts '^NEXUS \d+\.\d+\.\d+'
    Write-Report "Version text: '$versionText'"
    $toggleInfo = @(Get-ToggleInfo (Get-Root))
    Write-Report ('Toggles on Settings: ' + (($toggleInfo | ForEach-Object { "$($_.Name) [$($_.Type)] = $($_.State)" }) -join ' | '))
    $settingsMissing = @(Get-Missing @(Get-PageTexts (Get-Root)) @('Monitoring target', 'Application behaviour', 'Storage', 'Capability status', 'Save and restart monitoring', 'Restore defaults', 'Data directory', 'Log directory', 'Database'))
    Add-Check 'C9' 'Settings page renders (target, behaviour, storage, capability matrix)' $(if ($settingsReady -and $settingsMissing.Count -eq 0) { 'Pass' } else { 'Partial' }) ("screenshot 09-settings.png; version '$versionText'; missing tokens: " + $(if ($settingsMissing.Count -eq 0) { 'none' } else { $settingsMissing -join ', ' }))

    # (a) TCP 443 and a 1 s interval
    $portSpinner = Get-Spinner (Get-Root) '^Port$'
    $intervalSpinner = Get-Spinner (Get-Root) 'Sample interval'
    if ($portSpinner) { [void](Set-NumberValue $portSpinner '443') }
    if ($intervalSpinner) { [void](Set-NumberValue $intervalSpinner '1') }
    Start-Sleep -Milliseconds 500
    $saveA = Save-Settings
    $logA = $saveA.LogLine; $msgA = $saveA.Message
    Write-Report "Save A (port 443, interval 1): message='$msgA' log='$logA'"
    [void](Open-Page 'Dashboard' 'Quick actions' 25)
    Start-Sleep -Seconds 3
    $dashA = @(Get-Texts (Get-Root))
    $targetA = First-Match $dashA '^1\.1\.1\.1:443 \(Tcp\)$'
    $latA = First-Match $dashA '^\d+\.\d ms$'
    Write-Report "Dashboard after save A: target '$targetA', latency '$latA'"
    [void](Open-Page 'Network Booster' 'Route evaluation' 25)
    Start-Sleep -Seconds 2
    $s1Text = First-Match @(Get-Texts (Get-Root)) '^\d+ samples'
    if ($s1Text -match '^(\d+) samples') { $s1 = [int]$Matches[1] }
    Start-Sleep -Seconds 5
    $s2Text = First-Match @(Get-Texts (Get-Root)) '^\d+ samples'
    if ($s2Text -match '^(\d+) samples') { $s2 = [int]$Matches[1] }
    Write-Report "1 s interval samples: '$s1Text' -> '$s2Text' over 5 s (delta $($s2 - $s1))"

    # (b) Port 0 means ICMP
    [void](Open-Page 'Settings' 'Capability status' 25)
    $portSpinner = Get-Spinner (Get-Root) '^Port$'
    if ($portSpinner) { [void](Set-NumberValue $portSpinner '0') }
    Start-Sleep -Milliseconds 400
    $saveB = Save-Settings
    $logB = $saveB.LogLine; $msgB = $saveB.Message
    Write-Report "Save B (port 0): message='$msgB' log='$logB'"
    [void](Open-Page 'Dashboard' 'Quick actions' 25)
    Start-Sleep -Seconds 3
    $dashB = @(Get-Texts (Get-Root))
    $targetB = First-Match $dashB '1\.1\.1\.1 \(Icmp\)'
    $latB = First-Match $dashB '^\d+\.\d ms$'
    Write-Report "Dashboard after save B: target '$targetB', latency '$latB'"
    [void](Open-Page 'Network Booster' 'Route evaluation' 25)
    Start-Sleep -Seconds 4
    $netB = @(Get-Texts (Get-Root))
    $stateB = First-Match $netB '^Monitoring 1\.1\.1\.1 \(Icmp\)'
    $samplesB = First-Match $netB '^\d+ samples|^No samples yet'
    Write-Report "Network after save B: state '$stateB', samples '$samplesB'"

    # (c) 30 s interval, port 443, then restart the app to prove persistence
    [void](Open-Page 'Settings' 'Capability status' 25)
    $portSpinner = Get-Spinner (Get-Root) '^Port$'
    if ($portSpinner) { [void](Set-NumberValue $portSpinner '443') }
    $intervalSpinner = Get-Spinner (Get-Root) 'Sample interval'
    if ($intervalSpinner) { [void](Set-NumberValue $intervalSpinner '30') }
    Start-Sleep -Milliseconds 400
    $saveC = Save-Settings
    $logC = $saveC.LogLine; $msgC = $saveC.Message
    Write-Report "Save C (port 443, interval 30): message='$msgC' log='$logC'"
    Stop-Nexus
    $closedLog = Get-LastLogMatch 'NEXUS closed\.'
    Write-Report "After graceful close, log line: '$closedLog'"
    $relaunchC = Start-Nexus
    Write-Report "Relaunch after save C: $relaunchC"
    if ($relaunchC) {
        Start-Sleep -Seconds 2
        [void](Open-Page 'Settings' 'Capability status' 30)
        Start-Sleep -Seconds 1
        $rC = Get-Root
        $intC = Get-Spinner $rC 'Sample interval'
        $portC = Get-Spinner $rC '^Port$'
        if ($intC) { $intCValue = Get-NumberValue $intC }
        if ($portC) { $portCValue = Get-NumberValue $portC }
        $hostEdit = Get-TextInput $rC '^Host$'
        $logC = Get-LastLogMatch 'Telemetry started:'
        Write-Report "After restart, Settings reads back: host '$hostEdit', port '$portCValue', interval '$intCValue'; log '$logC'"
        [void](Open-Page 'Network Booster' 'Route evaluation' 25)
        Start-Sleep -Seconds 2
        $s30aText = First-Match @(Get-Texts (Get-Root)) '^\d+ samples'
        if ($s30aText -match '^(\d+) samples') { $s30a = [int]$Matches[1] }
        Start-Sleep -Seconds 6
        $s30bText = First-Match @(Get-Texts (Get-Root)) '^\d+ samples'
        if ($s30bText -match '^(\d+) samples') { $s30b = [int]$Matches[1] }
        Write-Report "30 s interval samples: '$s30aText' -> '$s30bText' over 6 s (delta $($s30b - $s30a))"
    }

    # (d) Include administrator-only cleanup locations: scan with the setting on
    [void](Open-Page 'Settings' 'Capability status' 25)
    $t1 = Set-ToggleState (Get-Root) 'Include locations' $true 1
    $saveD = Save-Settings
    $logD = $saveD.LogLine
    Write-Report "Toggle 'Include locations that need administrator rights' -> On: $t1; save log '$logD'"
    [void](Open-Page 'System Optimizer' 'Background applications' 25)
    Start-Sleep -Seconds 2
    if (Click-Button -Pattern '^Scan$' -TimeoutSeconds 8) { [void](Wait-ForText -Pattern 'Scan finished in' -TimeoutSeconds 120) }
    Start-Sleep -Milliseconds 1000
    $optD = @(Get-Texts (Get-Root))
    Save-WindowShot '04d-optimizer-admin-on.png' | Out-Null
    $scanDsummary = First-Match $optD '^\d+ removable items|^Nothing to clean in the scanned locations'
    $winPathsD = @(All-Matches $optD '^[A-Za-z]:\\Windows\\(Temp|SoftwareDistribution)')
    Write-Report "Scan with administrator locations ON: summary='$scanDsummary'; Windows paths listed: $($winPathsD.Count) (sample: $(($winPathsD | Select-Object -First 3) -join ' ; '))"

    # (e) Start minimised
    [void](Open-Page 'Settings' 'Capability status' 25)
    $t0 = Set-ToggleState (Get-Root) 'Include locations' $false 1
    $t2 = Set-ToggleState (Get-Root) 'Start minimi' $true 0
    $saveE = Save-Settings
    $logE = $saveE.LogLine
    Write-Report "Toggles: include-off=$t0 start-minimised-on=$t2; save log '$logE'"
    Stop-Nexus
    $relaunchE = Start-Nexus
    Write-Report "Relaunch with Start minimised: $relaunchE"
    if ($relaunchE) {
        Start-Sleep -Seconds 2
        $script:app.Refresh()
        $hE = $script:app.MainWindowHandle
        $minimized = [NexusValidationNative]::IsIconic($hE)
        $rootE = Get-Root
        if ($null -ne $rootE) {
            try {
                $wp = $null
                if ($rootE.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$wp)) { $windowStateE = $wp.Current.WindowVisualState.ToString() }
            } catch {}
        }
        Write-Report "Window after relaunch with Start minimised: handle=$hE IsIconic=$minimized windowState=$windowStateE"
        if ($minimized) { [void][NexusValidationNative]::ShowWindow($hE, 9); Start-Sleep -Seconds 1 }
    }

    # (f) Turn Start minimised off, restore defaults and save
    [void](Open-Page 'Settings' 'Capability status' 25)
    $t3 = Set-ToggleState (Get-Root) 'Start minimi' $false 0
    $defaultsClicked = Click-Button -Pattern '^Restore defaults$' -TimeoutSeconds 8
    Start-Sleep -Milliseconds 600
    $defaultsMsg = First-Match @(Get-Texts (Get-Root)) 'Defaults restored in the form'
    $saveF = Save-Settings
    $logF = $saveF.LogLine
    $rF = Get-Root
    $intF = Get-Spinner $rF 'Sample interval'
    $portF = Get-Spinner $rF '^Port$'
    if ($intF) { $intFv = Get-NumberValue $intF }
    if ($portF) { $portFv = Get-NumberValue $portF }
    Write-Report "Start-minimised off=$t3; Restore defaults clicked=$defaultsClicked message='$defaultsMsg'; after save log '$logF'; interval=$intFv port=$portFv"
} catch {
    Write-Report "ERROR in Settings section: $($_.Exception.Message)"
}
$samplesDelta1s = $s2 - $s1
$samplesDelta30s = $s30b - $s30a
$intCOk = $false
if ($intCValue -ne $null) { try { $intCOk = ([double]$intCValue -eq 30) } catch {} }
$portCOk = $false
if ($portCValue -ne $null) { try { $portCOk = ([double]$portCValue -eq 443) } catch {} }
$settingsOk = ($logA -match '1\.1\.1\.1:443 \(Tcp\) every 1s') -and ($samplesDelta1s -ge 3) -and ($logB -match '1\.1\.1\.1 \(Icmp\) every 1s') -and ($targetB -match '1\.1\.1\.1 \(Icmp\)') -and ($logC -match 'every 30s') -and $intCOk -and $portCOk -and ($samplesDelta30s -le 1) -and $minimized
Add-Check '13' 'Settings persist and take effect' $(if ($settingsOk) { 'Pass' } else { 'Partial' }) "interval 1 s: log '$logA', samples $s1 -> $s2 over 5 s; port 443 TCP: dashboard target '$targetA' latency '$latA'; port 0 ICMP: log '$logB', dashboard target '$targetB', Network state '$stateB' samples '$samplesB'; interval 30 s: log '$logC', persisted after restart host '$hostEdit' port '$portCValue' interval '$intCValue', samples $s30a -> $s30b over 6 s; admin-only cleanup: off summary '$scanSummary' Windows paths $($scanWinPaths.Count), on summary '$scanDsummary' Windows paths $($winPathsD.Count); start minimised: IsIconic=$minimized windowState=$windowStateE; theme/accent setting: not present in this build"

# ---------------------------------------------------------------- keyboard navigation

Write-Section 'Keyboard navigation'
$kbSeq = @(); $spaceOK = $false; $dashMsgAfterSpace = $null
try {
    [void](Open-Page 'Dashboard' 'Quick actions' 25)
    Start-Sleep -Seconds 1
    $handle = $script:app.MainWindowHandle
    [void][NexusValidationNative]::SetForegroundWindow($handle)
    Start-Sleep -Milliseconds 600
    for ($i = 1; $i -le 14; $i++) {
        [System.Windows.Forms.SendKeys]::SendWait('{TAB}')
        Start-Sleep -Milliseconds 220
        try {
            $f = $AE::FocusedElement
            if ($null -ne $f) {
                $ctName = $f.Current.ControlType.ProgrammaticName -replace '^ControlType\.', ''
                $nm = $f.Current.Name
                if ([string]::IsNullOrWhiteSpace($nm)) { $nm = '(' + $f.Current.ClassName + ')' }
                $kbSeq += "$ctName '$nm'"
            }
        } catch {}
    }
    $refreshBtn = Find-Button (Get-Root) '^Refresh readings$'
    if ($null -ne $refreshBtn) {
        try { $refreshBtn.SetFocus() } catch {}
        Start-Sleep -Milliseconds 300
        [void][NexusValidationNative]::SetForegroundWindow($handle)
        Start-Sleep -Milliseconds 200
        [System.Windows.Forms.SendKeys]::SendWait(' ')
        $dashMsgAfterSpace = Wait-ForText -Pattern '^Refreshed from the latest live sample\.$' -TimeoutSeconds 6
        $spaceOK = ($null -ne $dashMsgAfterSpace)
    }
} catch {
    Write-Report "Keyboard check error: $($_.Exception.Message)"
}
Write-Report ('Tab order: ' + ($kbSeq -join ' -> '))
Write-Report "Space on focused 'Refresh readings': status '$dashMsgAfterSpace'"

# ---------------------------------------------------------------- final state and checks

Write-Section 'Final state'
if ($null -ne $helper) {
    try { if (-not $helper.HasExited) { Stop-Process -Id $helper.Id -Force -ErrorAction SilentlyContinue } } catch {}
}
Stop-Nexus
$logErrors = @(Get-LogErrors)
$dbFinal = Test-Path $dbPath
Write-Report ("Application closed. Database present: {0}; log error lines: {1}" -f $dbFinal, $logErrors.Count)
foreach ($e in $logErrors) { Write-Report ('  ' + $e) }

$d1Parts = @()
if ($msgA -match 'Settings saved and monitoring restarted') { $d1Parts += "Settings save: '$msgA'" }
if ($scanStatus -match 'Scan finished in') { $d1Parts += "Optimizer scan: '$scanStatus'" }
if ($secSummary) { $d1Parts += "Security audit summary: '$secSummary'" }
if ($hwStatus -match 'Captured at') { $d1Parts += "Hardware refresh: '$hwStatus'" }
if ($dashMsgAfterSpace) { $d1Parts += "Dashboard refresh (Space key): '$dashMsgAfterSpace'" }
if ($drvSummary) { $d1Parts += "Drivers refresh: inventory summary '$drvSummary', " + $(if ($null -ne $drvRefreshStatus) { "status line '$drvRefreshStatus'" } else { 'status line empty (the elevation hint is only set for a standard user; the runner is elevated)' }) }
$d1Result = 'Partial'
if ($msgA -match 'Settings saved' -and $scanStatus -match 'Scan finished in' -and $secSummary -and $hwStatus -match 'Captured at') { $d1Result = 'Pass' }
Add-Check '14' 'D1 status messages' $d1Result (($d1Parts -join '; ') + "; process close status line: '$($script:d2Status)' (see check 15)")

Add-Check 'X1' 'Status line shows the outcome of the operation' $(if ($d1Result -eq 'Pass' -and $null -ne $script:d2Status) { 'Pass' } elseif ($d1Result -eq 'Pass') { 'Partial' } else { 'Partial' }) (($d1Parts -join '; ') + "; process close (D2) status line: '$($script:d2Status)' (see check 15)")
$busyEvidence = "Optimizer Scan disabled while running: $scanDisabledSeen; Drivers Refresh inventory disabled while running: $drvDisabled; Drivers Check Windows Update disabled while running: $wuDisabled"
Add-Check 'X2' 'Busy states disable the action that is running' $(if ($scanDisabledSeen -or $drvDisabled -or $wuDisabled) { 'Pass' } else { 'Partial' }) $busyEvidence
$gamingEmpty = (@(All-Matches $gamingTexts 'No games detected|No sessions recorded yet').Count -ge 2)
$optEmpty = (@(All-Matches $optTexts0 'No scan has been run|No scan has produced items yet').Count -ge 1)
$wuEmpty = (@(All-Matches $wuNew 'No driver updates were offered').Count -gt 0)
Add-Check 'X3' 'Empty states appear where the machine has no data' $(if ($gamingEmpty -and $optEmpty) { 'Pass' } else { 'Partial' }) "Gaming: 'No games detected' and 'No sessions recorded yet' shown=$gamingEmpty; Optimizer before scan: 'No scan has been run' shown=$optEmpty; Drivers no-updates empty state shown=$wuEmpty"
Add-Check 'X4' 'No page throws; no error lines in the application log' $(if ($logErrors.Count -eq 0) { 'Pass' } else { 'Fail' }) ("Log lines matching ERROR: {0}{1}" -f $logErrors.Count, $(if ($logErrors.Count -gt 0) { ': ' + (($logErrors | Select-Object -First 3) -join ' / ') } else { '' }))
$kbResult = 'Not verified'
if ($kbSeq.Count -ge 6 -or $spaceOK) { $kbResult = 'Partial' }
Add-Check 'X5' 'Keyboard navigation (Tab order, Space/Enter on buttons, arrow keys in lists)' $kbResult ("Tab moved focus through: " + (($kbSeq | Select-Object -First 10) -join ' -> ') + "; Space on focused 'Refresh readings' produced '$dashMsgAfterSpace'; Enter on buttons and arrow keys in lists were not verified")

$order = @('4', '5', '6', '7', '8', '9', '10', '11', '12', '13', '14', '15', '16', '17', '18', 'C1', 'C2', 'C3', 'C4', 'C5', 'C6', 'C7', 'C8', 'C9', 'X1', 'X2', 'X3', 'X4', 'X5')
$lines = @('# NEXUS validation checks and observations', '', ("Run: " + (Get-Date).ToUniversalTime().ToString('o')), '', 'Rows 1-3 (Debug build, Release build, test suite counts) are recorded from the CI job that builds this commit.', '', '| # | Check | Result | Evidence |', '| --- | --- | --- | --- |')
foreach ($id in $order) {
    foreach ($r in @($script:results | Where-Object { $_.Id -eq $id })) {
        $ev = ($r.Evidence -replace '\|', '/') -replace '\r?\n', ' '
        $lines += "| $($r.Id) | $($r.Check) | **$($r.Result)** | $ev |"
    }
}
foreach ($r in @($script:results)) {
    if ($order -notcontains $r.Id) {
        $ev = ($r.Evidence -replace '\|', '/') -replace '\r?\n', ' '
        $lines += "| $($r.Id) | $($r.Check) | **$($r.Result)** | $ev |"
    }
}
Set-Content -Path $checksFile -Value $lines -Encoding UTF8

$failCount = @($script:results | Where-Object { $_.Result -eq 'Fail' }).Count
$partialCount = @($script:results | Where-Object { $_.Result -eq 'Partial' }).Count
$notVerifiedCount = @($script:results | Where-Object { $_.Result -eq 'Not verified' }).Count
$passCount = @($script:results | Where-Object { $_.Result -eq 'Pass' }).Count
Write-Section 'Summary'
Write-Report ("Checks recorded: {0}; Pass: {1}; Partial: {2}; Not verified: {3}; Fail: {4}" -f $script:results.Count, $passCount, $partialCount, $notVerifiedCount, $failCount)
Write-Report "Report: $report"
Write-Report "Checks: $checksFile"
if ($failCount -gt 0) { exit 2 }
exit 0
