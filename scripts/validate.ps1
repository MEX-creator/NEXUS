<#
.SYNOPSIS
    Runs the NEXUS test suite and fails if nothing actually executed.

.DESCRIPTION
    `dotnet test` returns exit code 0 when the runner skips the whole assembly because it
    cannot load it (for example under an Application Control policy). A green exit code can
    therefore mean "zero tests ran". This script parses the TRX result file and treats
    "0 executed" as a failure, so CI reports the truth.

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
if (Test-Path $trxPath) {
    [xml]$trx = Get-Content -Path $trxPath
    $results = @($trx.TestRun.Results.UnitTestResult)
}

$passed  = @($results | Where-Object { $_.outcome -eq 'Passed' }).Count
$failed  = @($results | Where-Object { $_.outcome -eq 'Failed' }).Count
$skipped = @($results | Where-Object { $_.outcome -in @('NotExecuted', 'Inconclusive', 'NotRunnable') }).Count
$executed = $passed + $failed

Write-Host ''
Write-Host ('Executed : {0}' -f $executed)
Write-Host ('Passed   : {0}' -f $passed)
Write-Host ('Failed   : {0}' -f $failed)
Write-Host ('Skipped  : {0}' -f $skipped)
Write-Host ('dotnet   : exit {0}' -f $testExit)
Write-Host ''

if ($executed -eq 0) {
    Write-Host 'FAIL: no test actually executed.' -ForegroundColor Red
    Write-Host 'If this is an Application Control / Smart App Control machine, the test assembly was' -ForegroundColor Yellow
    Write-Host 'blocked before xUnit could enumerate it (error 0x800711C7). Run this on the isolated' -ForegroundColor Yellow
    Write-Host 'validation environment instead; see VALIDATION.md.' -ForegroundColor Yellow
    exit 1
}

if ($failed -gt 0) {
    Write-Host "FAIL: $failed test(s) failed. See $trxPath" -ForegroundColor Red
    exit 1
}

if ($testExit -ne 0) {
    Write-Host "FAIL: dotnet exited with $testExit." -ForegroundColor Red
    exit $testExit
}

Write-Host 'PASS: every executed test passed.' -ForegroundColor Green
exit 0
