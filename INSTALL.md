# Installing and running NEXUS

NEXUS is a personal-use Windows toolkit: monitoring, cleanup, process and startup management,
software/driver inventory, a read-only security audit and network diagnostics. It is not a
commercial product: no accounts, no telemetry, no updater, no background services.

## What you need

* Windows 10 1809 or newer, or Windows 11 — **x64**.
* Nothing else. The package bundles the .NET 10 runtime and the Windows App SDK, so there is no
  runtime to install and no Visual Studio requirement.
* Administrator rights are **not** needed to install or to start NEXUS. A few features say they need
  them; see [Features that need administrator rights](#features-that-need-administrator-rights).

## Install with the setup program (recommended)

1. Download `NEXUS-1.1.0-setup-x64.exe` (and its `.sha256` file) from the
   [Releases page](https://github.com/MEX-creator/NEXUS/releases/latest).
2. Check the hash, as shown under [Verifying the package](#verifying-the-package).
3. Run `NEXUS-1.1.0-setup-x64.exe`. No administrator rights are needed: it installs for your
   account into `%LOCALAPPDATA%\Programs\NEXUS`. If you start it as administrator, the first page
   offers to install for all users into `C:\Program Files\NEXUS` instead.
4. Follow the wizard. It adds **NEXUS** and **Uninstall NEXUS** to your Start menu. A desktop
   shortcut is optional (it is not selected by default). You can let the wizard start NEXUS at
   the end.

The setup program includes the same files as the portable copy, the licence and the first-run
data locations in the table below. To remove an installed NEXUS, use
**Settings → Apps → Installed apps → NEXUS → Uninstall**, or the *Uninstall NEXUS* Start menu
entry. The uninstaller removes the program files and the shortcuts. It leaves
`%LOCALAPPDATA%\NEXUS` in place so a reinstall keeps your settings and history; delete that
folder by hand if you also want the data removed.

The setup program is unsigned unless the release notes say otherwise, so the Smart App Control
and SmartScreen notes below apply to it as well.

## Install (portable)

1. Download `NEXUS-1.1.0-portable-win-x64.zip` (and its `.sha256` file) from the
   [Releases page](https://github.com/MEX-creator/NEXUS/releases/latest) and copy it to the PC.
2. Unpack it anywhere you can write, for example `C:\Users\<you>\Apps\NEXUS`. Do not unpack inside
   `Program Files`: the app needs no write access to its own folder, but Windows may block
   unverified executables there.
3. Run `NEXUS.App.exe`.

That is the whole installation. There is no registry registration, no service and no start-up
entry. Deleting the folder removes the application.

Optional: right-click `NEXUS.App.exe` → **Pin to Start** or **Send to → Desktop (create shortcut)**.
If you want it in the Start menu, put a shortcut in
`%APPDATA%\Microsoft\Windows\Start Menu\Programs`.

## First run

On the first launch NEXUS creates its data directory:

```
%LOCALAPPDATA%\NEXUS\
  data\nexus.db     settings, operation history, latency samples, games, startup backups
  logs\*.log        one text log per day, capped size
```

Both are yours to inspect. Nothing is written outside that folder, except the changes you explicitly
ask for (cleanup, startup entries, process termination, uninstall commands).

The window opens with nine pages:

| Page | What it does |
| --- | --- |
| Dashboard | Live CPU, memory, GPU, disk and latency summary, plus the tracked game session |
| Network | Latency/jitter/loss monitoring, target selection, diagnostics, direct-vs-relay comparison |
| Optimizer | Scans 11 known cache/temp locations, shows what each one holds, cleans what you approve |
| Processes | Process list with CPU/memory, protected-process flags, close with confirmation |
| Hardware | CPU, memory, GPU, volume and physical-disk detail, including disk health |
| Software | Installed programs from the registry, uninstall through the app's own command |
| Drivers | Driver inventory from Windows, problem devices, Windows Update driver offers |
| Security | Read-only audit: Defender, firewall, updates, UAC, SmartScreen, startup, privacy |
| Settings | Monitoring interval, probe target, start minimised, admin-only cleanup, data location |

Latency monitoring is **off** until you choose a target on the Network page or the dashboard — the
app does not probe anything on its own during the first minutes.

## Features that need administrator rights

NEXUS never elevates itself silently. These actions report an elevation hint instead of failing
halfway:

| Action | Why |
| --- | --- |
| Disabling/enabling a startup entry under `HKLM` | Machine-wide Run keys are administrator-owned |
| Restoring a disabled all-users startup shortcut | The original location is `%ProgramData%\Microsoft\Windows\Start Menu\Programs\StartUp` |
| Cleaning administrator-only locations (Windows Temp, Delivery Optimization cache) | Protected by ACLs; only offered when *Include administrator locations* is enabled in Settings |
| Terminating a process owned by another account or a service | Windows refuses the handle |

To use them, close NEXUS and start it explicitly as administrator (right-click →
**Run as administrator**). Everything else works as a standard user, which is the recommended way to
run it.

## Smart App Control and SmartScreen

The package is unsigned. On a PC where **Smart App Control** is enforcing, Windows refuses to load
unsigned locally produced assemblies and NEXUS exits immediately with a
`FileLoadException … 0x800711C7`. That is a Windows policy decision, not a bug.

* Do **not** disable Smart App Control, Defender or memory integrity to run NEXUS.
* Run NEXUS on a PC or virtual machine where Smart App Control is not enforcing (Windows 11 VMs ship
  with it off), or sign the build with a certificate you control.
* On first launch Windows may also show a SmartScreen prompt for an unsigned executable. Choose
  **More info → Run anyway** only if you built or obtained the package yourself.

## Updating

Replace the unpacked folder with the newer one. `%LOCALAPPDATA%\NEXUS` is left untouched, so
settings, history and startup backups survive. If a future version changes the database schema it is
migrated in place on start; the database is never deleted by the application.

## Removing NEXUS

1. In NEXUS, re-enable any startup entry you disabled, so the shortcut moves back to its original
   folder. (Skipping this leaves the shortcut in `%LOCALAPPDATA%\NEXUS\startup-backups`; you can move
   it back by hand.)
2. Close the app.
3. Remove the program: for the setup program use **Settings → Apps → Installed apps → NEXUS →
   Uninstall**; for the portable copy delete the folder you unpacked.
4. Delete `%LOCALAPPDATA%\NEXUS` to remove settings, history and logs.

Nothing else is left behind: no service, no scheduled task, no files in `Program Files` for a
per-user install. Files you cleaned are in the Recycle Bin (NEXUS sends them there rather than
deleting them), so they can be restored from Windows until the Recycle Bin is emptied.

## Verifying the package

Every download has a matching `.sha256` file on the Release page. Compare the hash of the file you
downloaded with the value in that file:

```powershell
Get-FileHash .\NEXUS-1.1.0-setup-x64.exe -Algorithm SHA256
Get-Content .\NEXUS-1.1.0-setup-x64.sha256

Get-FileHash .\NEXUS-1.1.0-portable-win-x64.zip -Algorithm SHA256
Get-Content .\NEXUS-1.1.0-portable-win-x64.sha256
```

The two hashes must match. `PACKAGE-INFO.txt` inside the portable zip records the version, build
time, file count and total size.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Nothing happens, or the process exits instantly | Almost always Smart App Control (`0x800711C7`). Check `%LOCALAPPDATA%\NEXUS\logs`; if it does not exist, the process never reached managed code |
| "No graphics adapter was reported by Windows." | The machine exposes no video controller through WMI — normal on some VMs |
| GPU utilisation shows "Not reported" | The `GPU Engine` performance counters are unavailable (common in VMs and on some drivers) |
| Temperature shows "Not exposed by this PC" | Windows does not publish sensor data to user-mode applications without a kernel driver; NEXUS does not install one and does not invent values |
| Latency panel stays empty | No target selected yet, or the network blocks ICMP/TCP to the target |
| A cleanup item says "Blocked" | The path is protected, a reparse point, or outside the allowed root — that is the safety rule working |
| Drivers page shows no updates | Windows Update offered no driver-class update, which is the normal state on an up-to-date PC |

The log file in `%LOCALAPPDATA%\NEXUS\logs` is the first place to look for any failure; every caught
exception is written there with its page or service name.
