using NEXUS.Core.Models;
using Xunit;

namespace NEXUS.Tests;

/// <summary>
/// The monitoring target is derived from the saved settings, so the port the user configures has
/// to reach the probe instead of being ignored.
/// </summary>
public class PrimaryTargetTests
{
    [Fact]
    public void ConfiguredPortSelectsTcp()
    {
        var target = new AppSettings("1.1.1.1", 443, 2, 60, false, false).ToPrimaryTarget();

        Assert.Equal(ProbeTransport.Tcp, target.Transport);
        Assert.Equal(443, target.Port);
        Assert.Equal("1.1.1.1:443 (Tcp)", target.DisplayEndpoint);
    }

    [Fact]
    public void ZeroPortSelectsIcmp()
    {
        var target = new AppSettings("8.8.8.8", 0, 2, 60, false, false).ToPrimaryTarget();

        Assert.Equal(ProbeTransport.Icmp, target.Transport);
        Assert.Null(target.Port);
        Assert.Contains("Icmp", target.DisplayEndpoint, StringComparison.Ordinal);
    }

    [Fact]
    public void OutOfRangePortIsClampedIntoTheUsableRange()
    {
        Assert.Equal(65535, new AppSettings("1.1.1.1", 90000, 2, 60, false, false).ToPrimaryTarget().Port);

        // A negative port clamps to 0, and 0 means ICMP, so the target carries no port at all.
        var icmp = new AppSettings("1.1.1.1", -5, 2, 60, false, false).ToPrimaryTarget();
        Assert.Null(icmp.Port);
        Assert.Equal(ProbeTransport.Icmp, icmp.Transport);
    }

    [Fact]
    public void BlankHostFallsBackToTheDefaultAndIntervalIsClamped()
    {
        var normalized = new AppSettings("   ", 443, 600, 5, false, false).Normalize();

        Assert.Equal(AppSettings.Default.PrimaryTargetHost, normalized.PrimaryTargetHost);
        Assert.Equal(30, normalized.MonitorIntervalSeconds);
        Assert.Equal(20, normalized.HistoryWindow);
    }
}
