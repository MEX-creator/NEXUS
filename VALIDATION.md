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
> See "Results of the first run" below. Still open: the checks that need a person at the screen and
> the negative paths that need faulty hardware.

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
