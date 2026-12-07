<#
.SYNOPSIS
    Runs the NEXUS test suite and reports executed, passed, failed and skipped counts.

.DESCRIPTION
    `dotnet test` returns exit code 0 when the runner skips the whole assembly because it
    cannot load it (for example under an Application Control policy). A green exit code can
    therefore mean "zero tests ran". This script parses the TRX result file and treats
    "0 executed" as a failure, so CI reports the truth.

    Skipped tests are reported separately from passed tests, with their reasons. A run that
    skipped anything is labelled INCOMPLETE and exits 1: skipped tests prove nothing, so CI
    must not be able to show a green test job for an incomplete run.

    When running under GitHub Actions the script appends a Markdown summary (counts plus skip
    reasons) to $GITHUB_STEP_SUMMARY, so the Debug and Release runs both appear in the run
    summary without any extra workflow step.

    Intended for the independent-validation environment (clean Windows VM or GitHub Actions),
    not for a machine whose security policy blocks unsigned locally built assemblies.

.EXAMPLE
    ./scripts/validate.ps1
    ./scripts/validate.ps1 -Configuration Release
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    [string]$ResultsDirectory = 'artifacts/test-results',

    # Optional: dotnet executable to use (e.g. ./.dotnet/dotnet.exe for the project-local SDK).
    [string]$Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

New-Item -ItemType Directory -Force -Path $ResultsDirectory | Out-Null
$trxName = "nexus-$Configuration.trx"
$trxPath = Join-Path $ResultsDirectory $trxName
if (Test-Path $trxPath) { Remove-Item $trxPath -Force }

Write-Host "Running tests ($Configuration) with $Dotnet ..." -ForegroundColor Cyan

& $Dotnet test tests/NEXUS.Tests/NEXUS.Tests.csproj `
    -c $Configuration `
    --no-build `
    --results-directory $ResultsDirectory `
    --logger "trx;LogFileName=$trxName"

$testExit = $LASTEXITCODE

$results = @()
$counters = $null
if (Test-Path $trxPath) {
    [xml]$trx = Get-Content -Path $trxPath
    $results = @($trx.TestRun.Results.UnitTestResult)
    $counters = $trx.TestRun.ResultSummary.Counters
}

$passed  = @($results | Where-Object { $_.outcome -eq 'Passed' }).Count
$failed  = @($results | Where-Object { $_.outcome -eq 'Failed' }).Count
$skipped = @($results | Where-Object { $_.outcome -in @('NotExecuted', 'Inconclusive', 'NotRunnable', 'Disconnected') }).Count
$executed = $passed + $failed

# Skip reasons: xUnit stores them in different places depending on the runner version, so try
# each known location rather than assuming one.
$skipDetail = @()
foreach ($test in ($results | Where-Object { $_.outcome -in @('NotExecuted', 'Inconclusive', 'NotRunnable', 'Disconnected') })) {
    $reason = $null
    foreach ($candidate in @($test.Output.ErrorInfo.Message, $test.Output.StdOut, $test.Output.ErrorInfo.StackTrace)) {
        if ([string]::IsNullOrWhiteSpace($reason) -and -not [string]::IsNullOrWhiteSpace($candidate)) {
            $reason = ($candidate -split "`r?`n")[0].Trim()
        }
    }
    if ([string]::IsNullOrWhiteSpace($reason)) { $reason = 'no reason recorded by the runner' }
    $skipDetail += [pscustomobject]@{ Test = $test.testName; Outcome = $test.outcome; Reason = $reason }
}

$totalInTrx = if ($null -ne $counters) { [int]$counters.total } else { $results.Count }

Write-Host ''
Write-Host ('Configuration : {0}' -f $Configuration)
Write-Host ('Discovered    : {0}' -f $totalInTrx)
Write-Host ('Executed      : {0}' -f $executed)
Write-Host ('Passed        : {0}' -f $passed)
Write-Host ('Failed        : {0}' -f $failed)
Write-Host ('Skipped       : {0}' -f $skipped)
Write-Host ('dotnet        : exit {0}' -f $testExit)

if ($skipped -gt 0) {
    Write-Host ''
    Write-Host "Skipped tests ($skipped) - these are NOT passes:" -ForegroundColor Yellow
    foreach ($item in $skipDetail) {
        Write-Host ("  - {0} [{1}]" -f $item.Test, $item.Outcome) -ForegroundColor Yellow
        Write-Host ("      reason: {0}" -f $item.Reason) -ForegroundColor Yellow
    }
}

# `elseif` must follow the closing brace on the same line in Windows PowerShell 5.1, so use a switch.
$verdict = switch ($true) {
    ($executed -eq 0) { 'FAIL'; break }
    ($failed -gt 0)   { 'FAIL'; break }
    ($skipped -gt 0)  { 'INCOMPLETE'; break }
    default           { 'PASS' }
}

# Machine-readable result, one file per configuration.
$summaryPath = Join-Path $ResultsDirectory "summary-$Configuration.json"
[pscustomobject]@{
    configuration = $Configuration
    discovered    = $totalInTrx
    executed      = $executed
    passed        = $passed
    failed        = $failed
    skipped       = $skipped
    dotnetExit    = $testExit
    verdict       = $verdict
    skippedTests  = $skipDetail
} | ConvertTo-Json -Depth 4 | ForEach-Object { [System.IO.File]::WriteAllText($summaryPath, $_, (New-Object System.Text.UTF8Encoding($false))) }

# GitHub Actions job summary: one block per configuration, so both runs are visible at once.
if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
    $lines = @(
        "### Test run - $Configuration",
        '',
        '| Discovered | Executed | Passed | Failed | Skipped | Verdict |',
        '| --- | --- | --- | --- | --- | --- |',
        "| $totalInTrx | $executed | $passed | $failed | $skipped | $verdict |"
    )
    if ($skipped -gt 0) {
        $lines += ''
        $lines += '**Skipped tests are not passes.** They are listed here with the reason the runner reported:'
        $lines += ''
        foreach ($item in $skipDetail) {
            $lines += "- ``$($item.Test)`` - $($item.Reason)"
        }
    }
    $lines += ''
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value ($lines -join "`n")
}

Write-Host ''

if ($executed -eq 0) {
    Write-Host 'FAIL: no test actually executed.' -ForegroundColor Red
    if ($totalInTrx -eq 0) {
        Write-Host 'The result file contains no test results at all, which means the test assembly was' -ForegroundColor Yellow
        Write-Host 'never enumerated. On an Application Control / Smart App Control machine the assembly is' -ForegroundColor Yellow
        Write-Host 'blocked before xUnit starts (error 0x800711C7). Run this on the isolated validation' -ForegroundColor Yellow
        Write-Host 'environment instead; see VALIDATION.md.' -ForegroundColor Yellow
    } else {
        Write-Host "$totalInTrx test(s) were discovered but none executed - see the skip reasons above." -ForegroundColor Yellow
    }
    exit 1
}

if ($failed -gt 0) {
    Write-Host "FAIL: $failed of $executed executed test(s) failed. See $trxPath" -ForegroundColor Red
    exit 1
}

if ($testExit -ne 0) {
    Write-Host "FAIL: dotnet exited with $testExit." -ForegroundColor Red
    exit $testExit
}

if ($skipped -gt 0) {
    Write-Host "INCOMPLETE: $passed test(s) passed, but $skipped were skipped and prove nothing." -ForegroundColor Red
    Write-Host 'Treating this as a failure so an incomplete run cannot look green.' -ForegroundColor Red
    Write-Host "Review the skip reasons above. Summary: $summaryPath" -ForegroundColor Yellow
    exit 1
}

Write-Host "PASS: all $passed executed tests passed, none skipped. Summary: $summaryPath" -ForegroundColor Green
exit 0
