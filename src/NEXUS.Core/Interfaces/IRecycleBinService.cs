namespace NEXUS.Core.Interfaces;

public sealed record RecycleBinInfo(long ItemCount, long SizeBytes, bool Available);

public interface IRecycleBinService
{
    Task<RecycleBinInfo> GetInfoAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Empties the recycle bin for the current user only, after the caller has confirmed.
    /// </summary>
    Task<bool> EmptyAsync(CancellationToken cancellationToken = default);
}
