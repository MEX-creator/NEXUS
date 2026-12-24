# Independent validation runbook

**NEXUS 1.0.0 is the first published release; the feature set is the validated 0.1.0 build.** This
document exists so a validator with no knowledge of the project can run NEXUS and confirm, by
observation, what actually works. The automated part (build, 59 tests, nine-page UI smoke) is re-run
for every tagged release by `.github/workflows/release.yml`; the records below are from the 0.1.0
validation runs.

Nothing in this runbook requires changing Smart App Control, Defender, firewall, UAC, memory
integrity or any other security setting on the owner's main PC. Validation happens on a separate
machine, a virtual machine, or a CI runner.

## Why validation cannot happen on the development machine

On the development machine Smart App Control is enforcing
(`HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy\VerifiedAndReputablePolicyState = 1`). The CLR
therefore refuses to load the unsigned, locally built assemblies:

```
System.IO.FileLoadException: Could not load file or assembly '...\NEXUS.Tests.dll'.
An Application Control policy has blocked this file. (0x800711C7)
```

The code-integrity event log records policy `{0283ac0f-fff1-49ae-ada1-8a933130cad6}` blocking
`NEXUS.App.dll`, `NEXUS.Core.dll` and `NEXUS.Tests.dll`. The same failure occurs for a three-line
`net10.0-windows` library that contains none of this project's code, so it is a machine policy, not
a defect in NEXUS. Disabling the policy would be a security regression and is explicitly out of
scope.

Two consequences matter to a validator:

1. `dotnet test` on such a machine **exits 0 while running zero tests**. A green exit code there
   means nothing. `scripts/validate.ps1` treats "0 executed" as a failure for exactly this reason.
2. The application exits immediately (`FileLoadException` on `NEXUS.App.dll`), so no window, no
   screenshot and no log file is produced.

## Environment A — clean Windows VM (recommended, full validation)

Any virtualisation that does not touch the host: Hyper-V on a different machine, VMware/VirtualBox
on the host (no guest security settings need changing), or a spare PC.

| Requirement | Value |
| --- | --- |
| OS | Windows 10 1809+ or Windows 11, x64 |
| Security | Defaults. Windows 11 24H2+ VMs ship with Smart App Control **off**; do not change it either way |
| SDK | .NET 10 SDK (`winget install Microsoft.DotNet.SDK.10`) |
| Rights | A standard user account is enough to build and launch; an admin account is useful for the elevated-only features |
| Accounts | Ideally two: one standard, one administrator, so privilege-dependent behaviour can be compared |

A fresh VM also gives a truthful baseline for the read-only features (Defender, firewall, update,
BitLocker, UAC), which the development machine cannot show because nothing ran there.

### Steps

```powershell
git clone <repo> NEXUS; cd NEXUS        # or copy the source snapshot zip
dotnet --version                        # 10.0.x
dotnet restore NEXUS.slnx
dotnet build NEXUS.slnx -c Release --no-incremental
./scripts/validate.ps1 -Configuration Release
dotnet publish src/NEXUS.App/NEXUS.App.csproj -c Release -o dist
./scripts/smoke.ps1 -AppDirectory dist -Seconds 20
./dist/NEXUS.App.exe
```

> **Current state: the automated part has run.** On a clean `windows-latest` runner (commit
> `4e540f2`, run 47861122512) Debug and Release both built, 59 of 59 test cases passed, all nine
> pages were opened and captured, and the status-message and settings-persistence checks passed.
> A second run drove the 1.1.0 build through the full script (commit `fb9f12a`, run 51576434166):
> 21 Pass, 5 Partial, 1 Not verified, 2 Fail (defect D2, closing a background process). See
> "Results of the 1.1.0 UI automation run" below. Still open: the checks that need a person at the
> screen and the negative paths that need faulty hardware.

`validate.ps1` prints `Executed / Passed / Failed / Skipped` and writes
`artifacts/test-results/nexus-Release.trx`. **Record those four numbers verbatim** in the report;
do not summarise them as "tests pass".

`smoke.ps1` reports whether the process stayed alive, its window title and handle, whether
`%LOCALAPPDATA%\NEXUS\data\nexus.db` was created, and the log tail. It never deletes that data.

### First-run expectations

* `%LOCALAPPDATA%\NEXUS\data\nexus.db` is created (schema version 1, nine tables).
* `%LOCALAPPDATA%\NEXUS\logs\` receives one log file per day.
* The window opens at 1280×800 or the previous size, with a custom title bar and a nine-item
  navigation rail.
* No network connection is required to start; latency monitoring is opt-in.

### Checklist — navigation and layout

For each destination, confirm the page renders, the header is correct and the content area is not
blank. Record the exact text you see for any status line.

- [ ] Dashboard — hardware tiles (CPU, memory, GPU, disks), latency panel, active-game panel, sparkline
- [ ] Network — target list, quality verdict, start/stop monitoring, diagnostics, route comparison
- [ ] Optimizer — scan, preview, cleanup of the 11 locations, operation history
- [ ] Processes — list with CPU/memory, refresh, close-selected, protected flags
- [ ] Hardware — CPU/memory/GPU/disk tables, disk health colours, empty states
- [ ] Software — installed programs, search, uninstall, leftover detection
- [ ] Drivers — inventory, signed counts, problem devices, Windows Update driver search
- [ ] Security — Defender, firewall, update, UAC, SmartScreen, startup and privacy findings
- [ ] Settings — interval, target, port, start-minimised, admin-only cleanup, data location

Cross-cutting, on every page:

- [ ] The status line shows the outcome of the operation, not a blank line or "Ready".
- [ ] Busy states disable the action that is running.
- [ ] Empty states appear where the machine has no data (no Steam library, no GPU, no updates).
- [ ] No page throws; if one does, the error text appears in the page status line and in the log.
- [ ] Keyboard navigation works: Tab order, Enter/Space on buttons, arrow keys in lists.

### Settings that must be proven to have an effect

| Setting | How to prove it |
| --- | --- |
| Monitor interval (1–30 s) | Set 1 s, watch samples arrive roughly once per second; set 30 s and confirm the gap grows. Restart the app and confirm the value persisted |
| Latency target | Choose a target on Network, confirm the dashboard probe uses it (target name is shown) |
| Target port 0 | Port 0 means ICMP: the probe result must show ICMP, not TCP |
| Target port > 0 | Set 443: the result must show TCP and connect timing |
| Start minimised | Enable, relaunch, confirm no window appears (tray/background) |
| Include admin-only cleanup | Compare the scan result list as standard user with the setting off and on |
| Theme/accent (if present) | Confirm the change applies and persists across restart |

## Environment B — GitHub Actions (used for the first run)

`.github/workflows/windows-ci.yml` runs on `windows-latest`: restore, Debug and Release builds,
`validate.ps1` in both configurations, `dotnet publish`, and a smoke job that launches the published
app, opens every page through UI Automation with a screenshot per page, then runs a scan, saves a
setting and restarts the app to read it back.

The runner in run 47861122512 did compose the window (handle 328144, 1050 × 790, screenshots of all
nine pages), so its UI evidence is usable. It is still not a human: layout judgement, keyboard order
and reading the numbers stay manual checks.

The `validation` job in `.github/workflows/windows-ci.yml` runs `scripts/ui-validation.ps1` after the
build and test job, on every push to `master` and on demand. The script drives the checks in this
runbook through UI Automation and uploads `validation-evidence` (`checks.md`, `report.txt`,
`machine.txt`, screenshots and the application log). It exits with code 2 when any check is a Fail.

## Results of the first run — CI runner, commit `4e540f2`, run 47861122512

| # | Check | Result | Evidence |
| --- | --- | --- | --- |
| 1 | Build Debug | **Pass** | CI log, 0 errors, 0 warnings |
| 2 | Build Release | **Pass** | CI log, 0 errors, 0 warnings |
| 3 | Executed / passed / failed / skipped | **59 / 59 / 0 / 0** in Debug and in Release | `summary-Debug.json`, `summary-Release.json` |
| 4 | Smoke launch | **Window appeared and stayed up**; `%LOCALAPPDATA%\NEXUS\data\nexus.db` created | UI smoke report: window handle, database path, 9 pages |
| 5 | Dashboard renders real values | **Observed** | CPU 27 %, memory 2.49 / 7.99 GB, 28.0 GB free, latency 2.6 ms to `1.1.1.1:443` (Tcp), jitter 23.9 ms, `Ethernet 3 · 100000 Mbps` |
| 6 | Network diagnostics and monitoring | **Partial** — latency, jitter, loss and monitor state observed; DNS check and route comparison not run | “3.1 ms / 8.3 ms / 0 %”, “Monitoring `1.1.1.1:443` (Tcp), 4 samples · no loss”, public IP and DNS servers read from the machine |
| 7 | Optimizer scan → cleanup → history | **Partial** — scan and history observed, removal not run | “16 removable items · 288 MB recoverable · 15 skipped”; per-item sizes and blocking reasons; “Scan finished in 0s.” in Operation history |
| 8 | Processes list and close | **Partial** — list observed, close not run | Real process names with working-set sizes |
| 9 | Hardware tables and disk health | **Partial** — tables observed, every disk healthy | CPU 12 %, three cores listed, volumes `C:\` 28.0 GB free and `D:\` 110 GB free, disks `Virtual_Disk NVME Premium` and `Microsoft NVME Direct Disk v2` both `OK` in green |
| 10 | Software inventory and uninstall | **Partial** — inventory observed, uninstall not run | “59 applications registered (59 machine-wide)” with name, publisher, version, size |
| 11 | Drivers inventory and update search | **Partial** — page opened, inventory still loading when captured; Windows Update not queried | “Reading the driver inventory from Windows…”, “Windows Update has not been queried yet.” |
| 12 | Security audit findings | **Partial** — privacy rows observed, audit not run | Diagnostic data “Security only (0)”, advertising ID “Not configured”, location “Not configured” |
| 13 | Settings persist and take effect | **Pass for the interval**; other settings not exercised | Interval set 2 → 5 s, read back as 5 after restart, log: “Telemetry started: `1.1.1.1:443` (Tcp) every 5s” |
| 14 | D1 status messages | **Pass** | “Scan finished in 0s.” and “Settings saved and monitoring restarted with the new target.” stayed visible after the operation |
| 15 | D2 process list refresh | **Not verified** | no process was closed |
| 16 | D3 disk health colours | **Partial** | all disks reported healthy; the non-healthy path was not reachable |
| 17 | D4 GPU empty state | **Not verified** | the runner reports `Microsoft Hyper-V Video`, so the empty state did not appear |
| 18 | D5 registry handles | **Not verified** | handle counting was not done |

A defect the screenshots exposed: on the Network page the target selector showed “Local gateway
`10.1.0.1` (icmp)” while the state line above it read “Monitoring `1.1.1.1:443` (Tcp)”. The monitor
probe is built from Settings with the id `primary`, which is not in the target catalogue, so the
lookup failed and the selector fell back to the first item. The selector now matches on host, port
and transport and adds the active target when the catalogue has no equivalent. Run 48310552088 (after
the fix) shows the selector reading “Cloudflare HTTPS `1.1.1.1:443` (Tcp)”, the same endpoint as the
state line.

Not verified by this run, and not to be inferred from it: anything that needs a standard-user
token (the runner runs elevated), the elevated-only cleanup locations, a real game, a relay, a
machine-wide startup toggle, and every keyboard path.

## Results of the 1.1.0 UI automation run — CI runner, commit `fb9f12a`, run 51576434166

`scripts/ui-validation.ps1` drove the published 1.1.0 build through UI Automation on a
`windows-latest` runner: Windows Server 2025 Datacenter 10.0.26100, 2 cores / 4 threads, 16 GB,
elevated user `runneradmin`, two healthy NVMe disks, `Microsoft Hyper-V Video`. The app source is
the `v1.1.0` tag (`812b72b`); the commits since then change only `scripts/`, workflows and
documentation. Evidence is in the `validation-evidence` artifact of the run: `checks.md`,
`report.txt`, `machine.txt`, 14 screenshots and the application log. 29 rows were recorded:
21 Pass, 5 Partial, 1 Not verified, 2 Fail.

| # | Check | Result | Evidence |
| --- | --- | --- | --- |
| 1 | Build Debug | **Pass** | CI log: 0 errors, 1 warning (`CsWinRT1032` at `SettingsViewModel.cs(65,5)`) |
| 2 | Build Release | **Pass** | CI log: 0 errors, 1 warning (`CsWinRT1032` at `SettingsViewModel.cs(65,5)`) |
| 3 | Test suite executed / passed / failed / skipped | **59 / 59 / 0 / 0** in Debug and in Release | `validate.ps1`: `Executed : 59`, `Passed! - Failed: 0, Passed: 59, Skipped: 0, Total: 59`, `PASS: all 59 executed tests passed, none skipped.` |
| 4 | Smoke launch (alive, window title, DB created) | **Pass** | Window handle 131594, title `NEXUS`, profile `ELEVATED`; database did not exist before and exists after; log `Telemetry started: 1.1.1.1:443 (Tcp) every 2s.` |
| 5 | Dashboard renders real values | **Pass** | CPU 17 %, memory 2.97 / 16.0 GB, 24.9 GB free, latency 6.5 ms to `1.1.1.1:443` (Tcp), `System healthy`, `Ethernet 3 · 100000 Mbps`; 38 text elements; `01-dashboard.png` |
| 6 | Network diagnostics and monitoring | **Pass** with one limit | `Monitoring 1.1.1.1:443 (Tcp)` (8 samples, no loss); DNS check resolved `steampowered.com`, `cloudflare.com`, `microsoft.com`; Stop → `Not monitoring` → Start worked; choosing `Google DNS` moved monitoring to `Monitoring 8.8.8.8 (Icmp)` and the dashboard target followed. Route comparison stayed on `Measuring…` after 75 s: `Need at least 8 measurements on each path before comparing (direct: 1, accelerated: 1)`, so no verdict was reached |
| 7 | Optimizer scan → cleanup → history | **Pass** | Admin locations off: `16 removable items · 370 MB recoverable · 15 skipped`, `Scan finished in 0s.`, no Windows paths listed, Scan disabled while running. Cleanup: `15 items removed · 328 MB reclaimed`, history shows the delete entries and `31 items found`. One item failed: `C:\Users\runneradmin\AppData\Local\Temp\provjobd.exe…: The path is invalid.` (runner temporary file) |
| 8 | Processes list and close | **Fail** — defect 1 | Helper `powershell.exe` PID 5684 was in the list; its `Close` button opened `Close powershell?`, and the confirm closed the process (log `Closed 'powershell'`; history `Close application powershell`). The row `powershell 5684` stayed in the list for more than 30 s after the process exited, and the status line stayed blank. A manual Refresh then removed the row. `04e-optimizer-after-close.png` |
| 9 | Hardware tables and disk health | **Pass** | Machine, CPU, memory, uptime, GPU, volumes, both disks and adapters shown; both disks show `OK`; refresh `Captured at 2026-12-24 11:39.`; GPU `Microsoft Hyper-V Video` |
| 10 | Software inventory and uninstall | **Partial** — uninstall not run | `58 applications registered (58 machine-wide)`; selecting `7-Zip 26.06 (x64)` showed `Version: 26.06 / Publisher: Igor Pavlov / Installed: — / Architecture: X64 · scope: Machine / Install location: C:\Program Files\7-Zip\ / Uninstall method: Registered command`; `Scan for leftovers` returned `1 verified remnant(s) found. Review each path before removing anything.` The uninstall itself was not started |
| 11 | Drivers inventory and update search | **Pass** | `63 devices · 63 signed drivers · 0 reporting a problem`; Refresh disabled while running; Windows Update: `No driver-class updates are offered by Windows Update for this PC.`; empty state `No driver updates were offered. …`; `06-drivers.png`, `06b-drivers-updates.png` |
| 12 | Security audit findings | **Pass** | `4 checks passed · 2 need attention · 0 unavailable`, audit time `2026-12-24 11:39`, 5 findings with Windows Settings links; privacy rows `Security only (0)` and `Not configured` |
| 13 | Settings persist and take effect | **Pass** | Interval 1 s: log `every 1s`, samples 8 → 14 in 5 s. Port 443: dashboard target `1.1.1.1:443 (Tcp)`, 7.3 ms. Port 0: log `1.1.1.1 (Icmp)`, state `Monitoring 1.1.1.1 (Icmp)`, samples `6 samples · 6 lost`. Interval 30 s: log `every 30s`; after restart host `1.1.1.1`, port `443`, interval `30`, samples 1 → 1 in 6 s. Admin-only cleanup: off → `16 removable items … 15 skipped` with 0 Windows paths; on → `13 removable items · 61.1 MB recoverable · 15 skipped` with 12 Windows paths. Start minimised: relaunch `IsIconic=True`, `windowState=Minimized`. No theme/accent setting exists in this build |
| 14 | D1 status messages | **Pass** | Settings: `Settings saved and monitoring restarted with the new target.`; Optimizer: `Scan finished in 0s.`; Security: `4 checks passed · 2 need attention · 0 unavailable`; Hardware: `Captured at 2026-12-24 11:39.`; Dashboard (Space): `Refreshed from the latest live sample.` Drivers Refresh sets no status line when elevated; the elevation hint is only set for a standard user. Process close: blank (defect 1) |
| 15 | D2 process list refresh | **Fail** — defect 1 | Same evidence as check 8 |
| 16 | D3 disk health colours | **Partial** | `Get-PhysicalDisk`: `Microsoft NVMe Direct Disk v2=Healthy/OK`, `Virtual_Disk NVME Premium=Healthy/OK`; the page shows `OK` for both; the non-healthy colour path was not reachable |
| 17 | D4 GPU empty state | **Not verified** | The runner reports `Microsoft Hyper-V Video`, so the page shows the adapter and the empty state cannot appear on this machine |
| 18 | D5 registry handles | **Partial** | Handles before 1901, after 1954. After each of 20 audits: 1886, 1896, 1892, 1898, 1904, 1903, 1911, 1910, 1918, 1917, 1925, 1924, 1934, 1933, 1940, 1939, 1945, 1944, 1952, 1953 (first-five average 1895.2, last-five 1946.6 — a steady rise of about 3 per audit). Process Explorer and `handle.exe` are not on the runner, so the per-handle check on `RebootPending` was not done |

Page-render checks (all nine pages, screenshots `01-dashboard.png` … `09-settings.png`):

| # | Check | Result | Evidence |
| --- | --- | --- | --- |
| C1 | Dashboard page renders | **Pass** | tiles, latency panel, game panel, quick actions; 38 text elements; `01-dashboard.png` |
| C2 | Network Booster page renders | **Pass** | missing tokens: none; `02-network.png`, `02b-network-route.png` |
| C3 | Gaming Center page renders | **Pass** | `No games detected`, `No sessions recorded yet`; `03-gaming.png` |
| C4 | System Optimizer page renders | **Pass** | scan, startup (`5 of 5 enabled`), Recycle Bin, background list, history; `04-optimizer.png` |
| C5 | Hardware Monitor page renders | **Pass** | tables, disk health, adapters, Refresh; `05-hardware.png` |
| C6 | Driver Manager page renders | **Pass** | inventory, identifiers, Windows Update controls; `06-drivers.png` |
| C7 | Uninstaller page renders | **Pass** | inventory, details, Uninstall, leftovers; `07-uninstaller.png` |
| C8 | Security Center page renders | **Pass** | findings, privacy rows, audit; `08-security.png` |
| C9 | Settings page renders | **Pass** | target, behaviour, storage, capability matrix; version `NEXUS 1.1.0 · .NET 10.0.16`; `09-settings.png` |
| X1 | Status line shows the outcome | **Partial** | D1 operations show their outcome; the status line is blank after closing a process (defect 1) and the Drivers elevation hint belongs to the standard-user path |
| X2 | Busy states disable the running action | **Pass** | Optimizer `Scan`, Drivers `Refresh inventory`, Drivers `Check Windows Update` all disabled while running |
| X3 | Empty states where the machine has no data | **Pass** | Gaming empty states, Optimizer `No scan has been run`, Drivers no-updates empty state shown |
| X4 | No page throws; no error log lines | **Pass** | Log lines matching `ERROR`: 0 |
| X5 | Keyboard navigation | **Partial** | Tab moved through nav items, Dashboard quick actions and `Close Navigation`; Space on `Refresh readings` gave `Refreshed from the latest live sample.` Enter on buttons, arrow keys in lists and human layout judgement were not verified |

### Defects and observations from this run

1. **D2 fails: closing a background process does not refresh the list and erases the status line**
   (checks 8 and 15). Steps: System Optimizer → start a helper `powershell.exe` → Refresh →
   `Close` on its row → confirm `Close powershell?`. Observed: the helper process exits and the log
   records `Closed 'powershell'`; Operation history immediately shows `Close application powershell`
   and the background list still shows `powershell 5684` for more than 30 s
   (`live process with PID 5684 now: (none)`); the status line is blank. Clicking Refresh by hand
   then removes the row. The history entry from the same refresh proves the refresh ran, so its
   process snapshot still contained the just-terminated process. In `CloseProcessAsync` the
   status message set inside `RunAsync` is also overwritten when `RefreshSupportingDataAsync` runs
   `RunAsync("Reading startup entries and processes…", …)` and clears its own placeholder. Not fixed
   here: the app source is unchanged from tag `v1.1.0`.
2. **D5 observation:** the handle count rose from about 1890 to about 1950 during 20 audits (about
   3 per audit) and ended at 1954. This is not proof of a `RebootPending` handle leak; the
   per-handle check needs a tool that the runner does not have.
3. The single cleanup failure (`provjobd.exe…: The path is invalid.`) is a runner temporary file
   that disappeared during the scan; it is not counted as a product defect.

Still not verified by this run: human layout judgement and other window sizes; Enter on buttons
and arrow keys in lists; the D3 non-healthy colour path; the D4 GPU empty state; the D5 per-handle
check; the uninstall action itself; standard-user paths (the runner is elevated); a route
comparison verdict (not enough samples in the wait); real game detection and sessions; relay
acceleration (blocked by infrastructure).

## The five fixes that must be proven at runtime

Each of these was found by the static audit and is currently only compile-verified. They are the
highest-priority runtime checks.

### D1 — Operation status messages survive completion

*Steps:* Settings → change the interval → **Save**. Then Optimizer → **Scan**. Then Security →
**Refresh audit**. Then Drivers → **Refresh** (as a standard user).
*Expected:* a completion message remains visible in each page's status line after the operation
finishes — e.g. "Settings saved.", "Scan finished in N s.", the audit summary, and the elevation
hint on Drivers. Previously every one of these was erased the moment the operation completed.
*Fails if:* the status line is blank or stuck on the progress text after the operation ends.

### D2 — Closing a process refreshes the list immediately

*Steps:* start `notepad.exe`. Processes → **Refresh** → select Notepad → **Close process** →
confirm the dialog.
*Expected:* Notepad disappears from the list without pressing Refresh again, and the status line
reports the termination.
*Fails if:* Notepad remains listed until a manual refresh (the old nested-`RunAsync` bug).

### D3 — Disk health is coloured from the reported status

*Steps:* Hardware page. In PowerShell, run
`Get-PhysicalDisk | Select-Object FriendlyName, HealthStatus, OperationalStatus`.
*Expected:* rows whose status is `Healthy`/`OK` are green; any row that is not healthy is amber or
red with the reported text, never green.
*Limitation:* a Warning/Failed disk cannot be simulated safely. If every disk on the validator
machine is healthy, record the check as **partial** and say so; the negative path stays unverified.

### D4 — Graphics card shows an explicit empty state

*Steps:* on a machine where Windows reports no video controller (some VMs with a basic display
adapter), open Hardware.
*Expected:* the Graphics card shows "No graphics adapter was reported" instead of an empty box.
*Limitation:* on normal hardware this state cannot be reached. Record **partial** unless the
validator has such a VM.

### D5 — The security audit does not leak registry handles

*Steps:* Security page → press **Refresh** 20 times. Watch the process in Process Explorer
(or Task Manager → Details → Handles).
*Expected:* the handle count fluctuates but does not climb steadily by roughly one handle per
refresh; no handle remains open on
`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending`.
*Limitation:* needs an external tool; record **partial** if Process Explorer is unavailable, and
report the raw handle counts before and after either way.

## Recording results

Copy this table into the report and fill one row per check. Anything not observed must be marked
**not verified**, never assumed.

| # | Check | Result | Evidence (text seen, screenshot file, exit code) |
| --- | --- | --- | --- |
| 1 | Build Debug | | |
| 2 | Build Release | | |
| 3 | Test suite executed / passed / failed / skipped | | |
| 4 | Smoke launch (alive, window title, DB created) | | |
| 5 | Dashboard renders real values | | |
| 6 | Network diagnostics and monitoring | | |
| 7 | Optimizer scan → cleanup → history | | |
| 8 | Processes list and close | | |
| 9 | Hardware tables and disk health | | |
| 10 | Software inventory and uninstall | | |
| 11 | Drivers inventory and update search | | |
| 12 | Security audit findings | | |
| 13 | Settings persist and take effect | | |
| 14 | D1 status messages | | |
| 15 | D2 process list refresh | | |
| 16 | D3 disk health colours | | |
| 17 | D4 GPU empty state | | |
| 18 | D5 registry handles | | |

Crashes and exceptions go in their own list, with the page, the action, the exception type and the
log line. An exception that the app catches and shows in a status line is still a defect worth
recording, separately from one that terminates the process.

## Final report categories

Every feature ends in exactly one of these buckets, and the bucket must cite evidence:

1. **Implemented and runtime-verified** — observed working on the validation machine.
2. **Implemented but not runtime-verified** — code exists and compiles; nobody has seen it run.
3. **Partially implemented** — behaves correctly only in some conditions, or lacks a documented
   capability (see the Partial section of [ROADMAP.md](ROADMAP.md)).
4. **Not implemented** — no code.
5. **Blocked by environment or permissions** — needs elevation, specific hardware, a signed build,
   or a policy that is not present in the validation environment.

## Rules

* Do not disable Smart App Control, Defender, memory integrity, firewall or UAC to make something
  load or pass. If an environment blocks the build, move to another environment.
* Do not sign the build with a self-signed certificate to satisfy a policy: the result is not
  reproducible and it changes the trust state of a machine.
* Do not report a feature as working because it compiles, because a page exists, or because a test
  named after it passes while the assembly never loaded.
* Report skipped tests as skipped. Report blocked checks as blocked.
