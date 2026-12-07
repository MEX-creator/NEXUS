namespace NEXUS.Core.Models;

public sealed record AppSettings(
    string PrimaryTargetHost,
    int PrimaryTargetPort,
    int MonitorIntervalSeconds,
    int HistoryWindow,
    bool StartMinimized,
    bool IncludeElevatedCleanup)
{
    public static AppSettings Default { get; } = new(
        PrimaryTargetHost: "1.1.1.1",
        PrimaryTargetPort: 443,
        MonitorIntervalSeconds: 2,
        HistoryWindow: 60,
        StartMinimized: false,
        IncludeElevatedCleanup: false);

    /// <summary>Clamps user-supplied values into ranges the monitor can safely operate in.</summary>
    public AppSettings Normalize()
    {
        var interval = Math.Clamp(MonitorIntervalSeconds, 1, 30);
        var window = Math.Clamp(HistoryWindow, 20, 600);
        // Port 0 is meaningful: it selects ICMP instead of a TCP connection.
        var port = Math.Clamp(PrimaryTargetPort, 0, 65535);
        var host = string.IsNullOrWhiteSpace(PrimaryTargetHost) ? Default.PrimaryTargetHost : PrimaryTargetHost.Trim();
        return this with
        {
            PrimaryTargetHost = host,
            PrimaryTargetPort = port,
            MonitorIntervalSeconds = interval,
            HistoryWindow = window
        };
    }

    /// <summary>
    /// Builds the probe the shared monitor samples. A configured port means a TCP connection is
    /// measured, which is what games actually use; port 0 falls back to an ICMP echo.
    /// </summary>
    public ProbeTarget ToPrimaryTarget()
    {
        var normalized = Normalize();
        var usesTcp = normalized.PrimaryTargetPort > 0;
        return new ProbeTarget(
            "primary",
            $"Primary target ({normalized.PrimaryTargetHost})",
            normalized.PrimaryTargetHost,
            usesTcp ? normalized.PrimaryTargetPort : null,
            usesTcp ? ProbeTransport.Tcp : ProbeTransport.Icmp);
    }
}

public sealed record ScanProgress(string Stage, int Completed, int Total, string? CurrentPath)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Completed / Total, 0, 1);
}
