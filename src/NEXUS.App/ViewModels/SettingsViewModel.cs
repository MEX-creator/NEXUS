using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Infrastructure;

namespace NEXUS.App.ViewModels;

public sealed record FeatureStatusRow(string Area, string Status, string Note);

/// <summary>
/// Application preferences and an honest capability summary, so the state of every module is
/// visible in the product itself rather than only in the documentation.
/// </summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsStore _settings;
    private readonly TelemetryService _telemetry;
    private readonly IPrivilegeService _privileges;
    private readonly NexusPaths _paths;

    [ObservableProperty] private string _targetHost = AppSettings.Default.PrimaryTargetHost;
    [ObservableProperty] private double _targetPort = AppSettings.Default.PrimaryTargetPort;
    [ObservableProperty] private double _intervalSeconds = AppSettings.Default.MonitorIntervalSeconds;
    [ObservableProperty] private double _historyWindow = AppSettings.Default.HistoryWindow;
    [ObservableProperty] private bool _startMinimized;
    [ObservableProperty] private bool _includeElevatedCleanup;

    public ObservableCollection<FeatureStatusRow> FeatureStatus { get; } = [];

    public SettingsViewModel(ISettingsStore settings, TelemetryService telemetry, IPrivilegeService privileges, NexusPaths paths)
    {
        _settings = settings;
        _telemetry = telemetry;
        _privileges = privileges;
        _paths = paths;

        var current = settings.Load();
        TargetHost = current.PrimaryTargetHost;
        TargetPort = current.PrimaryTargetPort;
        IntervalSeconds = current.MonitorIntervalSeconds;
        HistoryWindow = current.HistoryWindow;
        StartMinimized = current.StartMinimized;
        IncludeElevatedCleanup = current.IncludeElevatedCleanup;

        foreach (var row in BuildFeatureStatus())
        {
            FeatureStatus.Add(row);
        }
    }

    public string DataDirectory => _paths.DataDirectory;

    public string LogDirectory => _paths.LogDirectory;

    public string DatabasePath => _paths.DatabaseFile;

    public string PrivilegeText => _privileges.ElevationHint;

    public string VersionText => $"NEXUS {typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.1.0"} · .NET {Environment.Version}";

    private static IEnumerable<FeatureStatusRow> BuildFeatureStatus() =>
    [
        new("Hardware monitoring", "Implemented", "CPU, memory, GPU utilisation, volumes, physical disks and adapters from documented Windows sources."),
        new("Network diagnostics", "Implemented", "ICMP/TCP/UDP probes, DNS timing, jitter, loss and continuous sampling with history."),
        new("Route comparison", "Implemented (measurement)", "Direct vs relay measurements with a threshold-based recommendation. No tunnel is created."),
        new("Relay acceleration", "Blocked by infrastructure", "Requires relay servers you control plus WireGuard/Wintun integration; no infrastructure is bundled."),
        new("System cleanup", "Implemented", "Known cache locations only, preview required, Recycle Bin backed, protected paths refused."),
        new("Startup management", "Implemented", "Run keys and Startup folders, reversible through backups; machine-wide entries need elevation."),
        new("Game library", "Implemented", "Steam manifest detection and manual entries, session tracking from the game process."),
        new("Driver management", "Implemented (read-only)", "Inventory plus Windows Update driver query. Installation and backup need elevation and are not automated."),
        new("Software uninstaller", "Implemented", "Launches registered uninstallers; leftover detection requires evidence and never guesses by name."),
        new("Security audit", "Implemented (read-only)", "Defender, firewall, update and privacy checks with links to Windows settings."),
        new("Temperature sensors", "Blocked by privilege model", "Requires a kernel sensor driver; intentionally not installed without explicit review.")
    ];

    [RelayCommand]
    private async Task SaveAsync()
    {
        var settings = new AppSettings(
            TargetHost,
            (int)Math.Round(TargetPort),
            (int)Math.Round(IntervalSeconds),
            (int)Math.Round(HistoryWindow),
            StartMinimized,
            IncludeElevatedCleanup).Normalize();

        await RunAsync("Saving settings…", async () =>
        {
            _settings.Save(settings);
            await _telemetry.ApplySettingsAsync(settings);

            TargetHost = settings.PrimaryTargetHost;
            TargetPort = settings.PrimaryTargetPort;
            IntervalSeconds = settings.MonitorIntervalSeconds;
            HistoryWindow = settings.HistoryWindow;
            StatusMessage = "Settings saved and monitoring restarted with the new target.";
        });
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        TargetHost = AppSettings.Default.PrimaryTargetHost;
        TargetPort = AppSettings.Default.PrimaryTargetPort;
        IntervalSeconds = AppSettings.Default.MonitorIntervalSeconds;
        HistoryWindow = AppSettings.Default.HistoryWindow;
        StartMinimized = AppSettings.Default.StartMinimized;
        IncludeElevatedCleanup = AppSettings.Default.IncludeElevatedCleanup;
        StatusMessage = "Defaults restored in the form. Choose Save to apply.";
    }

    [RelayCommand]
    private async Task OpenDataFolderAsync()
    {
        var opened = await DialogService.OpenExternalAsync(_paths.DataDirectory);
        if (!opened)
        {
            ErrorMessage = "The data folder could not be opened.";
        }
    }

    [RelayCommand]
    private async Task OpenLogFolderAsync()
    {
        var opened = await DialogService.OpenExternalAsync(_paths.LogDirectory);
        if (!opened)
        {
            ErrorMessage = "The log folder could not be opened.";
        }
    }
}
