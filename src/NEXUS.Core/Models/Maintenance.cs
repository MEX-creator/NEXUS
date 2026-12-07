namespace NEXUS.Core.Models;

public enum CleanupRisk
{
    Low,
    Medium,
    High
}

public sealed record CleanupCategory(string Id, string Name, string Description, CleanupRisk Risk);

/// <summary>
/// One concrete removable location. <paramref name="BlockedReason"/> is set when the item
/// must not be removed (in use, protected path, or elevation required).
/// </summary>
public sealed record CleanupItem(
    string Id,
    string CategoryId,
    string Path,
    string DisplayName,
    long SizeBytes,
    int FileCount,
    bool IsInUse,
    bool RequiresElevation,
    string? BlockedReason)
{
    public bool CanDelete => BlockedReason is null && !IsInUse && !RequiresElevation;
}

public sealed record CleanupScanResult(
    IReadOnlyList<CleanupItem> Items,
    IReadOnlyList<string> SkippedLocations,
    TimeSpan Duration)
{
    public long TotalBytes => Items.Sum(i => i.SizeBytes);

    public long RemovableBytes => Items.Where(i => i.CanDelete).Sum(i => i.SizeBytes);

    public int RemovableCount => Items.Count(i => i.CanDelete);
}

public sealed record CleanupOutcome(
    int DeletedItems,
    long ReclaimedBytes,
    IReadOnlyList<string> Failures)
{
    public bool Succeeded => Failures.Count == 0;
}

public enum StartupSource
{
    RegistryUserRun,
    RegistryMachineRun,
    StartupFolderUser,
    StartupFolderMachine
}

public sealed record StartupEntry(
    string Id,
    StartupSource Source,
    string Name,
    string Command,
    string? Publisher,
    string Location,
    bool IsEnabled,
    bool RequiresElevation,
    string? BackupId)
{
    public bool CanToggle => !RequiresElevation;
}

public sealed record ProcessSnapshot(
    int ProcessId,
    string Name,
    string? ExecutablePath,
    long WorkingSetBytes,
    string? MainWindowTitle,
    bool IsProtected,
    bool IsOwnProcess)
{
    public bool CanTerminate => !IsProtected && !IsOwnProcess;
}

public enum OperationOutcome
{
    Success,
    Failed,
    Skipped,
    Cancelled
}

public sealed record OperationLogEntry(
    long Id,
    DateTimeOffset Timestamp,
    string Area,
    string Action,
    string Detail,
    OperationOutcome Outcome);

/// <summary>
/// A reversible change made to the system, kept so it can be inspected or undone later.
/// </summary>
public sealed record OperationJournalEntry(
    long Id,
    DateTimeOffset Timestamp,
    string Area,
    string Action,
    string Target,
    string? BackupPayload,
    string? UndoHint);
