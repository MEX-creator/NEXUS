# Architecture

## Goals

1. Every displayed value must come from a real Windows or network source.
2. Destructive operations must be previewable, explicit and reversible.
3. Modules must be testable without the UI, and the UI must not contain business logic.
4. The privilege model must be visible: what needs administrator rights is stated, not attempted
   silently.

## Solution layout

```
NEXUS.slnx
src/
  NEXUS.Core            models, pure calculations, formatting, service interfaces
  NEXUS.Infrastructure  paths, logging, SQLite database, stores
  NEXUS.Windows         hardware, cleanup, startup, processes, software, drivers
  NEXUS.Network         diagnostics, latency monitor, route evaluation
  NEXUS.Gaming          Steam VDF parser, library, session tracking
  NEXUS.Security        PowerShell runner, security audit
  NEXUS.App             WinUI 3 shell, view models, pages
tests/
  NEXUS.Tests           unit and Windows-integration tests
```

### Dependency rules

```
NEXUS.Core            ← everything
NEXUS.Infrastructure  → Core
NEXUS.Windows         → Core, Infrastructure
NEXUS.Network         → Core, Infrastructure
NEXUS.Gaming          → Core, Infrastructure
NEXUS.Security        → Core, Infrastructure
NEXUS.App             → all of the above
```

`Core` must not reference any implementation project, and implementation projects must not
reference each other. `App` is the only project that knows concrete types; it resolves them through
`Microsoft.Extensions.DependencyInjection` in `Services/ServiceConfiguration.cs`.

### Why the projects are split this way

* `Windows` is the only project that uses P/Invoke, WMI or performance counters, so platform risk is
  isolated and individually testable.
* `Network` and `Gaming` have no UI dependency, so their parsers and calculations are unit-testable.
* `Core` contains the pure functions (`LinkQuality.FromSamples`, `RouteComparison.Create`,
  `CleanupPolicy`) whose decisions the tests actually assert.

## Core

| File | Responsibility |
| --- | --- |
| `Models/Monitoring.cs` | `SystemSnapshot`, `SystemIdentity`, `CpuSample`, `MemorySample`, `GpuSample`, `DiskVolumeInfo`, `PhysicalDiskInfo`, `NetworkAdapterSnapshot` |
| `Models/Network.cs` | `ProbeTarget`, `ProbeTransport`, `ProbeOutcome`, `LatencySample`, `LinkQuality`, `RouteComparison`, `RouteVerdict`, `RelayEndpoint`, `NetworkIdentity` |
| `Models/Maintenance.cs` | `CleanupItem`, `CleanupScanResult`, `CleanupOutcome`, `StartupEntry`, `ProcessSnapshot`, `OperationLogEntry` |
| `Models/Software.cs`, `Drivers.cs`, `Security.cs`, `Gaming.cs`, `Settings.cs` | Remaining records, `ScanProgress` and `AppSettings.Normalize()` / `AppSettings.ToPrimaryTarget()` |
| `Formatting/Display.cs` | All user-facing number/byte/duration formatting |
| `Configuration/ProbeCatalog.cs` | The published measurement endpoints (Cloudflare, Google, Quad9, Steam CM) |
| `Interfaces/*` | 19 interfaces, one per implementation |

### Pure decision logic

* `LinkQuality.FromSamples(samples, window)` — mean/min/max over the successful samples in the
  window, jitter as the mean absolute difference between consecutive successful round trips, loss as
  the share of failed samples. With no successful sample it reports latency as null and loss as
  100 %; it never invents a value.
* `RouteComparison.Create(...)` — compares direct and relay measurements. A direction is only
  recommended when both paths carry at least 8 samples, the latency improvement clears 3 ms **and**
  8 %, and the relay does not lose more than 1 % more probes than the direct path. Otherwise the
  verdict is `Equivalent`, `DirectPreferred` or `InsufficientData`.
* `CleanupPolicy.Validate(path, requiredRoot)` — refuses anything outside the declared root, any
  protected root, reparse points and system directories; explicit exceptions exist for
  `%WINDIR%\Temp` and `SoftwareDistribution\Download` only.

## Implementation projects

### Infrastructure

* `NexusPaths` — everything writable lives under `%LOCALAPPDATA%\NEXUS` (`data`, `logs`); created on
  start.
* `FileLogger` — rolling text log, one file per day, capped growth, never throws into callers.
* `PrivilegeService` — reports whether the current token is elevated and the matching hint text.
* `Database/SqliteDatabase` — one SQLite file, WAL, `PRAGMA user_version` migrations (currently
  version 1, nine tables).
* `Persistence/Sqlite{Settings,History,Profile}Store` — settings as versioned JSON in a table,
  latency samples and operations as rows, profile data (games, sessions, relays, targets, startup
  backups) as rows.

### Windows

* `Native/NativeMethods` — `GlobalMemoryStatusEx`, `GetPerformanceInfo`, `SHFileOperation`,
  `SHEmptyRecycleBin`. `SHFileOperation` uses the default sequential layout (no `Pack = 1`), so the
  struct is not packed and no stack corruption is possible.
* `Hardware/HardwareMonitor` — performance counters as the primary source, WMI as fallback, GPU
  utilisation from the `GPU Engine` counter set; counters are primed once and reused.
* `Maintenance/CleanupService` — the 11-location catalogue, per-item blocking reasons, Recycle Bin
  removal. Administrator-only locations are skipped unless the setting asks for them.
* `Startup/StartupManager` — Run keys and Startup folders; disabling writes a backup row and moves
  shortcuts, so it can be undone.
* `Processes/ProcessService` — process snapshots with protected/own-process flags.
* `Software/SoftwareInventory`, `WindowsUninstallService` — inventory across three registry views;
  uninstall through the registered command; leftover detection requires evidence.
* `Drivers/DriverService`, `WindowsUpdateSource` — joined inventory and a driver-only Windows Update
  search through the COM API.

### Network

* `Diagnostics/NetworkDiagnostics` — ICMP via `Ping`, TCP connect timing, UDP round trip, DNS
  resolution timing, gateway discovery, public IP lookup.
* `Latency/LatencyMonitor` — bounded ring buffer, one probe per interval, persistence of samples,
  quality recomputation after each probe, `WindowSize` configurable at runtime.
* `Routing/RouteEvaluator` — interleaved direct/relay measurement over a duration and the pure
  comparison from `Core`.

### Gaming

`Steam/KeyValues` is a small, allocation-light VDF parser (needed for `libraryfolders.vdf`),
`SteamLibrary` reads libraries and manifests, `GameLibrary` merges Steam and manual entries,
`GameSessionTracker` follows the game process and persists a session.

### Security

`PowerShell` runs `powershell.exe` with `-NoProfile -NonInteractive`, JSON output and a timeout.
`SecurityAudit` composes Defender, firewall, update, UAC, SmartScreen, startup and privacy findings.
Everything is read-only.

## App

* `App.xaml.cs` — composition root, database initialisation, start-minimised handling, unhandled
  exception logging.
* `MainWindow.xaml` — custom title bar, `NavigationView` with nine destinations, content frame.
* `Services/TelemetryService` — a single hardware loop and a single latency monitor shared by all
  pages; pages subscribe instead of polling. Settings changes restart both loops.
* `Services/DialogService` — content dialogs and pickers, always on the window's `XamlRoot`.
* `Services/UiDispatcher` — marshals background events onto the UI thread.
* `ViewModels/*` — nine view models plus `ViewModelBase` (busy state, status, error, `RunAsync`).
  They are registered as **singletons**: page instances are recreated on navigation, but telemetry
  subscriptions and loaded state must survive.
* `Views/*` — nine pages, all compiled bindings (`x:Bind`), explicit loading, empty and error states.
* `Themes/Theme.xaml` — graphite/navy/cyan palette, typography, card surfaces, converters.

### Threading model

Probe and hardware loops run on the thread pool. Events are raised on those threads and marshalled
by `UiDispatcher` before touching bindable state. SQLite access is short-lived and synchronous
inside `Task.Run`, so the UI never blocks on disk.

### Data flow (example: Dashboard)

```
TelemetryService (hardware loop and latency loop share the configured 1–30 s interval)
      │ SnapshotUpdated / QualityUpdated (background thread)
      ▼
UiDispatcher.TryEnqueue → DashboardViewModel updates observable properties
      ▼
x:Bind OneWay updates the page; Sparkline redraws from LatencySamples
```

## Persistence schema (version 1)

`settings`, `operations`, `latency_samples`, `game_sessions`, `manual_games`, `game_profiles`,
`relay_endpoints`, `probe_targets`, `startup_backups`.

Migrations are additive and guarded by `PRAGMA user_version`; the database is created on first
launch and never deleted by the application.
