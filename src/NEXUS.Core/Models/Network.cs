namespace NEXUS.Core.Models;

public enum ProbeTransport
{
    Icmp,
    Tcp,
    Udp,
    Dns
}

/// <summary>
/// A diagnostic destination. Port is only meaningful for TCP/UDP probes and is ignored for ICMP.
/// </summary>
public sealed record ProbeTarget(
    string Id,
    string DisplayName,
    string Host,
    int? Port,
    ProbeTransport Transport)
{
    public string DisplayEndpoint => Port is null ? $"{Host} ({Transport})" : $"{Host}:{Port} ({Transport})";
}

public sealed record ProbeOutcome(
    bool Success,
    double? RoundTripMs,
    string? Error,
    ProbeTransport Transport,
    string Host,
    int? Port,
    DateTimeOffset Timestamp)
{
    public static ProbeOutcome Failure(ProbeTarget target, string error) =>
        new(false, null, error, target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
}

public sealed record LatencySample(DateTimeOffset Timestamp, double? RoundTripMs)
{
    public bool Succeeded => RoundTripMs is not null;
}

/// <summary>
/// Derived connection quality over a window of samples.
/// Jitter is the mean absolute difference between consecutive successful round trips
/// (RFC 3550-style smoothed inter-arrival variation, without weighting).
/// </summary>
public sealed record LinkQuality(
    double? LatestMs,
    double? AverageMs,
    double? MinMs,
    double? MaxMs,
    double? JitterMs,
    double PacketLossPercent,
    int SampleCount,
    int FailureCount,
    DateTimeOffset? LastSampleAt)
{
    public static LinkQuality Empty { get; } = new(
        null, null, null, null, null, 0, 0, 0, null);

    public bool HasSamples => SampleCount > 0;

    /// <summary>
    /// Builds quality metrics from raw samples, newest last. Only the most recent
    /// <paramref name="window"/> samples are considered.
    /// </summary>
    public static LinkQuality FromSamples(IReadOnlyList<LatencySample> samples, int window = 60)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (window <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(window), "Window must be positive.");
        }

        if (samples.Count == 0)
        {
            return Empty;
        }

        var start = Math.Max(0, samples.Count - window);
        var windowed = new List<LatencySample>(window);
        for (var i = start; i < samples.Count; i++)
        {
            windowed.Add(samples[i]);
        }

        var successes = new List<double>(windowed.Count);
        var failures = 0;
        foreach (var sample in windowed)
        {
            if (sample.Succeeded)
            {
                successes.Add(sample.RoundTripMs!.Value);
            }
            else
            {
                failures++;
            }
        }

        if (successes.Count == 0)
        {
            return new LinkQuality(null, null, null, null, null, 100, windowed.Count, failures, windowed[^1].Timestamp);
        }

        double sum = 0, min = double.MaxValue, max = double.MinValue;
        for (var i = 0; i < successes.Count; i++)
        {
            var value = successes[i];
            sum += value;
            if (value < min) min = value;
            if (value > max) max = value;
        }

        double jitter = 0;
        if (successes.Count >= 2)
        {
            double variationSum = 0;
            for (var i = 1; i < successes.Count; i++)
            {
                variationSum += Math.Abs(successes[i] - successes[i - 1]);
            }

            jitter = variationSum / (successes.Count - 1);
        }

        var loss = windowed.Count == 0 ? 0 : failures * 100.0 / windowed.Count;
        return new LinkQuality(
            successes[^1],
            sum / successes.Count,
            min,
            max,
            jitter,
            loss,
            windowed.Count,
            failures,
            windowed[^1].Timestamp);
    }
}

public enum RouteVerdict
{
    InsufficientData,
    DirectPreferred,
    AcceleratedPreferred,
    Equivalent
}

/// <summary>
/// Result of comparing a direct path with a candidate accelerated path.
/// A recommendation is only produced when both paths have enough samples and the measured
/// improvement clears both an absolute and a relative threshold.
/// </summary>
public sealed record RouteComparison(
    string TargetName,
    LinkQuality Direct,
    LinkQuality Accelerated,
    double? ImprovementMs,
    double? ImprovementPercent,
    RouteVerdict Verdict,
    string Explanation)
{
    public const double MinimumImprovementMs = 3.0;
    public const double MinimumImprovementPercent = 8.0;
    public const int MinimumSamplesPerPath = 8;

    public static RouteComparison Create(string targetName, LinkQuality direct, LinkQuality accelerated)
    {
        ArgumentNullException.ThrowIfNull(direct);
        ArgumentNullException.ThrowIfNull(accelerated);

        if (direct.SampleCount < MinimumSamplesPerPath || accelerated.SampleCount < MinimumSamplesPerPath)
        {
            return new RouteComparison(targetName, direct, accelerated, null, null, RouteVerdict.InsufficientData,
                $"Need at least {MinimumSamplesPerPath} measurements on each path before comparing " +
                $"(direct: {direct.SampleCount}, accelerated: {accelerated.SampleCount}).");
        }

        if (direct.AverageMs is null || accelerated.AverageMs is null)
        {
            return new RouteComparison(targetName, direct, accelerated, null, null, RouteVerdict.InsufficientData,
                "At least one path has no successful measurements, so no comparison is possible.");
        }

        var improvementMs = direct.AverageMs.Value - accelerated.AverageMs.Value;
        var improvementPercent = direct.AverageMs.Value <= 0
            ? 0
            : improvementMs / direct.AverageMs.Value * 100.0;

        // Packet loss matters more than a few milliseconds of latency.
        if (accelerated.PacketLossPercent > direct.PacketLossPercent + 1.0)
        {
            return new RouteComparison(targetName, direct, accelerated, improvementMs, improvementPercent,
                RouteVerdict.DirectPreferred,
                $"The accelerated path loses {accelerated.PacketLossPercent:0.0}% of probes versus " +
                $"{direct.PacketLossPercent:0.0}% direct, so it is not recommended despite its latency.");
        }

        if (improvementMs >= MinimumImprovementMs && improvementPercent >= MinimumImprovementPercent)
        {
            return new RouteComparison(targetName, direct, accelerated, improvementMs, improvementPercent,
                RouteVerdict.AcceleratedPreferred,
                $"Measured {improvementMs:0.0} ms ({improvementPercent:0.0}%) lower average latency via the accelerated path.");
        }

        if (Math.Abs(improvementMs) < MinimumImprovementMs)
        {
            return new RouteComparison(targetName, direct, accelerated, improvementMs, improvementPercent,
                RouteVerdict.Equivalent,
                $"The paths are within {MinimumImprovementMs:0.0} ms of each other; acceleration would add complexity without a measurable gain.");
        }

        return new RouteComparison(targetName, direct, accelerated, improvementMs, improvementPercent,
            RouteVerdict.DirectPreferred,
            improvementMs < 0
                ? $"The accelerated path measured {-improvementMs:0.0} ms slower than a direct connection."
                : $"The improvement of {improvementMs:0.0} ms is below the {MinimumImprovementPercent:0.0}% relevance threshold.");
    }
}

/// <summary>
/// A user-supplied relay/proxy endpoint to evaluate. NEXUS does not ship relay infrastructure;
/// entries are configured by the user and are measurements only until a tunnel is attached.
/// </summary>
public sealed record RelayEndpoint(
    string Id,
    string Name,
    string Host,
    int Port,
    ProbeTransport Transport,
    string? Region,
    bool Enabled)
{
    public ProbeTarget ToTarget(string targetId) =>
        new(targetId, Name, Host, Port, Transport);
}

public sealed record DnsDiagnostic(
    string Host,
    bool Success,
    double? ResolveMs,
    IReadOnlyList<string> Addresses,
    string? Error);

public sealed record NetworkIdentity(
    string? PublicIpAddress,
    string? LocalIpAddress,
    string? Gateway,
    string? DnsServers,
    DateTimeOffset CapturedAt);
