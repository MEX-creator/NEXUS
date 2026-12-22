# Third-party notices

NEXUS is released under the MIT licence (see [LICENSE](LICENSE)). It redistributes the following
packages when self-contained output is published. Each entry lists the package, the version pinned
in the project files, its licence and where it is used.

| Package | Version | Licence | Used for |
| --- | --- | --- | --- |
| Microsoft.WindowsAppSDK | 1.8.260921001 | Microsoft proprietary (Windows App SDK licence) | WinUI 3 runtime and controls |
| Microsoft.Windows.SDK.BuildTools | 10.0.26100.7175 | Microsoft proprietary | Windows SDK tooling for XAML and manifest compilation |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | `ObservableObject`, `[ObservableProperty]`, `[RelayCommand]` |
| Microsoft.Extensions.DependencyInjection | 10.0.15 | MIT | Composition root |
| Microsoft.Data.Sqlite | 10.0.15 | MIT | SQLite access |
| SQLitePCLRaw.bundle_e_sqlite3 (transitive) | 2.1.13 | Apache-2.0 | Native SQLite provider |
| System.Management | 10.0.15 | MIT | WMI queries |
| System.Diagnostics.PerformanceCounter | 10.0.15 | MIT | CPU, memory and GPU Engine counters |
| xunit | 2.9.3 | Apache-2.0 | Test framework |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 | Test runner integration |
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | Test host |

## Notes

* The .NET runtime itself is distributed under the MIT licence by the .NET Foundation; the
  self-contained build includes it.
* SQLite is in the public domain. The `e_sqlite3` native library is redistributed by SQLitePCLRaw
  under the Apache-2.0 licence.
* Windows App SDK components are redistributed under Microsoft's Windows App SDK licence terms; the
  self-contained deployment includes them unmodified. Publishing this application commercially may
  require reviewing those terms.

## Deliberately not used

* **LibreHardwareMonitor / kernel sensor drivers** — would require elevation and HVCI review; not
  referenced and not bundled.
* **WireGuard / Wintun** — would be needed for real relay acceleration; not referenced.
* **Any analytics, crash-reporting or advertising SDK** — none is present. NEXUS sends no telemetry.

## Fonts and icons

The UI uses Segoe UI Variable and Segoe Fluent Icons, which ship with Windows and are not
redistributed. No third-party icon set is bundled.
