<#
.SYNOPSIS
    Builds the NEXUS setup program (installer) with Inno Setup.

.DESCRIPTION
    Compiles installer/NEXUS.iss against the published Release output in dist/ and writes
    artifacts/NEXUS-<version>-setup-x64.exe plus artifacts/NEXUS-<version>-setup-x64.sha256.

    The setup program installs per user by default (no administrator rights needed), adds
    NEXUS to the Start menu, offers an optional desktop shortcut and registers an uninstaller.

    Requires Inno Setup 6 (https://jrsoftware.org/isdl.php):
        winget install JRSoftware.InnoSetup

    Optional code signing: set WINDOWS_SIGNING_PFX_BASE64 (a .pfx file, base64 encoded) and
    WINDOWS_SIGNING_PFX_PASSWORD. The script then signs the setup program with signtool from
    the Windows 10 SDK and a DigiCert timestamp. Without these variables the setup program is
    built unsigned.

.EXAMPLE
    ./scripts/build-installer.ps1 -Version 1.1.0
#>
[CmdletBinding()]
param(
    [string]$Version = '1.1.0',
    [string]$DistDirectory = 'dist',
    [string]$OutputDirectory = 'artifacts',
    [string]$IsccPath = ''
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

if (-not (Test-Path $DistDirectory)) {
    throw "Publish output '$DistDirectory' not found. Run: dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist"
}

if (-not $IsccPath) {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $IsccPath = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $IsccPath -or -not (Test-Path $IsccPath)) {
    throw 'ISCC.exe not found. Install Inno Setup 6: winget install JRSoftware.InnoSetup'
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$setup = Join-Path $OutputDirectory "NEXUS-$Version-setup-x64.exe"
if (Test-Path $setup) { Remove-Item $setup -Force }

$distFull = (Resolve-Path $DistDirectory).Path
& $IsccPath "/DAppVersion=$Version" "/DDistDirectory=$distFull" 'installer\NEXUS.iss'
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }
if (-not (Test-Path $setup)) { throw "Expected installer '$setup' was not produced." }

if ($env:WINDOWS_SIGNING_PFX_BASE64) {
    $signtool = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\*\x64\signtool.exe') -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe not found. Install the Windows 10 SDK.' }

    $pfx = Join-Path ([System.IO.Path]::GetTempPath()) "nexus-signing-$PID.pfx"
    try {
        [System.IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:WINDOWS_SIGNING_PFX_BASE64))
        & $signtool.FullName sign /f $pfx /p $env:WINDOWS_SIGNING_PFX_PASSWORD /fd sha256 /tr http://timestamp.digicert.com /td sha256 $setup
        if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }
        Write-Host 'Signed the setup program.'
    }
    finally {
        if (Test-Path $pfx) { Remove-Item $pfx -Force }
    }
}
else {
    Write-Host 'No signing certificate supplied (WINDOWS_SIGNING_PFX_BASE64 is empty); built unsigned.'
}

$hash = (Get-FileHash -Path $setup -Algorithm SHA256).Hash
$checksumFile = Join-Path $OutputDirectory "NEXUS-$Version-setup-x64.sha256"
"$hash  NEXUS-$Version-setup-x64.exe" | Set-Content -Path $checksumFile -Encoding ASCII
$info = Get-Item $setup

Write-Host ''
Write-Host "Installer : $($info.FullName)"
Write-Host "Size      : $([math]::Round($info.Length / 1MB, 1)) MB"
Write-Host "SHA256    : $hash"
Write-Host "Checksum  : $checksumFile"
Write-Host ''
