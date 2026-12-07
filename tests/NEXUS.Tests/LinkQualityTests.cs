using NEXUS.Core.Models;
using Xunit;

namespace NEXUS.Tests;

public class LinkQualityTests
{
    private static LatencySample Ok(double ms, int second = 0) =>
        new(new DateTimeOffset(2026, 1, 1, 0, 0, second, TimeSpan.Zero), ms);

    private static LatencySample Lost(int second = 0) =>
        new(new DateTimeOffset(2026, 1, 1, 0, 0, second, TimeSpan.Zero), null);

    [Fact]
    public void EmptySamplesProduceEmptyQuality()
    {
        var quality = LinkQuality.FromSamples([]);

        Assert.False(quality.HasSamples);
        Assert.Null(quality.AverageMs);
        Assert.Equal(0, quality.PacketLossPercent);
    }

    [Fact]
    public void AveragesMinMaxAndJitterAreComputedFromSuccesses()
    {
        var quality = LinkQuality.FromSamples([Ok(20), Ok(30), Ok(25)]);

        Assert.Equal(3, quality.SampleCount);
        Assert.Equal(25, quality.AverageMs!.Value, 3);
        Assert.Equal(20, quality.MinMs!.Value, 3);
        Assert.Equal(30, quality.MaxMs!.Value, 3);
        Assert.Equal(25, quality.LatestMs!.Value, 3);
        // Mean absolute deviation between consecutive samples: |30-20| + |25-30| = 15 over 2 gaps.
        Assert.Equal(7.5, quality.JitterMs!.Value, 3);
    }

    [Fact]
    public void FailuresAreCountedAsPacketLoss()
    {
        var quality = LinkQuality.FromSamples([Ok(10), Lost(1), Ok(12), Lost(3)]);

        Assert.Equal(4, quality.SampleCount);
        Assert.Equal(2, quality.FailureCount);
        Assert.Equal(50, quality.PacketLossPercent, 3);
        Assert.Equal(11, quality.AverageMs!.Value, 3);
    }

    [Fact]
    public void AllFailuresReportTotalLossAndNoLatency()
    {
        var quality = LinkQuality.FromSamples([Lost(), Lost(1)]);

        Assert.Equal(100, quality.PacketLossPercent, 3);
        Assert.Null(quality.AverageMs);
        Assert.Null(quality.JitterMs);
    }

    [Fact]
    public void WindowOnlyConsidersRecentSamples()
    {
        var samples = new List<LatencySample>();
        for (var i = 0; i < 100; i++)
        {
            samples.Add(Ok(i));
        }

        var quality = LinkQuality.FromSamples(samples, window: 10);

        Assert.Equal(10, quality.SampleCount);
        Assert.Equal(99, quality.LatestMs!.Value, 3);
        Assert.Equal(94.5, quality.AverageMs!.Value, 3);
    }

    [Fact]
    public void SingleSampleHasNoJitter()
    {
        var quality = LinkQuality.FromSamples([Ok(42)]);

        Assert.Equal(0, quality.JitterMs!.Value, 3);
        Assert.Equal(0, quality.PacketLossPercent, 3);
    }

    [Fact]
    public void NonPositiveWindowIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => LinkQuality.FromSamples([Ok(10)], window: 0));
    }
}
