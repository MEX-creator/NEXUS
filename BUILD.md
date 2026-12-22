# Build

## Requirements

* Windows 10 1809+ / Windows 11, x64.
* **.NET 10 SDK** (built and verified with 10.0.404).
* Windows SDK build tools come from NuGet (`Microsoft.Windows.SDK.BuildTools`), so no Visual Studio
  installation is required. Visual Studio 2022+ with the Windows App SDK workload is optional.

No administrator rights are needed to build.

## Project-local SDK

The repository was developed with a project-local SDK in `.dotnet/` so the machine's global state
stayed untouched. If that folder exists:

```bash
export PATH="$PWD/.dotnet:$PATH"
dotnet --version           # 10.0.404
```

Otherwise install the .NET 10 SDK normally and omit the `PATH` line.

`.dotnet/`, `bin/`, `obj/` and `.tooling/` are ignored by Git.

## Restore and build

```bash
dotnet restore NEXUS.slnx
dotnet build NEXUS.slnx -c Debug
dotnet build NEXUS.slnx -c Release
```

The solution has a single platform, `x64`, declared in `NEXUS.slnx`; projects set
`<Platforms>x64</Platforms>`, so `-p:Platform=x64` is unnecessary.

Expected result: `Build succeeded` with **zero warnings** in both configurations.

A single project can be built directly:

```bash
dotnet build src/NEXUS.App/NEXUS.App.csproj -c Debug
```

## Run

```bash
./src/NEXUS.App/bin/Debug/net10.0-windows10.0.19041.0/win-x64/NEXUS.App.exe
```

The application is **unpackaged** (`WindowsPackageType=None`), **self-contained** and
Windows App SDK self-contained, so the `win-x64` output folder is a complete deployment: copy it
anywhere and run `NEXUS.App.exe`. No runtime install, no MSIX registration.

> On a machine with **Smart App Control** enabled, the CLR refuses to load the unsigned
> `NEXUS.App.dll` (`0x800711C7`) and the app exits immediately. That is a machine policy, not a
> build problem. See the limitation section in [README.md](README.md).

## Test

```bash
dotnet test tests/NEXUS.Tests/NEXUS.Tests.csproj -c Debug
```

See [TESTING.md](TESTING.md) for what is covered and for the current execution limitation.

## Publish

```bash
dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -r win-x64 --no-self-contained false -o dist
```

`RuntimeIdentifier` and `SelfContained` are already set in the project file, so plain
`dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist` also works. The `dist` folder is
the redistributable output; there is no installer and no code signing.

## Package and release

```powershell
./scripts/package-portable.ps1 -Version 1.1.0
./scripts/build-installer.ps1 -Version 1.1.0
```

`package-portable.ps1` reads `dist/`, drops debug symbols and XML documentation, checks the runtime
essentials and the compiled XAML files are present, adds `INSTALL.md`, `LICENSE` and
`PACKAGE-INFO.txt`, and writes `artifacts/NEXUS-1.1.0-portable-win-x64.zip` and
`artifacts/NEXUS-1.1.0-portable-win-x64.sha256`.

`build-installer.ps1` compiles `installer/NEXUS.iss` with Inno Setup 6 against `dist/` and writes
`artifacts/NEXUS-1.1.0-setup-x64.exe` and `artifacts/NEXUS-1.1.0-setup-x64.sha256`. The setup
program installs per user by default (`%LOCALAPPDATA%\Programs\NEXUS`, no administrator rights),
offers an all-users install when started as administrator, adds **NEXUS** and **Uninstall NEXUS**
to the Start menu, offers an optional desktop shortcut and registers an uninstaller in Windows
Settings. It needs Inno Setup 6:

```powershell
winget install JRSoftware.InnoSetup
```

### Signing the setup program

`build-installer.ps1` signs the setup program when these environment variables are set:

| Variable | Value |
| --- | --- |
| `WINDOWS_SIGNING_PFX_BASE64` | A code-signing certificate (`.pfx`), base64 encoded |
| `WINDOWS_SIGNING_PFX_PASSWORD` | The `.pfx` password |

It signs with `signtool.exe` from the Windows 10 SDK and a DigiCert timestamp. Without the
variables the setup program is built unsigned and the script says so. In GitHub Actions, add the
same two names as repository secrets and the release workflow signs automatically. A
self-signed certificate is not a substitute: Windows shows the same warning unless the certificate
is trusted on the user's PC.

### Publishing a release

1. Set the version in `Directory.Build.props` (and `app.manifest`), update the default `-Version`
   in `scripts/package-portable.ps1` and `scripts/build-installer.ps1`, and add the matching
   `## [X.Y.Z]` section to `CHANGELOG.md`.
2. Commit and push to `master`.
3. Tag and push the tag: `git tag v1.1.0 && git push origin v1.1.0`.

`.github/workflows/release.yml` then builds and tests Release, packages the portable zip and the
setup program, and creates the GitHub Release with both files, their `.sha256` files and the
CHANGELOG section as notes. The tag must match the version in `Directory.Build.props`, or the job
stops. A manual `workflow_dispatch` run of the same workflow builds and packages without creating
a release.

## Pinned versions

| Package | Version |
| --- | --- |
| Microsoft.WindowsAppSDK | 1.8.260921001 (resolves WinUI 1.8.260803003) |
| Microsoft.Windows.SDK.BuildTools | 10.0.26100.7175 |
| CommunityToolkit.Mvvm | 8.4.2 |
| Microsoft.Data.Sqlite | 10.0.15 |
| System.Management | 10.0.15 |
| System.Diagnostics.PerformanceCounter | 10.0.15 |
| Microsoft.Extensions.DependencyInjection | 10.0.15 |
| xunit | 2.9.3 |
| xunit.runner.visualstudio | 2.8.2 |
| Microsoft.NET.Test.Sdk | 18.12.0 |

`NuGet.config` points at nuget.org only, so restore is reproducible on a machine without a
user-level NuGet configuration.

## Targets

* `TargetFramework`: `net10.0-windows10.0.19041.0`
* `TargetPlatformMinVersion`: `10.0.17763.0`
* `PlatformTarget`: `x64` (set once in `Directory.Build.props`)

## Known build gotchas

* `Space`/quote issues: none; paths with spaces work.
* The XAML compiler reports its real error as `WMC9999 ... Could not find any resources` when a
  **C# compile error** exists in the same pass (there is no assembly for markup pass 2). Fix the
  C# error first; the "internal error" disappears with it.
* `x:Bind` does not support WPF-only options such as `TargetNullValue` or `UpdateSourceTrigger`, and
  it does not support `<Run>` children. Both were removed during development.
* A method named `FooAsync` with `[RelayCommand]` generates `FooCommand` (the `Async` suffix is
  stripped), not `FooAsyncCommand`.
