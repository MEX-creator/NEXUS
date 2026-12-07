using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

/// <summary>
/// Dashboard summary built from live telemetry. Every value shown here comes from a real
/// measurement; recommendations are derived from explicit thresholds on that data.
/// </summary>
public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly TelemetryService _telemetry;
    private readonly ICleanupService _cleanup;
    private readonly IRecycleBinService _recycleBin;
    private readonly DialogService _dialogs;
    private readonly UiDispatcher _ui;
    private readonly IHistoryStore _history;
    private readonly IGameSessionTracker _sessions;

    [ObservableProperty] private string _machineName = "—";
    [ObservableProperty] private string _cpuName = "Detecting hardware…";
    [ObservableProperty] private string _gpuName = "—";
    [ObservableProperty] private string _uptimeText = "—";
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuValueText = "—";
    [ObservableProperty] private double _memoryPercent;
    [ObservableProperty] private string _memoryValueText = "—";
    [ObservableProperty] private double _diskPercent;
    [ObservableProperty] private string _diskValueText = "—";
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _jitterText = "—";
    [ObservableProperty] private string _lossText = "—";
    [ObservableProperty] private string _latencyStateText = "Waiting for the first measurement";
    [ObservableProperty] private string _overallStatus = "Starting up";
    [ObservableProperty] private string _overallStatusDetail = "Collecting live data from Windows performance counters.";
    [ObservableProperty] private string _overallSeverity = "Unknown";
    [ObservableProperty] private string _activeGameName = "No active session";
    [ObservableProperty] private string _connectionText = "—";
    [ObservableProperty] private string _targetText = "—";
    [ObservableProperty] private IReadOnlyList<double> _latencyChart = [];

    public ObservableCollection<string> Recommendations { get; } = [];

    public DashboardViewModel(
        TelemetryService telemetry,
        ICleanupService cleanup,
        IRecycleBinService recycleBin,
        DialogService dialogs,
        UiDispatcher ui,
        IHistoryStore history,
        IGameSessionTracker sessions)
    {
        _telemetry = telemetry;
        _cleanup = cleanup;
        _recycleBin = recycleBin;
        _dialogs = dialogs;
        _ui = ui;
        _history = history;
        _sessions = sessions;

        _telemetry.SnapshotUpdated += OnSnapshot;
        _telemetry.QualityUpdated += OnQuality;

        // The active-game tile reports the tracked session, never a placeholder.
        _sessions.SessionStarted += (_, session) =>
            _ui.Post(() => ActiveGameName = $"{session.GameName} — tracking");
        _sessions.SessionCompleted += (_, session) =>
            _ui.Post(() => ActiveGameName = $"Last session: {session.GameName}");

        if (_sessions.ActiveSession is { } active)
        {
            ActiveGameName = $"{active.GameName} — tracking";
        }

        ApplySnapshot(_telemetry.Latest);
        ApplyQuality(_telemetry.Quality);
    }

    private void OnSnapshot(object? sender, SystemSnapshot snapshot) => _ui.Post(() => ApplySnapshot(snapshot));

    private void OnQuality(object? sender, LinkQuality quality) => _ui.Post(() => ApplyQuality(quality));

    private void ApplySnapshot(SystemSnapshot snapshot)
    {
        if (snapshot.CapturedAt == DateTimeOffset.MinValue)
        {
            return;
        }

        MachineName = snapshot.Identity.MachineName;
        CpuName = snapshot.Identity.CpuName;
        GpuName = snapshot.Gpus.Count == 0 ? "No GPU reported" : string.Join(", ", snapshot.Gpus.Select(g => g.Name));
        UptimeText = Display.Duration(snapshot.Identity.Uptime);

        CpuPercent = snapshot.Cpu.TotalPercent;
        CpuValueText = Display.Percent(snapshot.Cpu.TotalPercent);

        MemoryPercent = snapshot.Memory.UsedPercent;
        MemoryValueText = $"{Display.Bytes(snapshot.Memory.UsedBytes)} / {Display.Bytes(snapshot.Memory.TotalBytes)}";

        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var systemVolume = snapshot.Volumes.FirstOrDefault(v =>
            v.IsReady && systemRoot is not null &&
            v.Root.TrimEnd('\\').Equals(systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        if (systemVolume is not null)
        {
            DiskPercent = systemVolume.UsedPercent;
            DiskValueText = $"{Display.Bytes(systemVolume.FreeBytes)} free";
        }

        var connectedAdapter = snapshot.Adapters.FirstOrDefault(a => a.IsConnected && !a.IsLoopback);
        ConnectionText = connectedAdapter is null
            ? "No connected adapter"
            : $"{connectedAdapter.Name} · {Display.BitsPerSecond(connectedAdapter.SpeedBps)}";

        UpdateRecommendations(snapshot);
        UpdateOverallStatus();
    }

    private void ApplyQuality(LinkQuality quality)
    {
        TargetText = _telemetry.Target?.DisplayEndpoint ?? "—";
        LatencyText = Display.Milliseconds(quality.LatestMs);
        JitterText = Display.Milliseconds(quality.JitterMs);
        LossText = Display.Percent(quality.PacketLossPercent, 1);

        if (!quality.HasSamples)
        {
            LatencyStateText = "Waiting for the first measurement";
            LatencyChart = [];
            return;
        }

        LatencyStateText = quality.PacketLossPercent switch
        {
            > 5 => "Unstable connection",
            > 0 => "Minor packet loss",
            _ when quality.AverageMs is null => "No replies received",
            _ => "Stable"
        };

        LatencyChart = quality.AverageMs is null
            ? []
            : _telemetry.LatencySamples
                .Where(s => s.Succeeded)
                .TakeLast(60)
                .Select(s => s.RoundTripMs!.Value)
                .ToList();

        UpdateOverallStatus();
    }

    private void UpdateRecommendations(SystemSnapshot snapshot)
    {
        Recommendations.Clear();

        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);
        var systemVolume = snapshot.Volumes.FirstOrDefault(v =>
            v.IsReady && systemRoot is not null &&
            v.Root.TrimEnd('\\').Equals(systemRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        if (systemVolume is { UsedPercent: > 90 })
        {
            Recommendations.Add($"System drive is {systemVolume.UsedPercent:0}% full. Review large files before it affects update and game installs.");
        }

        if (snapshot.Memory.UsedPercent > 90)
        {
            Recommendations.Add("Memory pressure is high. Closing unused applications is the only reliable fix; freed RAM is not a performance feature.");
        }

        if (snapshot.Cpu.TotalPercent > 85)
        {
            Recommendations.Add("CPU usage is sustained above 85%. Check the process list for background work during gaming.");
        }

        var quality = _telemetry.Quality;
        if (quality.HasSamples && quality.PacketLossPercent > 2)
        {
            Recommendations.Add($"Packet loss of {quality.PacketLossPercent:0.0}% measured. Wi-Fi interference or a congested link is more likely than a routing problem.");
        }

        if (quality.HasSamples && quality.JitterMs > 30)
        {
            Recommendations.Add($"Jitter of {quality.JitterMs:0.0} ms detected. Investigate local bufferbloat before considering any relay.");
        }

        if (Recommendations.Count == 0)
        {
            Recommendations.Add("No issues detected from current measurements. Run a cleanup scan to check for recoverable disk space.");
        }
    }

    private void UpdateOverallStatus()
    {
        var quality = _telemetry.Quality;
        var snapshot = _telemetry.Latest;

        if (snapshot.CapturedAt == DateTimeOffset.MinValue)
        {
            OverallStatus = "Starting up";
            OverallSeverity = "Unknown";
            OverallStatusDetail = "Collecting live data from Windows performance counters.";
            return;
        }

        if (quality.HasSamples && quality.PacketLossPercent >= 5)
        {
            OverallStatus = "Network degraded";
            OverallSeverity = "Warning";
            OverallStatusDetail = $"{quality.PacketLossPercent:0.0}% of probes to {_telemetry.Target?.Host} were lost.";
            return;
        }

        if (snapshot.Cpu.TotalPercent > 90 || snapshot.Memory.UsedPercent > 93)
        {
            OverallStatus = "System under load";
            OverallSeverity = "Warning";
            OverallStatusDetail = "CPU or memory usage is high enough to affect responsiveness.";
            return;
        }

        if (!quality.HasSamples)
        {
            OverallStatus = "Measuring network";
            OverallSeverity = "Info";
            OverallStatusDetail = "Hardware is reporting normally; waiting for latency samples.";
            return;
        }

        OverallStatus = "System healthy";
        OverallSeverity = "Ok";
        OverallStatusDetail =
            $"CPU {snapshot.Cpu.TotalPercent:0}% · memory {snapshot.Memory.UsedPercent:0}% · " +
            $"latency {Display.Milliseconds(quality.AverageMs)} average to {_telemetry.Target?.Host}.";
    }

    [RelayCommand]
    private async Task ScanCleanupAsync()
    {
        await RunAsync("Scanning known cache and temporary locations…", async () =>
        {
            var result = await _cleanup.ScanAsync();
            StatusMessage = result.RemovableCount == 0
                ? "Nothing removable was found in the scanned locations."
                : $"{result.RemovableCount} items can be removed safely, recovering about {Display.Bytes(result.RemovableBytes)}. Open the System Optimizer to review them.";
            await _history.RecordOperationAsync("Dashboard", "Cleanup scan", $"{result.RemovableCount} items, {Display.Bytes(result.TotalBytes)}", OperationOutcome.Success);
        });
    }

    [RelayCommand]
    private async Task EmptyRecycleBinAsync()
    {
        var info = await _recycleBin.GetInfoAsync();
        if (!info.Available)
        {
            await _dialogs.ShowMessageAsync("Recycle Bin", "The Recycle Bin could not be read for this account.");
            return;
        }

        if (info.ItemCount == 0)
        {
            await _dialogs.ShowMessageAsync("Recycle Bin", "The Recycle Bin is already empty.");
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Empty the Recycle Bin?",
            $"{info.ItemCount} items ({Display.Bytes(info.SizeBytes)}) will be permanently deleted. This cannot be undone.",
            "Empty Recycle Bin");

        if (!confirmed)
        {
            return;
        }

        await RunAsync("Emptying the Recycle Bin…", async () =>
        {
            var success = await _recycleBin.EmptyAsync();
            StatusMessage = success ? "Recycle Bin emptied." : "The Recycle Bin could not be emptied.";
            if (!success)
            {
                ErrorMessage = "Windows reported a failure while emptying the Recycle Bin.";
            }
        });
    }

    [RelayCommand]
    private void Refresh()
    {
        ApplySnapshot(_telemetry.Latest);
        ApplyQuality(_telemetry.Quality);
        StatusMessage = "Refreshed from the latest live sample.";
    }
}
