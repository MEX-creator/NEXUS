using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

/// <summary>
/// Continuous latency sampling for one target. Samples are kept in memory in a bounded ring
/// and the current quality is recomputed after each probe.
/// </summary>
public interface ILatencyMonitor : IAsyncDisposable
{
    ProbeTarget? Target { get; }

    bool IsRunning { get; }

    IReadOnlyList<LatencySample> Samples { get; }

    /// <summary>Number of most recent samples used for quality calculations.</summary>
    int WindowSize { get; set; }

    LinkQuality Quality { get; }

    event EventHandler<LatencySample>? SampleRecorded;

    Task StartAsync(ProbeTarget target, TimeSpan interval, CancellationToken cancellationToken = default);

    Task StopAsync();
}

public interface IRouteEvaluator
{
    /// <summary>
    /// Measures a direct target and a relay endpoint for <paramref name="duration"/> and returns a
    /// comparison. No recommendation is produced from insufficient data.
    /// </summary>
    Task<RouteComparison> CompareAsync(
        ProbeTarget direct,
        RelayEndpoint relay,
        TimeSpan duration,
        IProgress<RouteComparison>? progress = null,
        CancellationToken cancellationToken = default);
}
