using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface ICleanupService
{
    IReadOnlyList<CleanupCategory> Categories { get; }

    /// <summary>
    /// Scans known locations and reports what could be removed. Never deletes.
    /// Locations that need administrator rights are only enumerated when
    /// <paramref name="includeElevatedLocations"/> is set, so a standard user does not see items
    /// that can never be removed with their token.
    /// </summary>
    Task<CleanupScanResult> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        bool includeElevatedLocations = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the given items using the Recycle Bin so the operation stays reversible.
    /// Items that are in use, protected, or require elevation are refused.
    /// </summary>
    Task<CleanupOutcome> RemoveAsync(IReadOnlyCollection<CleanupItem> items, CancellationToken cancellationToken = default);
}
