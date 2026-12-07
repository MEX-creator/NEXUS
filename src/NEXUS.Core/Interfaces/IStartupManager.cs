using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface IStartupManager
{
    Task<IReadOnlyList<StartupEntry>> GetEntriesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Disables or re-enables an entry. Disabling backs up the original value so it can be
    /// restored; nothing is destroyed.
    /// </summary>
    Task<StartupEntry> SetEnabledAsync(StartupEntry entry, bool enabled, CancellationToken cancellationToken = default);
}
