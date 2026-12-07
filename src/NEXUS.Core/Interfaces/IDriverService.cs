using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface IDriverService
{
    Task<DriverInventorySnapshot> GetInventoryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries Windows Update for driver-class updates without downloading or installing them.
    /// A failure is reported explicitly instead of being shown as "no updates available".
    /// </summary>
    Task<DriverUpdateScan> FindUpdatesAsync(CancellationToken cancellationToken = default);
}

public sealed record DriverUpdateScan(
    IReadOnlyList<DriverUpdateInfo> Updates,
    bool Succeeded,
    string? Error)
{
    public static DriverUpdateScan Failed(string error) => new([], false, error);
}
