using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Network.Latency;

/// <summary>
/// Samples one target on a fixed interval and keeps a bounded in-memory window. Each probe is
/// persisted to history when a store is supplied; persistence failures never stop sampling.
/// </summary>
public sealed class LatencyMonitor : ILatencyMonitor
{
    private readonly INetworkDiagnostics _diagnostics;
    private readonly IHistoryStore? _history;
    private readonly IAppLogger _logger;
    private int _window;
    private readonly object _gate = new();
    private readonly List<LatencySample> _samples = [];
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;

    public LatencyMonitor(INetworkDiagnostics diagnostics, IAppLogger logger, int window = 120, IHistoryStore? history = null)
    {
        _diagnostics = diagnostics;
        _logger = logger;
        _window = Math.Clamp(window, 10, 2000);
        _history = history;
    }

    public ProbeTarget? Target { get; private set; }

    public bool IsRunning => _loop is { IsCompleted: false };

    public IReadOnlyList<LatencySample> Samples
    {
        get
        {
            lock (_gate)
            {
                return _samples.ToArray();
            }
        }
    }

    public int WindowSize
    {
        get => _window;
        set => _window = Math.Clamp(value, 10, 2000);
    }

    public LinkQuality Quality => LinkQuality.FromSamples(Samples, _window);

    public event EventHandler<LatencySample>? SampleRecorded;

    public async Task StartAsync(ProbeTarget target, TimeSpan interval, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (interval < TimeSpan.FromMilliseconds(200))
        {
            interval = TimeSpan.FromMilliseconds(200);
        }

        await StopAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            _samples.Clear();
        }

        Target = target;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunAsync(target, interval, token), CancellationToken.None);
        _logger.Info("Network", $"Latency monitor started for {target.DisplayEndpoint} every {interval.TotalMilliseconds:0} ms.");
    }

    private async Task RunAsync(ProbeTarget target, TimeSpan interval, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            ProbeOutcome outcome;
            try
            {
                outcome = await _diagnostics.ProbeAsync(target, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error("Network", $"Unexpected probe failure for {target.DisplayEndpoint}.", ex);
                outcome = ProbeOutcome.Failure(target, ex.Message);
            }

            var sample = new LatencySample(outcome.Timestamp, outcome.Success ? outcome.RoundTripMs : null);
            lock (_gate)
            {
                _samples.Add(sample);
                if (_samples.Count > _window)
                {
                    _samples.RemoveRange(0, _samples.Count - _window);
                }
            }

            SampleRecorded?.Invoke(this, sample);

            if (_history is not null)
            {
                // Fire-and-forget persistence: a busy disk must not delay the sampling cadence.
                _ = _history.RecordLatencyAsync(target.Id, sample, CancellationToken.None);
            }

            var elapsed = DateTimeOffset.UtcNow - started;
            var remaining = interval - elapsed;
            try
            {
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        var loop = _loop;
        _cts = null;
        _loop = null;

        if (cts is null)
        {
            return;
        }

        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Already stopped.
        }

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on stop.
            }
        }

        cts.Dispose();
        _logger.Info("Network", "Latency monitor stopped.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
    }
}
