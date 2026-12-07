using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

/// <summary>
/// Captures live hardware telemetry. Implementations must never throw for an individual
/// unsupported sensor: unsupported values are reported as null with a source note.
/// </summary>
public interface IHardwareMonitor
{
    /// <summary>Cached static machine identity; resolves on first call.</summary>
    SystemIdentity Identity { get; }

    Task<SystemSnapshot> CaptureAsync(CancellationToken cancellationToken = default);
}
