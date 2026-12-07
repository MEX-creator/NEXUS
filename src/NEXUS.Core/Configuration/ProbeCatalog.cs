using NEXUS.Core.Models;

namespace NEXUS.Core.Configuration;

/// <summary>
/// Well-known, operator-published measurement endpoints. These are ordinary public hosts used
/// for latency and reachability measurement. They are not relays and provide no acceleration.
/// </summary>
public static class ProbeCatalog
{
    public static ProbeTarget Loopback { get; } = new("loopback", "Loopback", "127.0.0.1", null, ProbeTransport.Icmp);

    public static ProbeTarget Gateway { get; } = new("gateway", "Local gateway", "", null, ProbeTransport.Icmp);

    public static IReadOnlyList<ProbeTarget> InternetTargets { get; } =
    [
        new("cf-dns", "Cloudflare DNS", "1.1.1.1", null, ProbeTransport.Icmp),
        new("google-dns", "Google DNS", "8.8.8.8", null, ProbeTransport.Icmp),
        new("quad9", "Quad9 DNS", "9.9.9.9", null, ProbeTransport.Icmp)
    ];

    public static IReadOnlyList<ProbeTarget> ServiceTargets { get; } =
    [
        new("cf-https", "Cloudflare HTTPS", "1.1.1.1", 443, ProbeTransport.Tcp),
        new("steam-cm", "Steam connection manager", "cm.steampowered.com", 27017, ProbeTransport.Tcp)
    ];

    public static IReadOnlyList<string> DnsHosts { get; } =
    [
        "steampowered.com",
        "cloudflare.com",
        "microsoft.com"
    ];
}
