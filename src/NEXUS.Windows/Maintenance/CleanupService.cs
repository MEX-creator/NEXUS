using System.Diagnostics;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Windows.Native;

namespace NEXUS.Windows.Maintenance;

/// <summary>
/// Scans a fixed, explicit list of cache and log locations. Nothing is discovered by guessing:
/// each location is a documented Windows or browser cache path, results are previewed before
/// removal, and removal goes through the Recycle Bin so it stays reversible.
/// </summary>
public sealed class CleanupService : ICleanupService
{
    private sealed record Location(
        string CategoryId,
        string DisplayName,
        string Path,
        CleanupRisk Risk,
        string? OwnerProcess,
        string? FilePattern = null)
    {
        public bool Exists => Directory.Exists(Path);
    }

    private static readonly CleanupCategory[] Catalog =
    [
        new("temp", "Temporary files", "Per-user temporary files left behind by applications and installers.", CleanupRisk.Low),
        new("crash", "Crash dumps and error reports", "Windows Error Reporting queues and application crash dumps.", CleanupRisk.Low),
        new("browser", "Browser caches", "Cached web content for installed Chromium browsers. Cookies and history are not touched.", CleanupRisk.Medium),
        new("thumbs", "Thumbnail cache", "Explorer thumbnail database files; Windows rebuilds them on demand.", CleanupRisk.Low),
        new("system", "Windows temporary files", "Windows and Windows Update working files. Requires administrator rights.", CleanupRisk.Medium)
    ];

    private readonly IAppLogger _logger;
    private readonly IHistoryStore _history;
    private readonly IPrivilegeService _privileges;
    private readonly CleanupPolicy _policy;
    private readonly IReadOnlyList<Location> _locations;

    public CleanupService(IAppLogger logger, IHistoryStore history, IPrivilegeService privileges)
    {
        _logger = logger;
        _history = history;
        _privileges = privileges;
        _policy = CleanupPolicy.CreateDefault();

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var locations = new List<Location>
        {
            new("temp", "User temporary files", Path.GetTempPath(), CleanupRisk.Low, null),
            new("crash", "Application crash dumps", Path.Combine(localAppData, "CrashDumps"), CleanupRisk.Low, null),
            new("crash", "Windows Error Reporting queue", Path.Combine(localAppData, @"Microsoft\Windows\WER\ReportQueue"), CleanupRisk.Low, null),
            new("crash", "Archived error reports", Path.Combine(localAppData, @"Microsoft\Windows\WER\ReportArchive"), CleanupRisk.Low, null),
            new("thumbs", "Explorer thumbnail cache", Path.Combine(localAppData, @"Microsoft\Windows\Explorer"), CleanupRisk.Low, "explorer", "thumbcache_*.db"),
            new("browser", "Google Chrome cache", Path.Combine(localAppData, @"Google\Chrome\User Data\Default\Cache"), CleanupRisk.Medium, "chrome"),
            new("browser", "Google Chrome GPU cache", Path.Combine(localAppData, @"Google\Chrome\User Data\Default\GPUCache"), CleanupRisk.Medium, "chrome"),
            new("browser", "Microsoft Edge cache", Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\Cache"), CleanupRisk.Medium, "msedge"),
            new("browser", "Microsoft Edge GPU cache", Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\GPUCache"), CleanupRisk.Medium, "msedge"),
            new("system", "Windows temporary files", Path.Combine(windows, "Temp"), CleanupRisk.Medium, null),
            new("system", "Windows Update download cache", Path.Combine(windows, @"SoftwareDistribution\Download"), CleanupRisk.Medium, null)
        };

        _locations = locations;
    }

    public IReadOnlyList<CleanupCategory> Categories => Catalog;

    public async Task<CleanupScanResult> ScanAsync(
        IProgress<ScanProgress>? progress = null,
        bool includeElevatedLocations = false,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            var started = Stopwatch.StartNew();
            var items = new List<CleanupItem>();
            var skipped = new List<string>();

            // Only one writability probe per distinct root keeps the scan cheap.
            var writable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var runningOwners = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            // "system" locations are the two that live under %WINDIR% and need an administrator
            // token. They are reported as deliberately skipped unless the user opted in.
            var candidates = _locations
                .Where(l => l.Exists && (includeElevatedLocations || l.CategoryId != "system"))
                .ToList();
            var total = candidates.Count;
            var completed = 0;

            foreach (var location in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new ScanProgress($"Scanning {location.DisplayName}", completed, total, location.Path));
                if (!writable.TryGetValue(location.Path, out var canWrite))
                {
                    canWrite = FileSystemUtil.CanWriteToDirectory(location.Path);
                    writable[location.Path] = canWrite;
                }

                var ownerRunning = false;
                if (location.OwnerProcess is not null &&
                    !runningOwners.TryGetValue(location.OwnerProcess, out ownerRunning))
                {
                    ownerRunning = IsProcessRunning(location.OwnerProcess);
                    runningOwners[location.OwnerProcess] = ownerRunning;
                }

                IEnumerable<string> entries;
                try
                {
                    entries = location.FilePattern is null
                        ? Directory.EnumerateFileSystemEntries(location.Path)
                        : Directory.EnumerateFiles(location.Path, location.FilePattern);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    skipped.Add($"{location.Path} — {ex.Message}");
                    completed++;
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }

                    var name = Path.GetFileName(entry);
                    if (string.IsNullOrEmpty(name) || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var measure = FileSystemUtil.Measure(entry);

                    string? blocked = _policy.Validate(entry, location.Path);
                    if (blocked is null && measure.Truncated)
                    {
                        blocked = "Too large to evaluate safely in one pass.";
                    }

                    if (blocked is null && (measure.Locked || ownerRunning))
                    {
                        blocked = ownerRunning
                            ? $"{location.OwnerProcess} is running and using this location."
                            : "A file is locked by a running process.";
                    }

                    if (blocked is null && !canWrite)
                    {
                        blocked = _privileges.IsElevated
                            ? "Write access was denied by the file system."
                            : "Requires administrator privileges.";
                    }

                    items.Add(new CleanupItem(
                        Id: $"{location.CategoryId}:{entry}",
                        CategoryId: location.CategoryId,
                        Path: entry,
                        DisplayName: name,
                        SizeBytes: measure.Bytes,
                        FileCount: measure.Files,
                        IsInUse: measure.Locked || ownerRunning,
                        RequiresElevation: !canWrite,
                        BlockedReason: blocked));
                }

                completed++;
            }

            progress?.Report(new ScanProgress("Scan complete", total, total, null));
            _logger.Info("Cleanup", $"Scan finished: {items.Count} items, {items.Sum(i => i.SizeBytes)} bytes in {started.ElapsedMilliseconds} ms.");
            if (!includeElevatedLocations)
            {
                skipped.AddRange(_locations
                    .Where(l => l.CategoryId == "system" && l.Exists)
                    .Select(l => $"{l.Path} — skipped (administrator locations are disabled in Settings)"));
            }

            return new CleanupScanResult(items, skipped, started.Elapsed);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CleanupOutcome> RemoveAsync(IReadOnlyCollection<CleanupItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var failures = new List<string>();
        var deleted = 0;
        long reclaimed = 0;

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var location = _locations.FirstOrDefault(l =>
                l.CategoryId == item.CategoryId &&
                (l.Path.Equals(Path.GetDirectoryName(item.Path), StringComparison.OrdinalIgnoreCase) ||
                 CleanupPolicy.IsUnder(item.Path, l.Path)));

            if (location is null)
            {
                failures.Add($"{item.Path}: no longer matches a known cleanup location.");
                continue;
            }

            var blocked = _policy.Validate(item.Path, location.Path);
            if (blocked is not null)
            {
                failures.Add($"{item.Path}: {blocked}");
                continue;
            }

            if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
            {
                continue;
            }

            if (Recycle(item.Path, out var error))
            {
                deleted++;
                reclaimed += item.SizeBytes;
                await _history.RecordOperationAsync(
                    "Cleanup",
                    "Delete to Recycle Bin",
                    $"{item.Path} ({item.SizeBytes} bytes)",
                    OperationOutcome.Success,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                failures.Add($"{item.Path}: {error}");
                await _history.RecordOperationAsync(
                    "Cleanup",
                    "Delete to Recycle Bin",
                    $"{item.Path} — {error}",
                    OperationOutcome.Failed,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        _logger.Info("Cleanup", $"Removed {deleted} items, reclaimed {reclaimed} bytes, {failures.Count} failures.");
        return new CleanupOutcome(deleted, reclaimed, failures);
    }

    /// <summary>Sends a path to the Recycle Bin instead of deleting it permanently.</summary>
    private bool Recycle(string path, out string? error)
    {
        error = null;
        try
        {
            var op = new NativeMethods.ShFileOpStruct
            {
                Func = NativeMethods.FoDelete,
                From = path + '\0',
                Flags = NativeMethods.FofAllowUndo |
                        NativeMethods.FofNoConfirmation |
                        NativeMethods.FofSilent |
                        NativeMethods.FofNoErrorUi
            };

            var result = NativeMethods.SHFileOperation(ref op);
            if (result == 0 && !op.AnyOperationsAborted)
            {
                return true;
            }

            error = result switch
            {
                0x78 => "Access denied.",
                0x7C => "The path is invalid.",
                0x20 => "The item is in use by another process.",
                _ when op.AnyOperationsAborted => "The operation was aborted.",
                _ => $"Shell delete failed (0x{result:X})."
            };
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool IsProcessRunning(string processName)
    {
        try
        {
            var processes = Process.GetProcessesByName(processName);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
