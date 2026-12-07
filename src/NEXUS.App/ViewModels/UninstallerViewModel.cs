using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed record ProgramRow(
    string Name,
    string Version,
    string Publisher,
    string Size,
    string Scope,
    InstalledProgram Program)
{
    public string InstalledText => Program.InstallDate is null ? "Unknown date" : Display.Date(Program.InstallDate);
}

/// <summary>
/// Application inventory and uninstall launcher. Removal is delegated to the application's own
/// uninstaller so Windows and the vendor remain in control of the process.
/// </summary>
public sealed partial class UninstallerViewModel : ViewModelBase
{
    private readonly ISoftwareInventory _inventory;
    private readonly IUninstallService _uninstall;
    private readonly DialogService _dialogs;
    private readonly IHistoryStore _history;
    private List<InstalledProgram> _all = [];
    private bool _loaded;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _inventorySummary = "Inventory not loaded";
    [ObservableProperty] private ProgramRow? _selectedProgram;
    [ObservableProperty] private string _detailText = "Select an application to see its details.";
    [ObservableProperty] private string _leftoverSummary = "Leftover scanning runs after an application is removed.";

    public ObservableCollection<ProgramRow> Programs { get; } = [];

    public ObservableCollection<LeftoverItem> Leftovers { get; } = [];

    public UninstallerViewModel(
        ISoftwareInventory inventory,
        IUninstallService uninstall,
        DialogService dialogs,
        IHistoryStore history)
    {
        _inventory = inventory;
        _uninstall = uninstall;
        _dialogs = dialogs;
        _history = history;
    }

    public async Task InitializeAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await RefreshAsync();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedProgramChanged(ProgramRow? value)
    {
        if (value is null)
        {
            DetailText = "Select an application to see its details.";
            return;
        }

        var program = value.Program;
        DetailText =
            $"Version: {program.Version ?? "unknown"}\n" +
            $"Publisher: {program.Publisher ?? "unknown"}\n" +
            $"Installed: {Display.Date(program.InstallDate)}\n" +
            $"Architecture: {program.Architecture} · scope: {program.Scope}\n" +
            $"Install location: {program.InstallLocation ?? "not recorded"}\n" +
            $"Uninstall method: {(program.IsMsi ? "Windows Installer" : program.HasUninstaller ? "Registered command" : "None registered")}";
    }

    private void ApplyFilter()
    {
        Programs.Clear();
        var filtered = _all.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var term = SearchText.Trim();
            filtered = filtered.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (p.Publisher ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var program in filtered)
        {
            Programs.Add(new ProgramRow(
                program.Name,
                program.Version ?? "—",
                program.Publisher ?? "Unknown publisher",
                program.EstimatedSizeBytes is null ? "—" : Display.Bytes(program.EstimatedSizeBytes.Value),
                program.Scope == InstallScope.Machine ? "All users" : "This user",
                program));
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await RunAsync("Reading installed applications…", async () =>
        {
            _all = (await _inventory.GetInstalledAsync()).ToList();
            ApplyFilter();
            InventorySummary = $"{_all.Count} applications registered ({_all.Count(p => p.Scope == InstallScope.Machine)} machine-wide)";
        });
    }

    [RelayCommand]
    private async Task UninstallAsync()
    {
        if (SelectedProgram is null)
        {
            ErrorMessage = "Select an application first.";
            return;
        }

        var program = SelectedProgram.Program;
        if (!program.HasUninstaller && !program.IsMsi)
        {
            ErrorMessage = "This entry has no registered uninstaller. Use Windows Settings › Apps to remove it.";
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            $"Uninstall {program.Name}?",
            "The application's own uninstaller will open. NEXUS does not delete application files itself — follow the vendor's prompts, then return here to scan for leftovers.",
            "Launch uninstaller");

        if (!confirmed)
        {
            return;
        }

        await RunAsync($"Starting the uninstaller for {program.Name}…", async () =>
        {
            var result = await _uninstall.LaunchUninstallAsync(program);
            StatusMessage = result.Started
                ? $"Uninstaller started ({result.Method}). Complete it, then use Scan for leftovers."
                : null;

            if (!result.Started)
            {
                ErrorMessage = result.Error;
            }
        });
    }

    [RelayCommand]
    private async Task ScanLeftoversAsync()
    {
        if (SelectedProgram is null)
        {
            ErrorMessage = "Select the application you removed.";
            return;
        }

        await RunAsync("Checking for evidence-backed leftovers…", async () =>
        {
            var program = SelectedProgram.Program;
            var leftovers = await _uninstall.FindLeftoversAsync(program);
            Leftovers.Clear();

            if (leftovers.Count == 0)
            {
                LeftoverSummary = $"{program.Name} is still registered as installed, or no verified remnant was found.";
                return;
            }

            foreach (var leftover in leftovers)
            {
                Leftovers.Add(leftover);
            }

            LeftoverSummary = $"{leftovers.Count} verified remnant(s) found. Review each path before removing anything.";
            await _history.RecordOperationAsync("Uninstall", "Leftover scan", $"{program.Name}: {leftovers.Count} items", OperationOutcome.Success);
        });
    }
}
