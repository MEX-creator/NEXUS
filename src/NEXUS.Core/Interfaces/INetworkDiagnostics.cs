using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface INetworkDiagnostics
{
    /// <summary>Executes a single probe and never throws for an unreachable target.</summary>
    Task<ProbeOutcome> ProbeAsync(ProbeTarget target, CancellationToken cancellationToken = default);

    Task<DnsDiagnostic> ResolveAsync(string host, CancellationToken cancellationToken = default);

    Task<NetworkIdentity> GetNetworkIdentityAsync(CancellationToken cancellationToken = default);

    /// <summary>Resolves the default gateway address, or null when no gateway is reachable.</summary>
    Task<string?> GetDefaultGatewayAsync(CancellationToken cancellationToken = default);
}
