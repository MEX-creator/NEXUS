using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface IProcessService
{
    Task<IReadOnlyList<ProcessSnapshot>> GetProcessesAsync(CancellationToken cancellationToken = default);

    /// <summary>Requests a graceful close, then reports whether the process ended.</summary>
    Task<bool> TerminateAsync(int processId, CancellationToken cancellationToken = default);
}
