using NEXUS.Core.Models;
using Xunit;

namespace NEXUS.Tests;

public class RouteComparisonTests
{
    private static LinkQuality Quality(double? averageMs, double lossPercent = 0, int samples = 30) =>
        new(averageMs, averageMs, averageMs, averageMs, 1, lossPercent, samples, 0, DateTimeOffset.UtcNow);

    [Fact]
    public void InsufficientSamplesYieldNoRecommendation()
    {
        var result = RouteComparison.Create("Game", Quality(50, samples: 3), Quality(30, samples: 3));

        Assert.Equal(RouteVerdict.InsufficientData, result.Verdict);
        Assert.Null(result.ImprovementMs);
        Assert.Contains("at least", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClearLatencyImprovementIsRecommended()
    {
        var result = RouteComparison.Create("Game", Quality(50), Quality(35));

        Assert.Equal(RouteVerdict.AcceleratedPreferred, result.Verdict);
        Assert.Equal(15, result.ImprovementMs!.Value, 3);
        Assert.Equal(30, result.ImprovementPercent!.Value, 3);
    }

    [Fact]
    public void SmallDifferenceIsReportedAsEquivalent()
    {
        var result = RouteComparison.Create("Game", Quality(50), Quality(48.5));

        Assert.Equal(RouteVerdict.Equivalent, result.Verdict);
    }

    [Fact]
    public void SlowerRelayIsRejected()
    {
        var result = RouteComparison.Create("Game", Quality(50), Quality(70));

        Assert.Equal(RouteVerdict.DirectPreferred, result.Verdict);
        Assert.Contains("slower", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PacketLossOverridesLatencyGain()
    {
        var result = RouteComparison.Create("Game", Quality(50, lossPercent: 0), Quality(20, lossPercent: 5));

        Assert.Equal(RouteVerdict.DirectPreferred, result.Verdict);
        Assert.Contains("loses", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PathWithoutSuccessfulSamplesIsInsufficient()
    {
        var direct = Quality(40);
        var dead = new LinkQuality(null, null, null, null, null, 100, 30, 30, DateTimeOffset.UtcNow);

        var result = RouteComparison.Create("Game", direct, dead);

        Assert.Equal(RouteVerdict.InsufficientData, result.Verdict);
    }
}
