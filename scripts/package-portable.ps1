<#
.SYNOPSIS
    Builds the cleansed portable package from the published Release output.

.DESCRIPTION
    `dist/` is the raw publish output; this script copies it without development-only files
    (debug symbols, XML documentation, publish logs), verifies the runtime essentials are present,
    writes the version/checksum file, and produces NEXUS-<version>-portable-win-x64.zip.

    The package is fully portable: unpack anywhere and run NEXUS.App.exe. No installer, no
    registration, no runtime download.

.EXAMPLE
    ./scripts/package-portable.ps1
    ./scripts/package-portable.ps1 -Version 1.0.0
#>
[CmdletBinding()]
param(
    [string]$Source = 'dist',
    [string]$Version = '1.0.0',
    [string]$OutputDirectory = 'artifacts'
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo

if (-not (Test-Path $Source)) {
    throw "Publish output '$Source' not found. Run: dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist"
}

$packageName = "NEXUS-$Version-portable-win-x64"
$staging = Join-Path 'artifacts' "package/$packageName"

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path $staging | Out-Null

# Runtime files only: drop symbols and documentation that no user needs.
$excluded = @('*.pdb', '*.xml', '*.lib', '*.exp', '*.ilk')
Get-ChildItem -Path $Source -Recurse -File | Where-Object {
    $file = $_
    -not ($excluded | Where-Object { $file.Name -like $_ })
} | ForEach-Object {
    $relative = $_.FullName.Substring((Resolve-Path $Source).Path.Length).TrimStart('\')
    $target = Join-Path $staging $relative
    $targetDir = Split-Path -Parent $target
    if (-not (Test-Path $targetDir)) { New-Item -ItemType Directory -Force -Path $targetDir | Out-Null }
    Copy-Item -Path $_.FullName -Destination $target -Force
}

# Runtime essentials: fail loudly instead of shipping a package that cannot start.
$required = @(
    'NEXUS.App.exe',
    'NEXUS.App.dll',
    'NEXUS.Core.dll',
    'Microsoft.WindowsAppRuntime.Bootstrap.dll',
    'Microsoft.WindowsAppRuntime.dll',
    'Microsoft.Data.Sqlite.dll',
    'e_sqlite3.dll',
    'Microsoft.UI.Xaml.dll',
    # Compiled XAML: without the resource map and the .xbf files the app throws
    # XamlParseException on the first LoadComponent and exits immediately.
    'NEXUS.App.pri',
    'MainWindow.xbf',
    'App.xbf',
    'Themes/Theme.xbf',
    'Views/DashboardPage.xbf'
)

$missing = @()
foreach ($name in $required) {
    if (-not (Test-Path (Join-Path $staging $name))) { $missing += $name }
}

# Every page and control must have its compiled markup, not just the ones spot-checked above.
$xbfCount = @(Get-ChildItem -Path $staging -Recurse -Filter '*.xbf' -File).Count
if ($xbfCount -lt 13) { $missing += "expected at least 13 .xbf files, found $xbfCount" }

if ($missing.Count -gt 0) {
    throw "Package is incomplete, missing: $($missing -join ', ')"
}

Copy-Item -Path (Join-Path $repo 'INSTALL.md') -Destination $staging -ErrorAction SilentlyContinue
Copy-Item -Path (Join-Path $repo 'LICENSE') -Destination $staging -ErrorAction SilentlyContinue

$files = Get-ChildItem -Path $staging -Recurse -File
$bytes = ($files | Measure-Object Length -Sum).Sum

$manifest = @"
NEXUS $Version — portable package
Built:      $((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))
Files:      $($files.Count)
Size:       $([math]::Round($bytes / 1MB, 1)) MB
Runtime:    .NET 10 (bundled, self-contained) + Windows App SDK (bundled)
Platform:   Windows 10 1809+ / Windows 11, x64
Entry point: NEXUS.App.exe
Data:       %LOCALAPPDATA%\NEXUS (created on first run; delete it to remove all settings and history)
"@
$manifest | Set-Content -Path (Join-Path $staging 'PACKAGE-INFO.txt') -Encoding UTF8

$zip = Join-Path $OutputDirectory "$packageName.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $staging '*') -DestinationPath $zip -CompressionLevel Optimal

$hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash
$zipInfo = Get-Item $zip

# Detect accidental modification and make the download verifiable without the release page.
$checksumFile = Join-Path $OutputDirectory "$packageName.sha256"
"$hash  $packageName.zip" | Set-Content -Path $checksumFile -Encoding ASCII

Write-Host ''
Write-Host "Package : $($zipInfo.FullName)"
Write-Host "Files   : $($files.Count) (+ manifest)"
Write-Host "Size    : $([math]::Round($zipInfo.Length / 1MB, 1)) MB compressed, $([math]::Round($bytes / 1MB, 1)) MB unpacked"
Write-Host "SHA256  : $hash"
Write-Host "Checksum: $checksumFile"
Write-Host ''
