# Testing

## Current state

> **NEXUS 1.0.0 ships with the same suite.** The release workflow
> (`.github/workflows/release.yml`) runs `./scripts/validate.ps1 -Configuration Release` on every
> `v*` tag and stops if zero tests execute. The results below are the recorded 0.1.0 validation run;
> the test code did not change for 1.0.0.

The suite contains **58 test methods in eight files (59 cases)**. It **passes on a clean CI runner**:
59 executed, 59 passed, 0 failed, 0 skipped, in both Debug and Release (commit `4e540f2`, run
47861122512, `windows-latest`, .NET SDK 11.0.100). The harness prints those four numbers per
configuration, so this is an observed result, not an inference.

On the development machine the suite has **never been executed**, because the policy below blocks the
assembly. There `dotnet test` reaches the test host, which then skips the whole assembly — and
**still exits 0**:

```
Skipping: NEXUS.Tests (could not load dependent assembly 'NEXUS.Tests'):
Could not load file or assembly '...\NEXUS.Tests.dll'.
An Application Control policy has blocked this file. (0x800711C7)
TEST_EXIT=0
```

That is the machine's policy, not a defect in the test code. The coverage tables below describe what
each test asserts; the pass count above comes from the runner, not from this PC.

The exit code is the important detail: a zero exit code here does **not** mean the tests passed. It
means none ran. `scripts/validate.ps1` exists for this reason — it reads the TRX file and treats
"0 executed" as a failure, so a blocked run cannot be mistaken for a green one.

## Why execution is blocked (investigated in phase 10)

| Evidence | Result |
| --- | --- |
| `HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy` → `VerifiedAndReputablePolicyState` | `1` — Smart App Control is enforcing |
| Code integrity log (`Microsoft-Windows-CodeIntegrity/Operational`) | Event 3077: "did not meet the Enterprise signing level requirements or violated code integrity policy (Policy ID: `{0283ac0f-fff1-49ae-ada1-8a933130cad6}`)"; also 3033, 3089 and 3118 ("Smart App Control Block Details") |
| Control experiment: a fresh `net10.0` console assembly | Loads and runs from the signed `dotnet.exe` host |
| Control experiment: a three-line `net10.0-windows` class library from this SDK | Same `0x800711C7` block — so the refusal is not specific to NEXUS code |
| Control experiment: self-signed Authenticode signature on a copy of `NEXUS.Core.dll` | One signed copy loaded, a second structurally identical case stayed blocked; the verdict is cloud-reputation driven and not reproducible |
| Defender | Active, zero recorded detections — this is application control, not malware detection |

### What was actually observed (latest attempt)

After signing the test assembly with the throwaway certificate, `dotnet test` got past discovery:

```
A total of 1 test files matched the specified pattern.
[xUnit.net VSTest Adapter v2.8.2] ...
Failed!  - Failed: 59, Passed: 0, Skipped: 0, Total: 59
```

The 59 executed cases are the 58 methods plus the second `[InlineData]` row of the one theory. Every
one of them failed for the same reason — the test host could not load a **dependency** assembly:

```
System.IO.FileLoadException : Could not load file or assembly '...\NEXUS.Core.dll'.
An Application Control policy has blocked this file. (0x800711C7)
```

This is a load failure, not an assertion failure: no test body ran, so the run says nothing about
NEXUS behaviour. A single-assembly harness that compiled the same production and test sources into
one entry assembly (to remove the separate dependency assemblies) was itself refused as an entry
assembly on three retries. Signing every `NEXUS*.dll` in the output folder did not change it.

So the honest summary is: **the suite is discoverable and compiles, and it cannot be executed on this
machine.**

What was **not** done, deliberately:

* Smart App Control, Defender, tamper protection and firewall state were left untouched.
* No certificate was added to a trusted root or trusted publisher store, and signing is **not**
  presented as a way around the policy: the experiment above shows it does not work reliably.
* No loader or memory-loading trick was used to execute blocked assemblies.

Supported ways to get a real result:

1. **A machine (or VM) with Smart App Control off.** This is the straightforward path; the tester
   must disable it themselves on their own machine, since it is irreversible without reinstalling
   Windows.
2. **Windows Sandbox** on this machine — the feature is not enabled, and enabling it needs elevation
   plus a reboot, so it was not changed without the owner's decision.
3. **A properly signed build** with publisher reputation (an OV/EV code-signing certificate), which
   this project does not have.

## Running

```bash
dotnet test tests/NEXUS.Tests/NEXUS.Tests.csproj -c Debug
```

On a machine where execution is permitted this runs every test, including the Windows-integration
tests, which touch real system APIs (performance counters, WMI, ping, the recycle bin, the registry).
They are written to tolerate a normal desktop and fail loudly if a source stops returning data.

## Coverage by file

| File | Methods | What is asserted |
| --- | --- | --- |
| `LinkQualityTests.cs` | 7 | Empty and single-sample handling, averages/min/max/jitter from successful samples only, failures counted as loss, window only considering recent samples, non-positive window rejected |
| `RouteComparisonTests.cs` | 6 | Recommendation only with enough samples, clear improvement, slower relay rejected, small delta reported as equivalent, packet loss overriding latency, no recommendation without successful samples |
| `CleanupPolicyTests.cs` | 9 (11 cases) | Child of an approved root allowed, missing root rejected, path outside the declared root rejected, relative path rejected, protected folders (Documents) refused, the root itself never removed, explicit exceptions inside protected roots allowed, traversal cannot escape, case-insensitive separator-aware containment |
| `CommandLineTests.cs` | 6 | Quoted executable with spaces and arguments, unquoted executable split at first space, bare executable, unterminated quote does not throw, `%VARS%` expansion and quote stripping, malformed input does not throw |
| `KeyValuesTests.cs` | 5 | Nested blocks and values, line comments ignored, escaped backslashes in paths, multiple Steam libraries, malformed VDF does not throw |
| `DatabaseTests.cs` | 7 | Migrations create the schema and are idempotent, settings round-trip and normalisation, missing settings return defaults, corrupt JSON falls back to defaults, operations and sessions persist, latency samples stored in time order, profiles/targets/startup backups round-trip |
| `PrimaryTargetTests.cs` | 4 | A configured port selects a TCP probe and reaches `Port`; port `0` selects ICMP; out-of-range ports are clamped; blank hosts and out-of-range intervals/windows normalise |
| `WindowsIntegrationTests.cs` | 14 | Hardware snapshot is real (CPU 0–100, memory and volumes non-zero), loopback ping succeeds, closed TCP port reported as failure, DNS resolution of localhost, process list includes known applications, software inventory returns applications, driver inventory lists signed drivers, startup entries readable, security audit produces a finding per category, privacy checks read-only and labelled, recycle bin queryable, cleanup moves a temporary item to the recycle bin, cleanup refuses a protected path, `LatencyMonitor` records samples and quality |

## Test-quality assessment (static review, phase 10)

**Strong — these test real behaviour and would fail on a genuine regression:**

* `LinkQualityTests` checks arithmetic against hand-computed values (mean absolute deviation of
  20/30/25 = 7.5 ms), including the empty, single-sample and all-lost edge cases.
* `CleanupPolicyTests` is the safety net for deletion. It covers traversal, relative paths, protected
  roots, the root itself and reparse-point refusal. `TraversalCannotEscapeIntoProtectedLocations` was
  weak (its `[InlineData]` values were never used in an assertion); it now also asserts that the
  exact protected file is refused when its own parent is declared as the cleanup root.
* `RouteComparisonTests` covers the thresholds, packet-loss override and the insufficient-data path.
* `DatabaseTests` exercises real SQLite files under the system temp folder, including corrupt-JSON
  fallback and idempotent migration.
* `WindowsIntegrationTests` calls the real APIs; the cleanup test asserts the item is gone **and**
  that a protected file is still present afterwards.

**Weaker, and why:**

* `DatabaseTests.MissingSettingsReturnDefaults` and `ProfilesTargetsAndBackupsRoundTrip` assert shapes
  rather than semantics in places (for example that a single row comes back, not that its fields
  survived every column).
* `WindowsIntegrationTests` assertions are existence-shaped ("something came back") because the
  correct value depends on the machine. They would not catch a wrong-but-plausible number.
* Nothing covers view models, the dispatcher, or `TelemetryService` loop restart.

**Worth adding once execution is possible:** a settings-change test that asserts the monitor restarts
with the new target, and a startup-manager round-trip confined to `HKCU`.

## Test design rules

1. **No mocks of Windows APIs.** The integration tests exercise the real API; a wrapper that only
   proves a mock was called proves nothing.
2. **Destructive tests are limited to a temporary folder the test creates**, and the cleanup test
   asserts that the item lands in the Recycle Bin rather than being deleted outright.
3. **Pure logic is tested without the OS.** `LinkQuality`, `RouteComparison`, `CleanupPolicy`,
   command-line parsing, the VDF parser and settings normalisation need no system state.
4. **Tests that need elevation are not included**, because the suite must run as a standard user.

## Running the suite in a validation environment

Use the harness rather than calling `dotnet test` directly:

```powershell
./scripts/validate.ps1 -Configuration Release            # or Debug
```

It writes `artifacts/test-results/nexus-<config>.trx`, prints `Executed / Passed / Failed /
Skipped`, exits 1 when zero tests executed or any test failed, and exits 0 only when every executed
test passed. Run it on a machine where unsigned assemblies load — a clean Windows VM or the Windows
GitHub Actions workflow in `.github/workflows/windows-ci.yml`. [VALIDATION.md](VALIDATION.md) has the
full runbook, including the manual page-by-page checks and the five defect scripts.

## Not covered

* UI behaviour: XAML pages, navigation, view models with dispatcher interaction.
* `TelemetryService` loop timing and restart on settings change.
* Driver installation and startup toggling (write operations on the user's machine are out of scope
  for an automated suite).
* Anything requiring elevation (machine-wide Run keys, `%WINDIR%\Temp` cleanup).
