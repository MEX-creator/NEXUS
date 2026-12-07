using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed partial class CleanupRow : ObservableObject
{
    public CleanupRow(CleanupItem item)
    {
        Item = item;
        IsSelected = item.CanDelete;
    }

    public CleanupItem Item { get; }

    [ObservableProperty] private bool _isSelected;

    public string Name => Item.DisplayName;
    public string Path => Item.Path;
    public string SizeText => Display.Bytes(Item.SizeBytes);
    public string Detail => Item.BlockedReason
        ?? (Item.IsInUse ? "In use" : $"{Item.FileCount} files");
    public bool IsBlocked => !Item.CanDelete;
    public string CategoryId => Item.CategoryId;
}

public sealed class StartupRow
{
    public StartupRow(StartupEntry entry) => Entry = entry;

    public StartupEntry Entry { get; }

    public string Name => Entry.Name;
    public string Command => Entry.Command;
    public string SourceText => Entry.Source switch
    {
        StartupSource.RegistryUserRun => "User run key",
        StartupSource.RegistryMachineRun => "Machine run key",
        StartupSource.StartupFolderUser => "Startup folder (user)",
        StartupSource.StartupFolderMachine => "Startup folder (all users)",
        _ => Entry.Source.ToString()
    };

    public string ToggleLabel => Entry.IsEnabled ? "Disable" : "Enable";
    public bool IsEnabled => Entry.IsEnabled;
    public string StateText => Entry.IsEnabled ? "Enabled" : "Disabled";
    public string Severity => Entry.IsEnabled ? "Ok" : "Unknown";
    public bool CanToggle => Entry.CanToggle;
}

/// <summary>
/// System maintenance: a preview-first cleanup of known cache locations, reversible startup
/// management, process visibility with explicit user action, and an operation history.
/// </summary>
public sealed partial class OptimizerViewModel : ViewModelBase
{
    private readonly ICleanupService _cleanup;
    private readonly IStartupManager _startup;
    private readonly IProcessService _processes;
    private readonly IRecycleBinService _recycleBin;
    private readonly IHistoryStore _history;
    private readonly DialogService _dialogs;
    private readonly IPrivilegeService _privileges;
    private readonly ISettingsStore _settings;
    private bool _loaded;

    [ObservableProperty] private string _cleanupSummary = "No scan has been run";
    [ObservableProperty] private string _recycleBinText = "—";
    [ObservableProperty] private string _startupSummary = "Not loaded";
    [ObservableProperty] private string _privilegeText = string.Empty;
    [ObservableProperty] private CleanupRow? _selectedCleanupItem;

    public ObservableCollection<CleanupRow> CleanupItems { get; } = [];

    public ObservableCollection<StartupRow> StartupEntries { get; } = [];

    public ObservableCollection<ProcessSnapshot> Processes { get; } = [];

    public ObservableCollection<OperationLogEntry> History { get; } = [];

    public OptimizerViewModel(
        ICleanupService cleanup,
        IStartupManager startup,
        IProcessService processes,
        IRecycleBinService recycleBin,
        IHistoryStore history,
        DialogService dialogs,
        IPrivilegeService privileges,
        ISettingsStore settings)
    {
        _cleanup = cleanup;
        _startup = startup;
        _processes = processes;
        _recycleBin = recycleBin;
        _history = history;
        _dialogs = dialogs;
        _privileges = privileges;
        _settings = settings;
        PrivilegeText = privileges.ElevationHint;
    }

    public async Task InitializeAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await RefreshSupportingDataAsync();
    }

    private async Task RefreshSupportingDataAsync()
    {
        await RunAsync("Reading startup entries and processes…", async () =>
        {
            var entries = await _startup.GetEntriesAsync();
            StartupEntries.Clear();
            foreach (var entry in entries)
            {
                StartupEntries.Add(new StartupRow(entry));
            }

            StartupSummary = entries.Count == 0
                ? "No startup entries found"
                : $"{entries.Count(e => e.IsEnabled)} of {entries.Count} enabled";

            var processes = await _processes.GetProcessesAsync();
            Processes.Clear();
            foreach (var process in processes.Where(p => !p.IsProtected).Take(30))
            {
                Processes.Add(process);
            }

            var recycle = await _recycleBin.GetInfoAsync();
            RecycleBinText = recycle.Available
                ? $"{recycle.ItemCount} items · {Display.Bytes(recycle.SizeBytes)}"
                : "Unavailable for this account";

            await RefreshHistoryAsync();
        });
    }

    private async Task RefreshHistoryAsync()
    {
        var entries = await _history.GetOperationsAsync(70);
        History.Clear();
        foreach (var entry in entries)
        {
            History.Add(entry);
        }
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        await RunAsync("Scanning cache and temporary locations…", async () =>
        {
            var includeElevated = _settings.Load().IncludeElevatedCleanup;
            var result = await _cleanup.ScanAsync(
                new Progress<ScanProgress>(p => StatusMessage = $"{p.Stage} ({p.Completed}/{p.Total})"),
                includeElevated);

            CleanupItems.Clear();
            foreach (var item in result.Items.OrderByDescending(i => i.SizeBytes))
            {
                CleanupItems.Add(new CleanupRow(item));
            }

            CleanupSummary = result.Items.Count == 0
                ? "Nothing to clean in the scanned locations"
                : $"{result.RemovableCount} removable items · {Display.Bytes(result.RemovableBytes)} recoverable · {result.Items.Count(i => !i.CanDelete)} skipped";

            StatusMessage = $"Scan finished in {Display.Duration(result.Duration)}.";
            await _history.RecordOperationAsync("Cleanup", "Scan", $"{result.Items.Count} items found", OperationOutcome.Success);
        });
    }

    [RelayCommand]
    private void SelectAllRemovable()
    {
        foreach (var row in CleanupItems.Where(r => !r.IsBlocked))
        {
            row.IsSelected = true;
        }
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var row in CleanupItems)
        {
            row.IsSelected = false;
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var selected = CleanupItems.Where(r => r.IsSelected && !r.IsBlocked).ToList();
        if (selected.Count == 0)
        {
            ErrorMessage = "Select at least one removable item.";
            return;
        }

        var total = selected.Sum(r => r.Item.SizeBytes);
        var confirmed = await _dialogs.ConfirmAsync(
            "Move selected items to the Recycle Bin?",
            $"{selected.Count} items ({Display.Bytes(total)}) will be removed. They are placed in the Recycle Bin so they can be restored.\n\n" +
            "Nothing outside the listed paths is touched.",
            "Move to Recycle Bin");

        if (!confirmed)
        {
            return;
        }

        await RunAsync("Removing selected items…", async () =>
        {
            var outcome = await _cleanup.RemoveAsync(selected.Select(r => r.Item).ToList());
            CleanupSummary = $"{outcome.DeletedItems} items removed · {Display.Bytes(outcome.ReclaimedBytes)} reclaimed";
            if (outcome.Failures.Count > 0)
            {
                ErrorMessage = $"{outcome.Failures.Count} items could not be removed. First: {outcome.Failures[0]}";
            }

            foreach (var row in selected)
            {
                CleanupItems.Remove(row);
            }

            await RefreshHistoryAsync();
        });
    }

    [RelayCommand]
    private async Task ToggleStartupAsync(StartupRow? row)
    {
        if (row is null || !row.CanToggle)
        {
            ErrorMessage = "This entry requires administrator rights to change.";
            return;
        }

        await RunAsync(row.IsEnabled ? "Disabling startup entry…" : "Restoring startup entry…", async () =>
        {
            await _startup.SetEnabledAsync(row.Entry, !row.IsEnabled);
            var entries = await _startup.GetEntriesAsync();
            StartupEntries.Clear();
            foreach (var entry in entries)
            {
                StartupEntries.Add(new StartupRow(entry));
            }

            StartupSummary = $"{entries.Count(e => e.IsEnabled)} of {entries.Count} enabled";
            await RefreshHistoryAsync();
        });
    }

    [RelayCommand]
    private async Task CloseProcessAsync(ProcessSnapshot? process)
    {
        if (process is null || !process.CanTerminate)
        {
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            $"Close {process.Name}?",
            $"PID {process.ProcessId} will be asked to close, then terminated if it does not respond. Unsaved work in that application may be lost.",
            "Close application");

        if (!confirmed)
        {
            return;
        }

        await RunAsync($"Closing {process.Name}…", async () =>
        {
            var closed = await _processes.TerminateAsync(process.ProcessId);
            StatusMessage = closed ? $"{process.Name} closed." : $"{process.Name} did not close.";
        });

        // Outside RunAsync: a nested call would return immediately because the page is still busy.
        await RefreshSupportingDataAsync();
    }

    [RelayCommand]
    private async Task EmptyRecycleBinAsync()
    {
        var info = await _recycleBin.GetInfoAsync();
        if (!info.Available || info.ItemCount == 0)
        {
            StatusMessage = "The Recycle Bin is already empty.";
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Empty the Recycle Bin?",
            $"{info.ItemCount} items ({Display.Bytes(info.SizeBytes)}) will be permanently deleted.",
            "Empty Recycle Bin");

        if (!confirmed)
        {
            return;
        }

        await RunAsync("Emptying the Recycle Bin…", async () =>
        {
            var success = await _recycleBin.EmptyAsync();
            StatusMessage = success ? "Recycle Bin emptied." : "The Recycle Bin could not be emptied.";
            RecycleBinText = success ? "0 items · 0 B" : RecycleBinText;
            await RefreshHistoryAsync();
        });
    }

    [RelayCommand]
    private async Task RefreshAsync() => await RefreshSupportingDataAsync();
}
