# NEXUS

**Gaming · Network · System** — a Windows monitoring and maintenance suite built as a real WinUI 3
desktop application.

NEXUS shows what your PC is doing and helps you clean it up: live hardware readings, latency and
jitter measurement, cleanup of known cache locations, startup and process management, software and
driver inventory, and a read-only security audit. Every screen is backed by a working service that
reads documented Windows sources (performance counters, WMI, the registry, the Windows Update COM
API, ICMP/TCP probes, Steam manifests).

NEXUS is deliberately honest about its limits. Features that would need relay servers, a kernel
driver or administrator rights are either read-only or reported as blocked in the product itself
(Settings → Capability status), never faked.

## Download

Get the latest version from the
**[Releases page](https://github.com/MEX-creator/NEXUS/releases/latest)**.

| File | What it is |
| --- | --- |
| `NEXUS-1.1.0-setup-x64.exe` | Setup program. Adds **NEXUS** to the Start menu, optional desktop shortcut and an uninstaller in Windows Settings |
| `NEXUS-1.1.0-setup-x64.sha256` | SHA-256 checksum of the setup program |
| `NEXUS-1.1.0-portable-win-x64.zip` | Portable copy, about 88 MB. Unpack and run `NEXUS.App.exe`; nothing is installed |
| `NEXUS-1.1.0-portable-win-x64.sha256` | SHA-256 checksum of the portable zip |

* Windows 10 1809 or later, or Windows 11 — **x64**.
* Both downloads bundle the .NET 10 runtime and the Windows App SDK. No runtime install is needed.
* Administrator rights are **not** needed. The setup program installs for your account in
  `%LOCALAPPDATA%\Programs\NEXUS` by default; an administrator can choose an all-users install.
* Both options keep settings, history and logs in `%LOCALAPPDATA%\NEXUS`.

**Important:** the published files are not code-signed. On a PC where **Smart App Control** is
enforcing, Windows refuses to load unsigned builds and NEXUS exits at once; the log folder is not
created. Do not disable Smart App Control for this app. Run NEXUS on a PC where it is off, such as
a fresh Windows 11 virtual machine. On first launch Windows may also show a SmartScreen prompt for
an unsigned file; choose **More info → Run anyway** only if you obtained the files from this
project. The release workflow can sign the setup program when a code-signing certificate is
configured (see [BUILD.md](BUILD.md)).

Verify a download — compare the hash with the matching `.sha256` file:

```powershell
Get-FileHash .\NEXUS-1.1.0-setup-x64.exe -Algorithm SHA256
Get-Content .\NEXUS-1.1.0-setup-x64.sha256
```

Full instructions, first-run data locations, Start menu entries, removal and troubleshooting are in
[INSTALL.md](INSTALL.md).

## Screenshots

Captured on a clean Windows runner during the automated UI check (every page opened, no error in
the log).

![Dashboard](docs/screenshots/01-dashboard.png)

| | |
| --- | --- |
| ![Network Booster](docs/screenshots/02-network.png) **Network Booster** — latency, jitter, loss, diagnostics and route comparison | ![System Optimizer](docs/screenshots/04-optimizer.png) **System Optimizer** — preview-first cleanup, startup apps, processes, Recycle Bin |
| ![Gaming Center](docs/screenshots/03-gaming.png) **Gaming Center** — Steam library, manual entries, session tracking | ![Hardware Monitor](docs/screenshots/05-hardware.png) **Hardware Monitor** — CPU, memory, GPU, volumes, disks, adapters |
| ![Driver Manager](docs/screenshots/06-drivers.png) **Driver Manager** — installed drivers and Windows Update offers | ![Uninstaller](docs/screenshots/07-uninstaller.png) **Uninstaller** — registered programs, uninstall, leftover check |
| ![Security Center](docs/screenshots/08-security.png) **Security Center** — read-only Defender, firewall, update and privacy audit | ![Settings](docs/screenshots/09-settings.png) **Settings** — target, interval, history window, capability status |

## What it does

### Dashboard
Machine identity, CPU / memory / system-drive use, live latency, jitter and loss from the shared
monitor, a rolling latency sparkline, the quality classification, the active game session and a
one-click cleanup preview.

### Network Booster
ICMP, TCP, UDP and DNS diagnostics, gateway and public-IP discovery, adapter and DNS inventory, a
continuous latency monitor with history, and **route comparison**: the same probes are measured
directly and through a relay endpoint you enter. The comparison measures; it does not tunnel, and
it makes no recommendation without enough samples.

### System Optimizer
Preview-first cleanup of 11 explicit cache locations (user temp, crash dumps, WER queues, thumbnail
cache, browser caches, and — only when enabled — Windows Temp and the Windows Update download
cache). Each item shows its size and blocking reason. Removal goes to the **Recycle Bin**, so it is
reversible. Protected roots are refused, and in-use items are detected before removal.

Also: startup management for HKCU/HKLM Run keys and both Startup folders with reversible backups,
Recycle Bin statistics and emptying, and a background-process list where closing a process always
asks first.

### Gaming Center
Steam library discovery (`libraryfolders.vdf` and `appmanifest_*.acf`), manual entries, launching,
and session tracking from the real game process, saved to SQLite. No overlays or injected hooks.

### Hardware Monitor
CPU (total and per-core), memory, GPU Engine use, logical volumes, physical disks (with disk
health) and network adapters, refreshed on your interval. Temperature is not shown because it
needs a kernel sensor driver; the page says so.

### Driver Manager
Read-only inventory from PnP device and signed-driver data, problem devices, and a driver-only
search through Windows Update. Installing or backing up a driver is not automated; it needs
elevation and your decision.

### Uninstaller
Installed programs from three registry views (64-bit, 32-bit, per-user), de-duplicated. Runs the
program's own uninstaller. A leftover is reported only when a concrete file matches the install
location, never by guessing from the name.

### Security Center
Read-only audit: Defender status, firewall profiles, recent updates, UAC and SmartScreen state,
startup review and privacy settings. Each finding links to the Windows settings page that can
change it. NEXUS never changes Defender or the firewall.

### Settings
Monitor host and port (port 0 = ICMP, a port = TCP), sample interval, history window, start
minimised, admin-only cleanup locations, storage paths, and the in-product capability matrix.

## What it does not do

* No relay acceleration or tunnelling. The route comparison only measures.
* No FPS counter, overlay or game injection.
* No temperature sensors (needs a kernel driver, which is not installed).
* No driver installation or backup.
* No telemetry. The only network traffic is the probes you see in `ProbeCatalog`, a public-IP
  lookup and the Windows Update query.

## Validation

Observed on a clean GitHub Actions runner (`windows-latest`), where unsigned assemblies load:

* **Release build:** the `v1.0.0` release workflow built, tested and packaged the tagged commit
  (run 51057179808). Build succeeded in Debug and Release with 0 errors.
* **Release 1.1.0:** the `v1.1.0` release workflow built, tested and packaged the tagged commit
  (run 51096613587). It published the portable zip (92,548,715 bytes, SHA-256
  `421993398FC879AE31F814F8282F8BFAFA784A5C6AA2A4D73B913D8063771234`) and the setup program
  (63,379,511 bytes, SHA-256
  `37F1EF7DB96C5F0ECB1021256BA41E6718C63A781106750BE2ADB5DAE7DA4F01`), built unsigned.
* **Tests:** 59 of 59 test cases passed, 0 failed, 0 skipped — in Debug and Release (run
  51057173767) and again in Release in the release workflows (runs 51057179808 and 51096613587).
  See [TESTING.md](TESTING.md) for what the tests cover.
* **UI:** all 9 pages opened through UI Automation with one screenshot each and 0 errors in the log
  (run 51057173767; screenshots in [docs/screenshots](docs/screenshots) are from run 48312048233).
* **Behaviour:** the optimizer scan and the settings save kept their completion text, and an
  interval changed from 2 s to 5 s survived an app restart (`scanStatusMessage=True
  saveStatusMessage=True persisted=True logErrors=0`, run 51057173767).
* **UI validation 1.1.0:** `scripts/ui-validation.ps1` ran the [VALIDATION.md](VALIDATION.md)
  checks through UI Automation on the runner (commit `fb9f12a`, run 51576434166; app source equals
  the `v1.1.0` tag). Result: 21 Pass, 5 Partial, 1 Not verified, 2 Fail. It found a defect in
  closing a background process: the process exits and the history records it, but its row stays
  in the list until a manual Refresh and the status line stays blank (checks 8 and 15, D2). The
  other results and evidence are in [VALIDATION.md](VALIDATION.md). The validation job fails until
  this defect is fixed.

The release workflow rebuilds, re-tests and repackages every tagged version (`v*`), so each release
zip is built from the tagged commit by the same pipeline.

Not yet verified by a person at the screen: layout at other window sizes and Enter/arrow-key
navigation; and negative paths that need faulty hardware (a non-healthy disk, a machine with no
GPU). The uninstall action itself was not run. The full runbook and results are in
[VALIDATION.md](VALIDATION.md).

The setup program was built and its version information and icon were checked locally, but it was
not installed on any PC yet: install, Start menu entries and uninstall are not verified by a run.

This development PC cannot load its own unsigned builds (Smart App Control, `0x800711C7`), so
nothing here was run locally on it. That is a machine policy, not a code defect.

## Build from source

Requirements: Windows 10 1809+ x64 and the **.NET 10 SDK**. No Visual Studio is required.

```bash
# The repository may carry a project-local SDK in .dotnet/
export PATH="$PWD/.dotnet:$PATH"

dotnet build NEXUS.slnx -c Release
dotnet test tests/NEXUS.Tests/NEXUS.Tests.csproj -c Debug
dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist
./scripts/package-portable.ps1 -Version 1.1.0
./scripts/build-installer.ps1 -Version 1.1.0   # needs Inno Setup 6: winget install JRSoftware.InnoSetup
```

`dist/` is a self-contained, unpackaged deployment: copy it anywhere and run `NEXUS.App.exe`.
See [BUILD.md](BUILD.md) for details and for the release steps.

## Documentation

* [INSTALL.md](INSTALL.md) — download, first run, administrator-only features, removal, troubleshooting.
* [ARCHITECTURE.md](ARCHITECTURE.md) — projects, dependency rules, data flow, persistence.
* [ROADMAP.md](ROADMAP.md) — what is implemented, partial, planned and blocked, with reasons.
* [BUILD.md](BUILD.md) — toolchain, build, publish and release steps.
* [TESTING.md](TESTING.md) — test coverage and how to run the suite.
* [VALIDATION.md](VALIDATION.md) — validation runbook and results.
* [SECURITY.md](SECURITY.md) — privilege model, destructive operations, data locations.
* [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) — NuGet dependencies and licences.
* [CHANGELOG.md](CHANGELOG.md) — change history.

## Licence

NEXUS is released under the [MIT licence](LICENSE). Bundled third-party components keep their own
licences; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Data lives in `%LOCALAPPDATA%\NEXUS` (`data\nexus.db` and `logs\*.log`). Nothing is written
outside it except the changes you explicitly ask for.
