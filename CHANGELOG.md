# Changelog

All notable changes to NEXUS. The project follows a simple phase-based history; versions before
1.0 are development snapshots.

## [1.1.0] — 2026-12-22

Adds a setup program (installer) next to the portable package.

### Added
* **Setup program** — `installer/NEXUS.iss` (Inno Setup 6) and `scripts/build-installer.ps1` build
  `NEXUS-1.1.0-setup-x64.exe`. It installs per user by default
  (`%LOCALAPPDATA%\Programs\NEXUS`, no administrator rights), offers an all-users install into
  `C:\Program Files\NEXUS` when started as administrator, adds **NEXUS** and **Uninstall NEXUS** to
  the Start menu, offers an optional desktop shortcut, shows the MIT licence before installing and
  registers an uninstaller in Windows Settings. Settings, history and logs in
  `%LOCALAPPDATA%\NEXUS` are left in place on uninstall.
* **Optional code signing** — when the repository secrets `WINDOWS_SIGNING_PFX_BASE64` and
  `WINDOWS_SIGNING_PFX_PASSWORD` hold a code-signing certificate and its password, the release
  workflow signs the setup program with signtool and a DigiCert timestamp. Without the secrets the
  setup program is built unsigned and the build log says so.
* **Release assets** — the release workflow publishes the setup program and its `.sha256` file
  next to the portable zip and checksum.
* **Documentation** — README and `INSTALL.md` describe the setup program, Start menu entries,
  uninstall and verification; `BUILD.md` documents building and signing the setup program.

### Changed
* Version raised to 1.1.0 in `Directory.Build.props`, `app.manifest`, the assembly version shown
  in Settings and the packaging scripts.

## [1.0.0] — 2026-12-22

The first published release. Same feature set as the 0.1.0 validation build.

### Added
* **MIT licence** — `LICENSE` at the repository root; the file is also placed in the portable
  package, and the README and third-party notices state the licence.
* **Application icon** — multi-size `.ico` (16–128 px) embedded in `NEXUS.App.exe` (dark rounded
  square, cyan-to-blue accent bar, white N). Larger sizes are capped because the .NET SDK's icon
  reader rejects PNG entries and any 256 px entry (`CS7065`).
* **Screenshots in the repository** — `docs/screenshots/` holds the nine pages captured by the UI
  smoke run on the clean CI runner; the README shows them.
* **GitHub release pipeline** — `.github/workflows/release.yml` runs on a `v*` tag: Release build,
  the test harness (fails on zero executed tests), publish, portable zip plus a `.sha256` checksum
  file, and a GitHub Release whose notes come from this file. A manual run builds and packages
  without publishing.
* **Checksum file** — `scripts/package-portable.ps1` now writes
  `NEXUS-<version>-portable-win-x64.sha256` next to the zip.
* **Download section** — README now opens with the download, verification steps and screenshots;
  `INSTALL.md` and `BUILD.md` describe both the download and the release flow.

### Changed
* Version raised to **1.0.0** in `Directory.Build.props`, `app.manifest`, the assembly version shown
  in Settings and the packaging script default.

### Fixed
* **Network page: the target selector now shows the target that is really monitored.** The shared
  monitor builds its probe from Settings with the id `primary`, which is not in the target
  catalogue, so the selector fell back to the first entry while the state line showed the configured
  target. The selector now matches on host, port and transport and inserts the active target when the
  catalogue has no equivalent. Confirmed on the runner: selector reads “Cloudflare HTTPS
  `1.1.1.1:443` (Tcp)”, the same endpoint as the state line (runs 48310552088 and 48312048233).

## [0.1.0] — unreleased, **frozen for independent validation on 2026-12-07**

Feature development stopped at this point. Validation artifacts: `dist/` (Release publish, 448
files, 220 MB), `artifacts/NEXUS-0.1.0-source-frozen-2026-12-07.zip` (source snapshot, 130 files),
`artifacts/test-run.log` and `artifacts/publish.log`.

### Validated on a clean CI runner (commit `4e540f2`, run 47861122512)

* **The suite executes and passes.** 59 of 59 test cases passed in Debug and in Release, 0 failed,
  0 skipped, on `windows-latest`. Until this run the suite had only ever compiled on the development
  machine, where an Application Control policy refuses to load it.
* **The application runs.** Every one of the nine pages was opened through UI Automation with a
  screenshot each and no error in the log, and the pages showed values read from that machine.
* **D1 proven.** The optimizer's “Scan finished in 0s.” and the settings page's “Settings saved and
  monitoring restarted with the new target.” stayed visible after the operations completed, which is
  the defect fixed in phase 10.
* **A saved setting survives a restart.** The interval was changed from 2 s to 5 s through UI
  Automation, the app was restarted, and the value read back as 5; the application log independently
  recorded “Telemetry started: `1.1.1.1:443` (Tcp) every 5s”. The first attempt could not write the
  NumberBox at all — it exposes `RangeValue`, not `Value` — so the automation now tries both and the
  Edit child as a last resort.
* **Network page: the target selector showed the wrong target.** The state line read “Monitoring
  `1.1.1.1:443` (Tcp)” while the selector above it showed “Local gateway `10.1.0.1` (icmp)”. The
  shared monitor builds its probe from Settings with the id `primary`, which the target catalogue does
  not contain, so the id lookup failed and the selector fell back to the first entry. It now matches
  on host, port and transport and inserts the active target when nothing matches. Run 48310552088
  re-ran the page visit: the selector and the state line both read `1.1.1.1:443` (Tcp).
* README, ROADMAP, TESTING and VALIDATION now state these results with their evidence instead of
  “written, not executed”. D2 to D5, keyboard order and window sizes remain open.

### Personal-use packaging and completion
* `scripts/package-portable.ps1` — builds the portable zip from the publish output, strips debug symbols, verifies the eight runtime essentials (`NEXUS.App.exe`, both bootstrap/runtime DLLs, SQLite, `Microsoft.UI.Xaml.dll`, …), writes `PACKAGE-INFO.txt` and prints the SHA-256. Result: 530 files, 85.3 MB compressed, 218 MB unpacked.
* `INSTALL.md` — portable install, first-run data locations, features that need administrator rights, Smart App Control behaviour, updating, removal and troubleshooting.
* Drivers page: the Windows Update list now shows an explicit empty state after a successful scan that offered nothing. The flag is only set after a successful scan, so the message never appears before the first query.
* Removed `src/NEXUS.Windows/NEXUS.System.csproj`, a stray duplicate project file left over from the rename that was not part of the solution.

### Validation harness
* `scripts/validate.ps1` — runs the suite, parses the TRX file and **fails when zero tests execute**,
  because `dotnet test` exits 0 while skipping a blocked assembly.
* `scripts/smoke.ps1` — launches the published app, records liveness, window title and handle, exit
  code, database creation and the log tail; never deletes `%LOCALAPPDATA%\NEXUS`.
* `.github/workflows/windows-ci.yml` — clean-runner builds (Debug and Release), both test
  configurations through the harness, Release publish and an informational smoke launch.
* `VALIDATION.md` — runbook, per-page checklist, scripts for the five newly fixed defects, result
  table and the five report categories.

### Added

**Core**
* Domain models for monitoring, network, maintenance, software, drivers, security, gaming and
  settings.
* Pure decision logic: `LinkQuality.FromSamples`, `RouteComparison.Create` (thresholds: 3 ms,
  8 %, 8 samples), `CleanupPolicy.Validate`, `AppSettings.Normalize`.
* `Display` formatting helpers and the published `ProbeCatalog` measurement endpoints.
* 19 service interfaces.

**Infrastructure**
* Project-local paths under `%LOCALAPPDATA%\NEXUS`, rolling file logger, privilege detection.
* SQLite database with `PRAGMA user_version` migrations (schema version 1, nine tables) and
  settings, history and profile stores. No EF Core.

**Windows**
* Hardware monitor: performance counters with WMI fallback, GPU Engine utilisation, volumes,
  physical disks, adapters.
* Cleanup: 11 explicit locations, per-item blocking reasons, Recycle Bin removal, protected-root
  refusal, administrator locations skipped unless enabled.
* Startup manager with reversible backups; process service; Recycle Bin service.
* Software inventory across three registry views; uninstaller with evidence-based leftovers.
* Driver inventory and driver-only Windows Update query.

**Network**
* ICMP/TCP/UDP/DNS diagnostics, gateway and public IP discovery.
* Bounded latency monitor with persistence and a runtime-configurable window.
* Interleaved direct/relay route comparison.

**Gaming**
* VDF parser, Steam library and manifest discovery, manual entries, process-based session tracking.

**Security**
* Read-only audit: Defender, firewall, update history, UAC, SmartScreen, startup review, privacy.

**Application**
* WinUI 3 shell: custom title bar, `NavigationView`, nine pages (Dashboard, Network Booster, Gaming
  Center, System Optimizer, Hardware Monitor, Driver Manager, Uninstaller, Security Center,
  Settings), dark graphite/navy/cyan design system, `Sparkline` control, converters.
* Dependency-injection composition root with singleton view models.
* `TelemetryService` providing one shared hardware loop and one shared latency monitor.
* Settings now drive the latency window, start-minimised behaviour and whether administrator-only
  cleanup locations are enumerated.

**Tests**
* 58 test methods across eight files covering link quality, route comparison, cleanup policy,
  command-line parsing, the VDF parser, database migrations and persistence, monitoring-target
  derivation, and Windows integration.

**Documentation**
* README, ARCHITECTURE, ROADMAP, BUILD, TESTING, SECURITY, THIRD-PARTY-NOTICES, CHANGELOG.

### Fixed during development

* XAML markup pass 2 failed with an unlocalisable `WMC9999` error: the underlying cause was always a
  C# compile error in the same pass (no local assembly for pass 2), plus `x:Bind` constructs that are
  not supported (`TargetNullValue`, `UpdateSourceTrigger`, `x:Bind` inside `<Run>`).
* A command binding referenced `RunCommandAsyncCommand`; the toolkit strips the `Async` suffix, so the
  generated name is `RunCommandCommand`. The method and binding were renamed to
  `RefreshInventoryAsync` / `RefreshInventoryCommand`.
* `AppWindow.Minimize()` does not exist; minimising now goes through `OverlappedPresenter`.
* Solution file rebuilt: it listed a deleted project (`NEXUS.System.csproj`) and had no `x64`
  platform, so `dotnet build NEXUS.slnx` failed on configuration resolution.
* Assembly name could not be `NEXUS.System` (namespace collisions); the project is `NEXUS.Windows`.

### Fixed during phase 10 validation (static audit, no runtime)

* **The monitoring port did nothing.** `PrimaryTargetPort` was saved and shown in Settings, but the
  shared monitor always built an ICMP probe with no port. `AppSettings.ToPrimaryTarget()` now derives
  the probe from the settings — a configured port measures a TCP connection, port `0` selects ICMP —
  and the Settings page states this. The interval box also allowed 60 s while normalisation clamped
  to 30 s; the UI now matches the clamp.
* **All-users startup shortcuts were restored to the wrong account.** Disabling a shortcut in the
  all-users Startup folder and re-enabling it moved it into the current user's folder. Restoration
  now targets the folder the entry came from, and the disabled entry reports that it needs elevation.
* **Multi-GPU systems showed one aggregate utilisation twice.** The single Windows GPU Engine figure
  was attached to every adapter as if measured per GPU. Only the primary adapter carries it; the
  others explain that Windows does not expose per-adapter utilisation.
* **Privacy links all pointed at location settings.** Microphone and camera rows opened the location
  page. Each capability now links to its own page, and the UAC finding opens
  `UserAccountControlSettings.exe` instead of the privacy page.
* **A dialog could hang if the window did not exist yet.** `UiDispatcher.Post` dropped the work
  silently while `DialogService` awaited a task that could then never complete. `Post` now reports
  whether it queued, and dialogs resolve as declined/cancelled instead of blocking.
* **The Dashboard's "Active game" tile was a constant.** It now follows game-session start and
  completion events instead of always reading "No active session".
* **Network page inconsistencies.** The page had no status line (every other page has one) and its
  Start/Stop buttons were always enabled. Both are fixed; the buttons also block double submission.
* **Test quality.** `CleanupPolicyTests.TraversalCannotEscapeIntoProtectedLocations` carried
  `[InlineData]` values it never asserted; it now checks that the exact protected file is refused when
  its own parent is the declared cleanup root. Added `PrimaryTargetTests` (4 methods) for the new
  target derivation.
* **Success messages were erased before they could be seen.** `ViewModelBase.RunAsync` set the progress text, ran the operation, then cleared `StatusMessage` unconditionally — so every outcome a page reported ("Recycle Bin emptied.", "Scan finished in 0.4 s.", "Settings saved…") vanished. It now clears only the placeholder.
* **Closing a process did not refresh the list.** The handler called the refresh helper inside `RunAsync`, whose `IsBusy` guard makes a nested call return immediately, leaving the list stale until a manual refresh. The refresh now runs after the operation.
* **Disk health was always green.** The hardware page bound the health text to `SuccessBrush` regardless of the reported status, so a failing disk looked healthy. The colour now derives from the status.
* Added an empty state to the Graphics card for machines where Windows reports no adapter, and disposed a registry handle the security audit left open.
* Removed two injected loggers (`DashboardViewModel`, `OptimizerViewModel`) that were never used, and two unused `System.Management` package references (`NEXUS.Gaming`, `NEXUS.Security` — WMI is only used by `NEXUS.Windows`).
* Documentation corrections: the architecture document listed model types that do not exist (`CpuSnapshot`, `ProbeResult`, `LinkVerdict`), claimed `LinkQuality` classifies samples (it does not; `RouteComparison` does), described a jitter threshold the comparison does not use, and counted 17 interfaces where there are 19.

### Known limitations

* **Not run on this machine.** Smart App Control blocks loading the unsigned application and test
  assemblies (`0x800711C7`, code-integrity policy `{0283ac0f-fff1-49ae-ada1-8a933130cad6}`), so no UI
  behaviour and no test result has been observed here — not even in phase 10. Signing a build with a
  self-signed certificate did not reliably change the outcome, and no security setting was altered to
  work around it. See [TESTING.md](TESTING.md).
* Relay acceleration, temperature sensors, driver installation/backup and FPS measurement are
  blocked by design; see [ROADMAP.md](ROADMAP.md).
* `CommunityToolkit` warning MVVMTK0045 (partial properties for NativeAOT) is suppressed in
  `.editorconfig` with the rationale that NEXUS is not an AOT application.
