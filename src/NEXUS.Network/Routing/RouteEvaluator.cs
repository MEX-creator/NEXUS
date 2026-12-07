using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Network.Routing;

/// <summary>
/// Measures a direct target and a candidate relay endpoint under the same conditions and
/// compares them. Only real measurements are used; the evaluator never assumes a relay is
/// faster, and it refuses to recommend one from too few samples.
/// </summary>
public sealed class RouteEvaluator : IRouteEvaluator
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(600);

    private readonly INetworkDiagnostics _diagnostics;
    private readonly IAppLogger _logger;

    public RouteEvaluator(INetworkDiagnostics diagnostics, IAppLogger logger)
    {
        _diagnostics = diagnostics;
        _logger = logger;
    }

    public async Task<RouteComparison> CompareAsync(
        ProbeTarget direct,
        RelayEndpoint relay,
        TimeSpan duration,
        IProgress<RouteComparison>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(direct);
        ArgumentNullException.ThrowIfNull(relay);

        if (duration < TimeSpan.FromSeconds(3))
        {
            duration = TimeSpan.FromSeconds(3);
        }

        if (duration > TimeSpan.FromMinutes(5))
        {
            duration = TimeSpan.FromMinutes(5);
        }

        var relayTarget = relay.ToTarget($"relay:{relay.Id}");
        var directSamples = new List<LatencySample>();
        var relaySamples = new List<LatencySample>();
        var deadline = DateTimeOffset.UtcNow + duration;

        _logger.Info("Routing", $"Comparing direct {direct.DisplayEndpoint} against relay {relayTarget.DisplayEndpoint} for {duration.TotalSeconds:0} s.");

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directOutcome = await _diagnostics.ProbeAsync(direct, cancellationToken).ConfigureAwait(false);
            var relayOutcome = await _diagnostics.ProbeAsync(relayTarget, cancellationToken).ConfigureAwait(false);

            directSamples.Add(new LatencySample(directOutcome.Timestamp, directOutcome.Success ? directOutcome.RoundTripMs : null));
            relaySamples.Add(new LatencySample(relayOutcome.Timestamp, relayOutcome.Success ? relayOutcome.RoundTripMs : null));

            progress?.Report(RouteComparison.Create(
                direct.DisplayName,
                LinkQuality.FromSamples(directSamples, directSamples.Count),
                LinkQuality.FromSamples(relaySamples, relaySamples.Count)));

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            try
            {
                await Task.Delay(remaining < SampleInterval ? remaining : SampleInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        var directQuality = LinkQuality.FromSamples(directSamples, directSamples.Count);
        var relayQuality = LinkQuality.FromSamples(relaySamples, relaySamples.Count);
        var comparison = RouteComparison.Create(direct.DisplayName, directQuality, relayQuality);

        _logger.Info("Routing", $"Route comparison for '{direct.DisplayName}': {comparison.Verdict} — {comparison.Explanation}");
        return comparison;
    }
}
