# Security and privilege model

## Principles

1. **Least privilege.** NEXUS runs as a standard user. Nothing asks for elevation at startup, and no
   manifest requests administrator rights.
2. **Nothing destructive happens without a preview and a confirmation.** Cleanup, ending a process,
   empty the Recycle Bin, uninstalling software and toggling startup entries all go through an
   explicit user action.
3. **Reversible where possible.** Cleanup sends items to the Recycle Bin; startup changes are backed
   up in the database before the original value is changed.
4. **No silent security changes.** Defender and firewall state is read and linked, never modified.
5. **No network egress beyond measurement.** The only outbound traffic is ping/TCP/UDP/DNS probes to
   the endpoints listed in `ProbeCatalog` and a public-IP lookup. No telemetry is collected or sent.

## Elevation

| Operation | Needs administrator |
| --- | --- |
| Read hardware, network, software, driver inventory | No |
| Cleanup of user caches (temp, crash dumps, thumbnails, browser caches) | No |
| Cleanup of `%WINDIR%\Temp` and `Windows\SoftwareDistribution\Download` | Yes — skipped unless enabled in Settings |
| Startup entries under `HKCU` / user Startup folder | No |
| Startup entries under `HKLM` / all-users Startup folder | Yes — shown but not toggleable |
| Empty the Recycle Bin | No |
| Query Windows Update for drivers | No |
| Install a driver, back up a driver | Yes — not automated |
| Security audit | No (some values fall back to "unknown" without elevation) |

Elevation state is read from the process token and displayed in the UI (`PrivilegeService`). There is
no self-elevation and no scheduled-task trick.

## Cleanup safety

`CleanupPolicy` refuses, in this order:

1. Paths outside the declared root for that location.
2. Any path under a protected root: `%WINDIR%`, `Program Files`, `Program Files (x86)`,
   `ProgramData`, and the user's Documents, Desktop, Downloads, Pictures, Videos and Music folders.
3. Relative paths, and paths containing traversal segments.
4. Directories that are reparse points, and system directories.

Two exceptions exist and are deliberate: `%WINDIR%\Temp` and
`%WINDIR%\SoftwareDistribution\Download`, both of which are cache locations. They are only reachable
through their own catalogue entries, and they are still subject to the writability check.

Deletion uses `SHFileOperation` with `FOF_ALLOWUNDO` (Recycle Bin). The struct is **not** packed, so
its layout matches the Windows header; a packed struct would shift `fAnyOperationsAborted` and can
corrupt the stack. Items locked by a running process are reported as blocked instead of deleted, and
browser caches are blocked while the browser is running.

## Files NEXUS writes

Everything is under `%LOCALAPPDATA%\NEXUS`:

```
data\nexus.db          SQLite database (settings, history, profiles, sessions, backups)
logs\nexus-YYYYMMDD.log rolling text log
```

No file is written to `Program Files`, `%WINDIR%`, the registry's `Run` keys, or the user's document
folders. Disabling a startup entry writes a backup row and (for Startup-folder shortcuts) moves the
shortcut into NEXUS's own backup folder.

## Logging

The log records operation names, counts and errors. It does not record file contents, credentials,
or the user's document paths beyond the locations NEXUS itself manages. Logs roll daily and are
never uploaded.

## Network diagnostics scope

The probes are ordinary ICMP echo, TCP connect and UDP datagrams to public DNS resolvers, HTTPS
endpoints and the Steam connection manager, plus a public-IP lookup to determine the external
address for display. Route comparison adds a user-supplied relay host; NEXUS connects to it, measures
it, and never sends game traffic through it.

## Findings from the phase 10 audit

Reviewed: privilege boundaries, deletion safeguards, process safeguards, database storage,
configuration handling, external links, logging, network configuration and recovery behaviour.

The following were genuine defects and are fixed:

| Area | Defect | Resolution |
| --- | --- | --- |
| Privilege boundary | A Startup-folder shortcut from the all-users folder was restored into the current user's folder, so an unelevated restore could change which accounts run an entry | Restore target follows the entry's source; the entry is shown as needing elevation while it is disabled |
| Deletion safeguards | No defect found. `CleanupPolicy` re-validates every path at removal time, not only during the scan; a protected path injected directly into `RemoveAsync` is refused (covered by a test that is written but not executed) | Unchanged |
| Process safeguards | No defect found. Protected names (`lsass`, `svchost`, `csrss`, …) and the current process are refused in the service itself, not only in the UI; closing is confirmed and asks the window to close first | Unchanged |
| Database storage | No defect found. The file lives under `%LOCALAPPDATA%\NEXUS\data`, WAL mode, forward-only migrations, and a schema newer than the build is refused rather than downgraded | Unchanged |
| Configuration handling | Settings are a versioned JSON document; unreadable or newer documents fall back to defaults rather than crashing startup | Unchanged |
| External links | Every privacy check linked to the location settings page regardless of which permission it described | Each capability links to its own page; the UAC finding opens `UserAccountControlSettings.exe` |
| Logging | No defect found. Operation names, counts and errors only; no file contents, credentials or document paths | Unchanged |
| Network configuration | No defect found. NEXUS never changes adapter, DNS, firewall or proxy settings; the only outbound calls are the documented probes, the public-IP lookup and the Windows Update query | Unchanged |
| Recovery behaviour | A dialog could wait forever if it was requested before the window existed, and startup-shortcut restoration could land in the wrong profile | `UiDispatcher.Post` reports whether the work was queued; dialogs resolve immediately instead of blocking |

Deliberately **not** done: no attempt to bypass Smart App Control, no certificate added to a trusted
root, and no change to Defender, firewall or tamper-protection state. The signing experiment and its
inconsistent result are recorded in [TESTING.md](TESTING.md) precisely so that it is not mistaken for
a workaround.

## Known limitations

* Smart App Control (and any WDAC policy) blocks unsigned local builds. That is a machine policy;
  NEXUS does not attempt to bypass it.
* Without elevation, some audit values are reported as unavailable rather than guessed.
* Driver installation is not automated, so NEXUS cannot leave a driver half-installed.
* The application does not verify signatures of third-party relays (it only measures them).
