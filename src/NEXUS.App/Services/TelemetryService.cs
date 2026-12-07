using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Network.Latency;

namespace NEXUS.App.Services;

/// <summary>
/// Runs the shared background telemetry loops: hardware snapshots on the configured interval
/// and continuous latency sampling for the primary target. Pages subscribe instead of starting
/// their own polling, so the app keeps a single, consistent source of live data.
/// </summary>
public sealed class TelemetryService : IAsyncDisposable
{
    private readonly IHardwareMonitor _hardware;
    private readonly ILatencyMonitor _latency;
    private readonly ISettingsStore _settings;
    private readonly IAppLogger _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;

    public TelemetryService(
        IHardwareMonitor hardware,
        ILatencyMonitor latency,
        ISettingsStore settings,
        IAppLogger logger)
    {
        _hardware = hardware;
        _latency = latency;
        _settings = settings;
        _logger = logger;
        _latency.SampleRecorded += OnSampleRecorded;
    }

    public SystemSnapshot Latest { get; private set; } = SystemSnapshot.Empty;

    public LinkQuality Quality => _latency.Quality;

    public ProbeTarget? Target => _latency.Target;

    public IReadOnlyList<LatencySample> LatencySamples => _latency.Samples;

    public bool IsMonitoring => _loop is { IsCompleted: false };

    public AppSettings Settings { get; private set; } = AppSettings.Default;

    public event EventHandler<SystemSnapshot>? SnapshotUpdated;

    public event EventHandler<LinkQuality>? QualityUpdated;

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsMonitoring)
        {
            return;
        }

        Settings = _settings.Load();
        _latency.WindowSize = Settings.HistoryWindow;
        var target = Settings.ToPrimaryTarget();
        var interval = TimeSpan.FromSeconds(Settings.MonitorIntervalSeconds);

        try
        {
            await _latency.StartAsync(target, interval).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Telemetry", "Latency monitoring could not start.", ex);
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => HardwareLoopAsync(interval, token), CancellationToken.None);
        _logger.Info("Telemetry", $"Telemetry started: {target.DisplayEndpoint} every {interval.TotalSeconds:0}s.");
    }

    private async Task HardwareLoopAsync(TimeSpan interval, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var snapshot = await _hardware.CaptureAsync(token).ConfigureAwait(false);
                Latest = snapshot;
                SnapshotUpdated?.Invoke(this, snapshot);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error("Telemetry", "Hardware capture failed.", ex);
            }

            try
            {
                await Task.Delay(interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void OnSampleRecorded(object? sender, LatencySample sample)
    {
        QualityUpdated?.Invoke(this, _latency.Quality);
    }

    /// <summary>Applies changed settings by restarting both loops.</summary>
    public async Task ApplySettingsAsync(AppSettings settings)
    {
        await StopAsync().ConfigureAwait(false);
        Settings = settings;
        await StartAsync().ConfigureAwait(false);
        QualityUpdated?.Invoke(this, _latency.Quality);
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            _loop = null;
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }

        await _latency.StopAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _latency.SampleRecorded -= OnSampleRecorded;
        await StopAsync().ConfigureAwait(false);
        await _latency.DisposeAsync().ConfigureAwait(false);
    }
}
