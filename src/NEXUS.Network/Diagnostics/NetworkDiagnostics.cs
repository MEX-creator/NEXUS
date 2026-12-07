using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Network.Diagnostics;

/// <summary>
/// Real network measurements using the ICMP echo, TCP connect and DNS APIs.
/// A failed probe is a result, not an exception: timeouts, unreachable hosts and DNS failures
/// are all reported with their cause.
/// </summary>
public sealed class NetworkDiagnostics : INetworkDiagnostics
{
    private readonly IAppLogger _logger;

    public NetworkDiagnostics(IAppLogger logger)
    {
        _logger = logger;
    }

    public async Task<ProbeOutcome> ProbeAsync(ProbeTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            return target.Transport switch
            {
                ProbeTransport.Icmp => await ProbeIcmpAsync(target, cancellationToken).ConfigureAwait(false),
                ProbeTransport.Tcp => await ProbeTcpAsync(target, cancellationToken).ConfigureAwait(false),
                ProbeTransport.Udp => await ProbeUdpAsync(target, cancellationToken).ConfigureAwait(false),
                ProbeTransport.Dns => await ProbeDnsAsync(target, cancellationToken).ConfigureAwait(false),
                _ => ProbeOutcome.Failure(target, "Unsupported probe transport.")
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or PingException or ArgumentException or NotSupportedException)
        {
            _logger.Warning("Network", $"Probe to {target.Host} failed: {ex.Message}");
            return ProbeOutcome.Failure(target, ex.Message);
        }
    }

    private static async Task<ProbeOutcome> ProbeIcmpAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(target.Host))
        {
            return ProbeOutcome.Failure(target, "No host configured for this target.");
        }

        using var ping = new Ping();
        var reply = await ping.SendPingAsync(target.Host, 1500).WaitAsync(cancellationToken).ConfigureAwait(false);

        if (reply.Status == IPStatus.Success)
        {
            // The ping API measures the round trip inside the ICMP stack; use its value.
            return new ProbeOutcome(true, reply.RoundtripTime, null, target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }

        return new ProbeOutcome(false, null, Describe(reply.Status), target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
    }

    private static async Task<ProbeOutcome> ProbeTcpAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        if (target.Port is null)
        {
            return ProbeOutcome.Failure(target, "TCP probes require a port.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(target.Host, target.Port.Value, timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            return new ProbeOutcome(true, stopwatch.Elapsed.TotalMilliseconds, null, target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeOutcome(false, null, "Connection timed out.", target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }
        catch (SocketException ex)
        {
            return new ProbeOutcome(false, null, ex.SocketErrorCode.ToString(), target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }
    }

    private static async Task<ProbeOutcome> ProbeUdpAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        if (target.Port is null)
        {
            return ProbeOutcome.Failure(target, "UDP probes require a port.");
        }

        // UDP has no handshake, so success means "the datagram left the host and no ICMP
        // port-unreachable came back within the timeout". This is a reachability test, not a
        // latency measurement; the round trip is reported as null.
        using var client = new UdpClient();
        var address = await ResolveAddressAsync(target.Host, cancellationToken).ConfigureAwait(false);
        if (address is null)
        {
            return new ProbeOutcome(false, null, "Host name could not be resolved.", target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }

        try
        {
            var payload = new byte[12];
            Random.Shared.NextBytes(payload);
            await client.SendAsync(payload, new IPEndPoint(address, target.Port.Value), cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(700));
            try
            {
                var response = await client.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                return new ProbeOutcome(true, null, $"Replied with {response.Buffer.Length} bytes.", target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ProbeOutcome(true, null, "No reply; endpoint accepted the datagram path (no ICMP rejection).", target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                return new ProbeOutcome(false, null, "Port closed (ICMP port unreachable).", target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
            }
        }
        catch (SocketException ex)
        {
            return new ProbeOutcome(false, null, ex.SocketErrorCode.ToString(), target.Transport, target.Host, target.Port, DateTimeOffset.UtcNow);
        }
    }

    private static async Task<ProbeOutcome> ProbeDnsAsync(ProbeTarget target, CancellationToken cancellationToken)
    {
        var diagnostic = await ResolveCoreAsync(target.Host, cancellationToken).ConfigureAwait(false);
        return new ProbeOutcome(
            diagnostic.Success,
            diagnostic.ResolveMs,
            diagnostic.Error,
            ProbeTransport.Dns,
            target.Host,
            target.Port,
            DateTimeOffset.UtcNow);
    }

    public async Task<DnsDiagnostic> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        return await ResolveCoreAsync(host, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<DnsDiagnostic> ResolveCoreAsync(string host, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return new DnsDiagnostic(host ?? string.Empty, false, null, [], "No host name supplied.");
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var addresses = await Dns.GetHostAddressesAsync(host, timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            var list = addresses.Select(a => a.ToString()).Distinct().ToList();
            return list.Count == 0
                ? new DnsDiagnostic(host, false, stopwatch.Elapsed.TotalMilliseconds, [], "The name resolved to no addresses.")
                : new DnsDiagnostic(host, true, stopwatch.Elapsed.TotalMilliseconds, list, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new DnsDiagnostic(host, false, null, [], "Resolution timed out.");
        }
        catch (SocketException ex)
        {
            return new DnsDiagnostic(host, false, null, [], $"DNS lookup failed: {ex.SocketErrorCode}.");
        }
    }

    private static async Task<IPAddress?> ResolveAddressAsync(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var literal))
        {
            return literal;
        }

        var diagnostic = await ResolveCoreAsync(host, cancellationToken).ConfigureAwait(false);
        if (!diagnostic.Success)
        {
            return null;
        }

        return diagnostic.Addresses
            .Select(a => IPAddress.TryParse(a, out var parsed) ? parsed : null)
            .FirstOrDefault(a => a is not null);
    }

    public async Task<NetworkIdentity> GetNetworkIdentityAsync(CancellationToken cancellationToken = default)
    {
        var gateway = await GetDefaultGatewayAsync(cancellationToken).ConfigureAwait(false);
        var localAddress = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .FirstOrDefault();

        var dnsServers = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.ToString())
            .Distinct()
            .ToList();

        // The public address is only queried when the user opens the network view; it is a single
        // HTTPS call to a public echo service and no other data is sent.
        var publicAddress = await TryGetPublicAddressAsync(cancellationToken).ConfigureAwait(false);

        return new NetworkIdentity(
            publicAddress,
            localAddress,
            gateway,
            dnsServers.Count == 0 ? null : string.Join(", ", dnsServers),
            DateTimeOffset.UtcNow);
    }

    public async Task<string?> GetDefaultGatewayAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var gateway = nic.GetIPProperties().GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

                if (gateway is not null)
                {
                    return gateway.ToString();
                }
            }
        }
        catch (NetworkInformationException ex)
        {
            _logger.Warning("Network", $"Could not read gateway addresses: {ex.Message}");
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return null;
    }

    private async Task<string?> TryGetPublicAddressAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var response = await client.GetStringAsync("https://api.ipify.org", cancellationToken).ConfigureAwait(false);
            var trimmed = response.Trim();
            return IPAddress.TryParse(trimmed, out _) ? trimmed : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            _logger.Warning("Network", $"Public address lookup failed: {ex.Message}");
            return null;
        }
    }

    private static string Describe(IPStatus status) => status switch
    {
        IPStatus.TimedOut => "Request timed out.",
        IPStatus.DestinationHostUnreachable => "Destination host unreachable.",
        IPStatus.DestinationNetworkUnreachable => "Destination network unreachable.",
        IPStatus.DestinationPortUnreachable => "Destination port unreachable.",
        IPStatus.TtlExpired => "Time to live expired.",
        IPStatus.BadDestination => "Invalid destination address.",
        _ => status.ToString()
    };
}
