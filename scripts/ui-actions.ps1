<#
.SYNOPSIS
    Runs real operations through the UI and records what the app reported.

.DESCRIPTION
    Two things cannot be proved by static analysis or by rendering a page:

    1. That a completion message survives an operation (the phase-10 defect where
       ViewModelBase.RunAsync wiped StatusMessage after every success).
    2. That a settings change persists across a restart.

    This script drives both through UI Automation: it scans on the System Optimizer page and
    records the text that appears afterwards, then changes the sample interval on Settings,
    saves, restarts the application and reads the value back.

    It writes artifacts/ui-actions/report.txt with every text/control name it saw, plus a
    screenshot per step, so the result can be judged from evidence instead of a claim.

    Exit codes: 0 both checks produced the expected observation, 1 the app would not start or
    died, 2 a check could not be completed (diagnostics are in the report), 3 UIA unavailable.
#>
[CmdletBinding()]
param(
    [string]$AppDirectory = 'dist',
    [string]$OutputDirectory = 'artifacts/ui-actions',
    [int]$StartupTimeoutSeconds = 30,
    [int]$ScanTimeoutSeconds = 120,
    [int]$NewIntervalSeconds = 5
)

$ErrorActionPreference = 'Stop'

try {
    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
} catch {
    Write-Host "UI Automation is unavailable: $($_.Exception.Message)" -ForegroundColor Red
    exit 3
}

$repo = Split-Path -Parent $PSScriptRoot
$appDir = if ([System.IO.Path]::IsPathRooted($AppDirectory)) { $AppDirectory } else { Join-Path $repo $AppDirectory }
$exe = Join-Path $appDir 'NEXUS.App.exe'
$outDir = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) { $OutputDirectory } else { Join-Path $repo $OutputDirectory }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$report = Join-Path $outDir 'report.txt'
Set-Content -Path $report -Value "NEXUS UI actions - $((Get-Date).ToUniversalTime().ToString('o'))"

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$logDir = Join-Path $env:LOCALAPPDATA 'NEXUS\logs'

function Write-Report([string]$text) {
    Add-Content -Path $report -Value $text
    Write-Host $text
}

function Start-Nexus {
    $p = Start-Process -FilePath $exe -WorkingDirectory $appDir -PassThru
    $deadline = (Get-Date).AddSeconds($StartupTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $p.Refresh()
        if ($p.HasExited) { return $null }
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { return $p }
    }
    return $null
}

function Get-Root($process) { return $AE::FromHandle($process.MainWindowHandle) }

function Find-ByName($root, [string]$name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    return $root.FindFirst($TS::Descendants, $cond)
}

function Invoke-Element($element) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
        return $true
    }
    return $false
}

function Select-NavItem($root, [string]$name) {
    $element = Find-ByName $root $name
    if ($null -eq $element) { return $false }
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
        $pattern.Select()
        return $true
    }
    return (Invoke-Element $element)
}

function Get-Texts($root) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $found = $root.FindAll($TS::Descendants, $cond)
    $names = @()
    foreach ($t in $found) {
        if (-not [string]::IsNullOrWhiteSpace($t.Current.Name)) { $names += $t.Current.Name }
    }
    return @($names | Select-Object -Unique)
}

function Get-ElementsOfType($root, $controlType) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $controlType)
    $found = $root.FindAll($TS::Descendants, $cond)
    $out = @()
    foreach ($e in $found) { $out += $e }
    return $out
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
    $editCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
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
    $editCondition = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $edit = $element.FindFirst($TS::Descendants, $editCondition)
    if ($null -ne $edit) {
        if ($edit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
            $pattern.SetValue($value)
            return 'Edit.Value'
        }
    }
    return $null
}

# The app logs the interval it actually started with, which is independent evidence that the
# saved value was applied after a restart.
function Get-LoggedIntervalSeconds {
    if (-not (Test-Path $logDir)) { return $null }
    $file = Get-ChildItem $logDir -Filter '*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($null -eq $file) { return $null }
    $line = Select-String -Path $file.FullName -Pattern 'Telemetry started:.*every (\d+)s' -ErrorAction SilentlyContinue |
        Select-Object -Last 1
    if ($null -eq $line) { return $null }
    return $line.Matches[0].Groups[1].Value
}

function Get-ErrorLines {
    $errors = @()
    if (-not (Test-Path $logDir)) { return $errors }
    foreach ($file in Get-ChildItem $logDir -Filter '*.log') {
        $lines = Select-String -Path $file.FullName -Pattern 'ERROR' -SimpleMatch -ErrorAction SilentlyContinue
        foreach ($line in $lines) { $errors += $line.Line.Trim() }
    }
    return $errors
}

# ---------------------------------------------------------------- scan and read the status
Write-Report "Launching $exe"
$proc = Start-Nexus
if ($null -eq $proc) { Write-Report 'FAIL: no window appeared.'; exit 1 }

$root = Get-Root $proc
Write-Report "Window handle: $($proc.MainWindowHandle)"
Write-Report ""

if (-not (Select-NavItem $root 'System Optimizer')) { Write-Report 'FAIL: could not open System Optimizer.'; Stop-Process -Id $proc.Id -Force; exit 2 }
Start-Sleep -Seconds 2
$root = Get-Root $proc

$buttons = Get-ElementsOfType $root ([System.Windows.Automation.ControlType]::Button)
Write-Report ("Optimizer buttons: " + (($buttons | ForEach-Object { $_.Current.Name }) -join ' | '))

$scanButton = $buttons | Where-Object { $_.Current.Name -match '(?i)scan' } | Select-Object -First 1
if ($null -eq $scanButton) { Write-Report 'FAIL: no scan button found.'; Stop-Process -Id $proc.Id -Force; exit 2 }

Write-Report "Clicking '$($scanButton.Current.Name)'"
Invoke-Element $scanButton | Out-Null

$deadline = (Get-Date).AddSeconds($ScanTimeoutSeconds)
$completed = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    $texts = Get-Texts $root
    $status = $texts | Where-Object { $_ -match '(?i)(scan finished|scanned|items|freed|nothing to remove|no items)' }
    if ($status) { $completed = $true; break }
}

$afterScan = Get-Texts $root
Write-Report ''
Write-Report 'Text after scan:'
foreach ($t in $afterScan) { Write-Report ("  " + $t) }
Write-Report ("Scan produced a completion message: {0}" -f $completed)
Write-Report ''

# ---------------------------------------------------------------- change a setting and save
$savedMessage = $false
$intervalBefore = $null
$intervalAfterRestart = $null

if (Select-NavItem $root 'Settings') {
    Start-Sleep -Seconds 2
    $root = Get-Root $proc

    $spinners = Get-ElementsOfType $root ([System.Windows.Automation.ControlType]::Spinner)
    Write-Report ("Settings spinners: " + (($spinners | ForEach-Object { $_.Current.Name }) -join ' | '))

    $intervalBox = $spinners | Where-Object { $_.Current.Name -match '(?i)interval' } | Select-Object -First 1
    if ($null -eq $intervalBox -and $spinners.Count -gt 0) { $intervalBox = $spinners[0] }

    if ($null -ne $intervalBox) {
        $intervalBefore = Get-NumberValue $intervalBox
        $setter = Set-NumberValue $intervalBox ([string]$NewIntervalSeconds)
        $afterSet = Get-NumberValue $intervalBox
        Write-Report "Interval before: '$intervalBefore', wrote with $setter, reads back '$afterSet'"
    } else {
        Write-Report 'No spinner found on Settings.'
    }

    $settingButtons = Get-ElementsOfType $root ([System.Windows.Automation.ControlType]::Button)
    Write-Report ("Settings buttons: " + (($settingButtons | ForEach-Object { $_.Current.Name }) -join ' | '))

    $saveButton = $settingButtons | Where-Object { $_.Current.Name -match '(?i)save' } | Select-Object -First 1
    if ($null -ne $saveButton) {
        Write-Report "Clicking '$($saveButton.Current.Name)'"
        Invoke-Element $saveButton | Out-Null
        $settle = (Get-Date).AddSeconds(12)
        while ((Get-Date) -lt $settle) {
            Start-Sleep -Seconds 1
            if ((Get-Texts $root) -match '(?i)saved|applied') { $savedMessage = $true; break }
        }
    } else {
        Write-Report 'No save button found on Settings.'
    }

    Write-Report ''
    Write-Report 'Text after save:'
    foreach ($t in (Get-Texts $root)) { Write-Report ("  " + $t) }
    Write-Report ("Save produced a status message: {0}" -f $savedMessage)
} else {
    Write-Report 'FAIL: could not open Settings.'
}

# ---------------------------------------------------------------- restart and read the value back
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

$proc2 = Start-Nexus
if ($null -eq $proc2) {
    Write-Report 'FAIL: the app did not start again after the restart.'
    exit 1
}

$root2 = Get-Root $proc2
if (Select-NavItem $root2 'Settings') {
    Start-Sleep -Seconds 2
    $root2 = Get-Root $proc2
    $spinners2 = Get-ElementsOfType $root2 ([System.Windows.Automation.ControlType]::Spinner)
    $intervalBox2 = $spinners2 | Where-Object { $_.Current.Name -match '(?i)interval' } | Select-Object -First 1
    if ($null -eq $intervalBox2 -and $spinners2.Count -gt 0) { $intervalBox2 = $spinners2[0] }
    if ($null -ne $intervalBox2) {
        $intervalAfterRestart = Get-NumberValue $intervalBox2
    }

    Write-Report ''
    Write-Report 'Settings text after restart:'
    foreach ($t in (Get-Texts $root2)) { Write-Report ("  " + $t) }
}

$intervalFromLog = Get-LoggedIntervalSeconds
Write-Report "Interval the app started with, from its own log: '$intervalFromLog'"

$persisted = (([string]$intervalAfterRestart).Trim() -eq [string]$NewIntervalSeconds) -or
             (([string]$intervalFromLog).Trim() -eq [string]$NewIntervalSeconds)
Write-Report ''
Write-Report ("Interval after restart: '{0}' (expected '{1}')" -f $intervalAfterRestart, $NewIntervalSeconds)
Write-Report ("Setting persisted: {0}" -f $persisted)

$errors = Get-ErrorLines
Write-Report ''
Write-Report ("Log errors: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Report ("  " + $e) }

Stop-Process -Id $proc2.Id -Force -ErrorAction SilentlyContinue

Write-Report ''
Write-Report ("RESULT scanStatusMessage={0} saveStatusMessage={1} persisted={2} logErrors={3}" -f $completed, $savedMessage, $persisted, $errors.Count)

if ($errors.Count -gt 0) { exit 2 }
if ($completed -and $persisted) { exit 0 }
exit 2
