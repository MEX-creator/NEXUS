# NEXUS

A Windows gaming, network and system maintenance suite built as a real WinUI 3 desktop
application — not a mockup. Every screen is backed by a working service that reads documented
Windows data sources (performance counters, WMI, the registry, the Windows Update COM API, ICMP/TCP
probes, Steam manifests) and every destructive action requires an explicit preview and confirmation.

NEXUS is deliberately honest about its limits: features that would need infrastructure, elevation
or a kernel driver are either implemented read-only or reported as blocked in the product itself
(Settings → Capability status) instead of being faked.

## Status at a glance

| Area | State |
| --- | --- |
| Build (Debug and Release, whole solution) | **Passing**, 0 warnings, 0 errors — on this machine and on a clean CI runner |
| Unit and integration tests | **59 of 59 passed, 0 skipped**, in Debug and Release on a clean `windows-latest` runner (commit `4e540f2`). Never executed on this machine — see the limitation below |
| Application launch and UI | **Rendered on the CI runner**: 9 of 9 pages opened, one screenshot each, 0 errors in the log. Never rendered on this machine |
| Completion messages and settings persistence | **Observed on the runner**: the optimizer scan and the settings save both keep their status text, and an interval changed from 2 s to 5 s survived a restart (the app's own log shows it started with 5 s) |
| Phase 10 validation | Static audit of every project, page, view model, service and test; **14 defects fixed** (listed in [CHANGELOG.md](CHANGELOG.md)) |
| Independent validation | Runbook, per-defect scripts and report template in [VALIDATION.md](VALIDATION.md); source backed up to the private repository `MEX-creator/NEXUS`. The automated part ran on the CI runner; checks that need a person at the screen are still open — see [VALIDATION.md](VALIDATION.md) |
| Personal-use package | `artifacts/NEXUS-0.1.0-portable-win-x64.zip` (85 MB, 530 runtime files, SHA-256 in the packaging output); install, first run, removal and admin-rights notes in [INSTALL.md](INSTALL.md) |

### Environment limitation (this machine only)

Runtime behaviour was observed on a clean GitHub Actions runner, not here. This PC still cannot
load the build: it has **Smart App Control enabled** (`VerifiedAndReputablePolicyState = 1`), and its
application-control policy refuses to load locally built unsigned binaries, so:

* `NEXUS.App.exe` starts, then terminates with `System.IO.FileLoadException: An Application Control
  policy has blocked this file. (0x800711C7)` when the CLR tries to load `NEXUS.App.dll`.
* `dotnet test` fails the same way: the test host cannot load `NEXUS.Tests.dll`.

The code-integrity log names the policy (`{0283ac0f-fff1-49ae-ada1-8a933130cad6}`) and the verdict is
cloud-reputation based: a trivial library built from the same SDK is refused too, while a plain
`net10.0` console assembly loads. Adding a self-signed Authenticode signature did **not** reliably
change the outcome, so signing is not offered as a workaround and no security setting was altered.

Nothing in the repository can change this. To run or test NEXUS on this PC, use a Windows Sandbox (not
enabled here; it needs elevation and a reboot) or a build signed with a certificate that carries
publisher reputation.

What the runner run does and does not prove: it proves that the assemblies load, the test suite
executes, the nine pages render, a scan and a settings save report their outcome, and a saved setting
survives a restart. It does **not** prove layout at other window sizes, keyboard order, the
negative-path checks that need faulty hardware (disk health, missing GPU), or the registry-handle
check. Those are marked open in [VALIDATION.md](VALIDATION.md).

## What is implemented

### Dashboard
Machine identity, CPU / memory / system-drive utilisation, live latency, jitter and loss from the
shared monitor, a rolling latency sparkline, the quality classification, the active game session and
a one-click cleanup preview. Data comes from `HardwareMonitor` (performance counters with a WMI
fallback) and `LatencyMonitor`; nothing is synthesised.

### Network Booster
ICMP, TCP, UDP and DNS diagnostics, gateway and public-IP discovery, local adapter/DNS inventory,
a continuous latency monitor with persistence, and **route comparison**: the same probe set is
measured directly and through a user-defined relay endpoint, then classified with explicit
thresholds (3 ms latency, 8 % jitter, 8 samples minimum).

The comparison measures. It does **not** tunnel. No relay is bundled and no recommendation is
produced from insufficient samples.

### Gaming Center
Steam library discovery (`libraryfolders.vdf` + `appmanifest_*.acf`), manual entries, launching,
and session tracking from the real game process (CPU time, peak working set, duration) persisted to
SQLite. No overlays, no FPS counter and no injected hooks.

### System Optimizer
Preview-first cleanup of 11 explicit cache locations (user temp, crash dumps, WER queues, thumbnail
cache, Chrome/Edge caches, and — only when enabled — Windows\Temp and the Windows Update download
cache). Each item shows its size and why it is blocked; removal goes to the **Recycle Bin**, so it
is reversible. Protected roots (Windows, Program Files, user documents/desktop/downloads) are
refused by `CleanupPolicy`, and in-use items are detected before deletion.

Also: startup management for HKCU/HKLM Run keys and both Startup folders with reversible backups,
Recycle Bin statistics and emptying, and a background-process list where closing a process always
asks first.

### Hardware Monitor
CPU (total and per-core), memory, GPU Engine utilisation, logical volumes and physical disks, and
network adapters, refreshed on the configured interval.

Temperatures are **not** shown: reading them needs a kernel sensor driver. Installing one silently
was rejected; the page states this.

### Driver Manager
Read-only inventory joined from PnP devices (`Win32_PnPEntity` + driver file metadata) and
`Win32_PnPSignedDriver`, plus a driver-only search through the Windows Update COM API
(`Microsoft.Update.Session`, `DriverClass`/`IsDriver` filtering).

Installing or backing up a driver is not automated: it requires elevation and an explicit user
decision, and both are stated on the page.

### Uninstaller
Three-registry-view software inventory (64-bit, 32-bit, per-user) with de-duplication, launching the
registered uninstaller (MSI `/X`, or the registered command line), and **evidence-based** leftover
detection: a leftover is only reported when a concrete artifact matches the application's install
location or publisher, never by guessing from the name.

### Security Center
Read-only audit: Defender status via `Get-MpComputerStatus`, firewall profiles from the registry,
recent update history, UAC and SmartScreen state, startup review and privacy checks. Each finding
links to the Windows settings page that can change it. NEXUS never silently disables Defender or
the firewall.

### Settings
Monitoring target host and port, sample interval, history window, start-minimised, whether
administrator-only cleanup locations are enumerated, storage paths, and an in-product capability
matrix. Every setting is applied: the port selects a TCP probe (port `0` selects ICMP), the history
window sizes the quality calculation, and both behaviour switches act on the real operation.

## Architecture in one paragraph

`NEXUS.Core` holds models, pure calculations (`LinkQuality`, `RouteComparison`), formatting and the
service interfaces. Six implementation projects provide the behaviour: `Infrastructure` (paths,
logging, SQLite with `PRAGMA user_version` migrations, settings/history/profile stores),
`Windows` (counters, WMI, cleanup, startup, processes, software, drivers), `Network` (diagnostics,
latency, routing), `Gaming` (VDF parser, Steam, sessions), `Security` (PowerShell runner, audit).
`NEXUS.App` is the WinUI 3 shell: a DI composition root, singleton view models, nine pages, a
custom title bar and one telemetry service shared by every page.

See [ARCHITECTURE.md](ARCHITECTURE.md) for the dependency rules and data flow.

## Requirements

* Windows 10 1809 or later (developed on Windows 11 build 26300), x64.
* .NET 10 SDK. The repository can use a project-local SDK in `.dotnet/` (see [BUILD.md](BUILD.md)).
* No administrator rights to build or to run; elevation only affects specific operations
  (machine-wide startup entries, Windows\Temp and Windows Update cache cleanup).

## Build

```bash
export PATH="$PWD/.dotnet:$PATH"   # when using the project-local SDK
dotnet build NEXUS.slnx -c Release
dotnet test tests/NEXUS.Tests/NEXUS.Tests.csproj -c Debug
```

The application output is `src/NEXUS.App/bin/<Configuration>/net10.0-windows10.0.19041.0/win-x64/NEXUS.App.exe`
(self-contained, unpackaged).

## Documentation

* [ARCHITECTURE.md](ARCHITECTURE.md) — projects, dependency rules, data flow, persistence.
* [ROADMAP.md](ROADMAP.md) — what is implemented, partial, planned and blocked, with reasons.
* [BUILD.md](BUILD.md) — toolchain, versions, build and publish commands.
* [TESTING.md](TESTING.md) — what the tests cover and how to run them.
* [SECURITY.md](SECURITY.md) — privilege model, destructive operations, data locations.
* [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) — NuGet dependencies and licences.
* [CHANGELOG.md](CHANGELOG.md) — change history.

## Scope statement

NEXUS does not claim to reduce ping, boost FPS or route game traffic. It measures, reports and
cleans up. Route acceleration would need relay infrastructure the project does not have, and
temperature monitoring would need a kernel driver; both are documented as blocked rather than
approximated.
