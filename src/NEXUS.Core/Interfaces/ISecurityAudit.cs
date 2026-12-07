using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

/// <summary>
/// Read-only security and privacy inspection. Implementations must not change Defender,
/// firewall, or update configuration.
/// </summary>
public interface ISecurityAudit
{
    Task<SecurityReport> AuditAsync(CancellationToken cancellationToken = default);

    IReadOnlyList<PrivacyCheck> GetPrivacyChecks();
}
