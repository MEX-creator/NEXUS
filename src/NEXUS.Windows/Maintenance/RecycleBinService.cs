using NEXUS.Core.Interfaces;
using NEXUS.Windows.Native;

namespace NEXUS.Windows.Maintenance;

/// <summary>
/// Reports and empties the current user's recycle bin. Size is read from the per-user
/// $Recycle.Bin folder, which the owning account can enumerate without elevation.
/// </summary>
public sealed class RecycleBinService : IRecycleBinService
{
    private readonly IAppLogger _logger;

    public RecycleBinService(IAppLogger logger)
    {
        _logger = logger;
    }

    public Task<RecycleBinInfo> GetInfoAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            try
            {
                var driveRoot = Path.GetPathRoot(Environment.SystemDirectory);
                if (driveRoot is null)
                {
                    return new RecycleBinInfo(0, 0, false);
                }

                var binRoot = Path.Combine(driveRoot, "$Recycle.Bin");
                if (!Directory.Exists(binRoot))
                {
                    return new RecycleBinInfo(0, 0, false);
                }

                // Each account has a SID-named folder; unreadable ones belong to other users.
                long bytes = 0;
                long items = 0;
                foreach (var accountDirectory in Directory.EnumerateDirectories(binRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(accountDirectory, "$R*", SearchOption.AllDirectories))
                        {
                            var info = new FileInfo(file);
                            bytes += info.Length;
                            items++;
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        // Other users' bins are not our business.
                    }
                }

                return new RecycleBinInfo(items, bytes, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning("RecycleBin", $"Could not read recycle bin: {ex.Message}");
                return new RecycleBinInfo(0, 0, false);
            }
        }, cancellationToken);
    }

    public Task<bool> EmptyAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            const uint flags = NativeMethods.SherbNoConfirmation | NativeMethods.SherbNoProgressUi | NativeMethods.SherbNoSound;
            var result = NativeMethods.SHEmptyRecycleBin(IntPtr.Zero, null, flags);
            if (result == 0)
            {
                _logger.Info("RecycleBin", "Recycle bin emptied by user request.");
                return true;
            }

            _logger.Warning("RecycleBin", $"Emptying the recycle bin failed with code 0x{result:X}.");
            return false;
        }, cancellationToken);
    }
}
