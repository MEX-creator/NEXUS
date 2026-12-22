# Roadmap

> **Status: 1.1.0 adds the setup program (installer).** 1.0.0 was the first published release. The feature set is the validated 0.1.0 build:
> builds, the 59 test cases, the nine rendered pages, the completion status messages and a setting
> that survived a restart were all observed on a clean CI runner (results in
> [VALIDATION.md](VALIDATION.md)). The portable package is published on the GitHub Releases page as
> `NEXUS-1.0.0-portable-win-x64.zip` ([INSTALL.md](INSTALL.md)). Still open: the checks that need a
> person at the screen, and the negative paths that need faulty hardware. Everything below describes
> what exists in the build, not a plan to extend it.

Status vocabulary:

* **Implemented** — working, real data, no placeholders.
* **Implemented (measurement)** — does the measurement part; no claim beyond it.
* **Partial** — works, with a documented gap.
* **Blocked** — deliberately not implemented; the reason is listed.
* **Planned** — not started.

The same matrix is shown in the product (Settings → Capability status) so it cannot drift from the
documentation unnoticed.

## Phase 0 — Toolchain and skeleton — Implemented

Project-local .NET 10 SDK, pinned NuGet versions, solution of eight projects, nullable reference
types, analyzers, `.editorconfig`, `NuGet.config`, `Directory.Build.props`. Minimal WinUI 3 probe
built before any product code.

## Phase 1 — Core domain — Implemented

Models, 19 interfaces, `LinkQuality`, `RouteComparison`, `Display` formatting, `ProbeCatalog`,
`AppSettings.Normalize()`.

## Phase 2 — Infrastructure — Implemented

Paths, rolling file logger, privilege detection, SQLite database with `PRAGMA user_version`
migrations (nine tables), settings/history/profile stores.

## Phase 3 — Windows integration — Implemented

| Module | State | Notes |
| --- | --- | --- |
| Hardware monitoring | Implemented | Performance counters first, WMI fallback, GPU Engine counters, volumes, disks, adapters |
| Cleanup | Implemented | 11 explicit locations, preview, Recycle Bin, protected roots, in-use detection |
| Startup management | Implemented | HKCU/HKLM Run + Startup folders, reversible backups; machine-wide needs elevation |
| Recycle Bin | Implemented | Query and empty through the shell API |
| Processes | Implemented | Snapshots with protected flags; closing always confirms |
| Software inventory | Implemented | Three registry views with de-duplication |
| Uninstall | Implemented | Registered uninstaller, MSI `/X`, evidence-based leftovers |
| Driver inventory | Implemented | `Win32_PnPEntity` + `Win32_PnPSignedDriver` joined with file metadata |
| Driver updates | Implemented (query only) | Windows Update COM API, drivers only |

## Phase 4 — Network — Implemented (measurement only)

ICMP/TCP/UDP/DNS diagnostics, gateway and public IP, continuous latency monitor with persistence,
relay route comparison with explicit thresholds.

**Blocks:** relay acceleration / tunnelling. This needs relay servers, WireGuard/Wintun integration
and a privacy and abuse model. A ping comparison is not ExitLag-equivalent routing and is not
presented as such.

## Phase 5 — Gaming — Implemented (no overlays)

Steam library and manifests, manual entries, launching, session tracking and persistence.

**Blocks:** frame-rate measurement and in-game overlays. Both need either an injected overlay or an
ETW/PresentMon-class integration; neither is included, so no FPS claim is made anywhere.

## Phase 6 — Security — Implemented (read-only)

Defender, firewall, update history, UAC/SmartScreen, startup review, privacy checks, with links to
the Windows settings that can change them.

**Blocks:** automated hardening. NEXUS never changes Defender or firewall state on its own.

## Phase 7 — UI — Implemented (rendered on the CI runner)

Nine pages, custom title bar, design system, singleton view models, one shared telemetry service,
loading/empty/error states, `Sparkline` control, converters.

Every page was opened through UI Automation on the runner: 9 of 9 selected, one screenshot each, no
error in the application log. The pages showed real values from that machine (CPU, memory, free
space, latency to `1.1.1.1:443`, 59 installed applications, live process names). Still unverified:
layout at other window sizes, keyboard order, and any control that no automated step pressed.

The development machine still cannot load the assembly (Smart App Control, `0x800711C7`), so the
screenshots and the text dumps come from the runner only.

## Phase 8 — Tests — Executed on the CI runner

58 test methods in eight files, 59 cases (see [TESTING.md](TESTING.md)). On the runner: 59 executed,
59 passed, 0 failed, 0 skipped, in Debug and Release. On this machine `dotnet test` still cannot load
the test assembly for the application-control reason.

## Phase 9 — Documentation — Implemented

This document set.

## Phase 12 — Installer 1.1.0 — Implemented

Inno Setup script `installer/NEXUS.iss` and `scripts/build-installer.ps1`: per-user (or optional
all-users) install, Start menu entries for NEXUS and the uninstaller, optional desktop shortcut,
in-product uninstall entry, checksum file. The release workflow builds the installer, signs it when
a code-signing certificate is supplied as secrets, and publishes it with the portable zip.

## Phase 11 — Release 1.0.0 — Implemented

Version 1.0.0: application icon, screenshots in `docs/screenshots/`, a tag-driven release workflow
(`.github/workflows/release.yml`) that builds, tests, packages the portable zip and publishes the
GitHub Release with its SHA-256 file, and a download-first README. The Network target-selector fix
that was committed after the 0.1.0 freeze is included.

## Phase 10 — Validation and quality audit — Implemented (static only)

The whole solution was re-read: nine view models, nine pages, every service, the SQLite schema and
migrations, and every test. Defects found and fixed without changing the architecture:

| Finding | Fix |
| --- | --- |
| `AppSettings.PrimaryTargetPort` was persisted and editable but **never reached the probe** — the shared monitor always used ICMP with no port | `AppSettings.ToPrimaryTarget()` now derives the probe: a configured port measures a TCP connection, port `0` falls back to ICMP. Settings explains this and its interval range now matches the clamp (1–30 s) |
| Restoring a disabled **all-users** Startup-folder shortcut moved it into the *current user's* folder, silently changing which accounts it affects | Restore target is chosen from the entry's source; the machine-wide entry is also reported as requiring elevation while disabled |
| Multiple GPUs each showed the **same** aggregate 3D utilisation as if measured per adapter | Only the primary adapter carries the number; the others state that Windows does not expose per-adapter utilisation |
| Every privacy check linked to the **location** settings page, regardless of the permission | Each capability links to its own page; the UAC finding links to `UserAccountControlSettings.exe` instead of the privacy page |
| `UiDispatcher.Post` silently dropped work before the window existed, and `DialogService` awaited a task that could then never complete | `Post` reports whether it queued; dialogs resolve immediately (declined/cancelled) instead of hanging |
| The Dashboard's "Active game" tile was hardcoded to "No active session" | It now follows `IGameSessionTracker` start/completion events |
| Network page lacked the status line every other page has, and its Start/Stop buttons were always enabled | Status line added; `CanStartMonitoring`/`CanStopMonitoring` disable the wrong button and block double submission |
| `CleanupPolicyTests` `[InlineData]` values were unused | The theory now asserts the protected file is refused when its own parent is the declared root |
| `DashboardViewModel` and `OptimizerViewModel` injected a logger they never used | Removed |
| `ViewModelBase.RunAsync` cleared `StatusMessage` after **every** successful operation, so the outcome each page set ("Recycle Bin emptied", "Scan finished in 0.4 s", …) was wiped before it could render | Only the progress placeholder is cleared; an outcome the operation reported survives |
| Closing a process called the refresh helper *inside* `RunAsync`, whose busy guard makes a nested call return immediately — the list stayed stale | The refresh now runs after the operation completes |
| The disk health column was hardcoded green (`SuccessBrush`) whatever Windows reported | It is coloured from the reported status; anything other than `OK` reads as attention |
| The Graphics card had no empty state when Windows reports no adapter | Explicit "No graphics adapter was reported" line |
| `SecurityAudit` left a registry handle open while checking for a pending reboot | Key disposed |

Also reviewed and confirmed as *not* defects: unused `IGameProfile`/`GetLatencyHistoryAsync` storage
(storage exists, no UI surfaces it — recorded under Partial below), and the deliberate blocks below.

Execution is still blocked; see [TESTING.md](TESTING.md) for the evidence and the supported ways to
get a run.

## Planned next

1. **Finish the manual validation on a machine with a screen** — the checks in [VALIDATION.md](VALIDATION.md)
   that no automation reached: closing a process (D2), a non-healthy disk (D3), a machine with no GPU
   (D4), registry handles (D5), keyboard order and window sizes.
2. **Surface the latency history that is already persisted.** The schema stores samples per target and
   `GetLatencyHistoryAsync` reads them, but no page draws them; today only the in-memory window is
   visible.
3. **Per-monitor and per-drive history** — the schema stores samples for one target; extending it is
   additive.
4. **Export** — CSV/JSON export of latency history and operation log.
5. **Migrate view models to partial properties** (CommunityToolkit MVVMTK0045) once NativeAOT is on
   the table; currently suppressed with that rationale in `.editorconfig`.

## Partial, with reasons

| Feature | What works | What is missing |
| --- | --- | --- |
| Latency history | Every sample is written to SQLite and can be read back | No page displays persisted history; only the in-memory window is charted |
| Game profiles | `game_profiles` table and store methods work | No UI writes or reads a profile |
| Uninstaller leftovers | Only the recorded install location is reported, when the product is no longer registered | No registry-key or AppData remnant detection, because guessing from a name risks deleting unrelated files |
| Driver updates | Windows Update driver-class query is real | No install, no backup, no third-party catalogue |

## Blocked, with reasons

| Feature | Why it is blocked |
| --- | --- |
| Relay acceleration | No relay infrastructure; would need servers, a tunnel client and an abuse model |
| Temperature sensors | Requires a kernel driver; LibreHardwareMonitor-style drivers need elevation and HVCI review, which is a decision for the user, not a silent install |
| Driver installation and backup | Needs elevation and a restore point policy; read-only inventory plus a Windows Update query is what is shipped |
| FPS/performance claims | No reliable way to measure frame rate for arbitrary games without injection; no claims are made |
| Custom domains / telemetry | Nothing is sent anywhere; adding telemetry would need consent design first |
