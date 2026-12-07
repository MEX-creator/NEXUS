using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed record DriverRow(
    string Device,
    string DeviceClass,
    string Provider,
    string Version,
    string Date,
    string Status,
    string Severity);

/// <summary>
/// Driver inventory from Windows itself plus updates offered by Windows Update. NEXUS never
/// downloads drivers from third-party sites and never installs one silently.
/// </summary>
public sealed partial class DriversViewModel : ViewModelBase
{
    private readonly IDriverService _drivers;
    private readonly IPrivilegeService _privileges;
    private readonly IHistoryStore _history;
    private List<DriverInfo> _all = [];
    private bool _loaded;

    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private bool _problemsOnly;
    [ObservableProperty] private string _inventorySummary = "Inventory not loaded";
    [ObservableProperty] private string _updateStatus = "Windows Update has not been queried yet.";
    [ObservableProperty] private string _updateSeverity = "Unknown";
    [ObservableProperty] private string _selectedDriverDetail = "Select a device to see its identifiers.";
    [ObservableProperty] private DriverRow? _selectedDriver;

    /// <summary>True only after a successful scan that offered nothing, so the empty state is never shown before the first query.</summary>
    [ObservableProperty] private bool _showUpdatesEmptyState;

    public ObservableCollection<DriverRow> Drivers { get; } = [];

    public ObservableCollection<DriverUpdateInfo> Updates { get; } = [];

    public DriversViewModel(IDriverService drivers, IPrivilegeService privileges, IHistoryStore history)
    {
        _drivers = drivers;
        _privileges = privileges;
        _history = history;
    }

    public async Task InitializeAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await RefreshInventoryAsync();
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnProblemsOnlyChanged(bool value) => ApplyFilter();

    partial void OnSelectedDriverChanged(DriverRow? value) => SelectDriver(value);

    private void ApplyFilter()
    {
        Drivers.Clear();
        var filtered = _all.AsEnumerable();

        if (ProblemsOnly)
        {
            filtered = filtered.Where(d => !d.Status.Equals("OK", StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(FilterText))
        {
            var term = FilterText.Trim();
            filtered = filtered.Where(d =>
                d.DeviceName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceClass.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (d.Provider ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var driver in filtered)
        {
            Drivers.Add(new DriverRow(
                driver.DeviceName,
                driver.DeviceClass,
                driver.Provider ?? "Unknown provider",
                driver.DriverVersion ?? "—",
                Display.Date(driver.DriverDate),
                driver.Status,
                driver.Status.Equals("OK", StringComparison.OrdinalIgnoreCase) ? "Ok" : "Attention"));
        }
    }

    [RelayCommand]
    private async Task RefreshInventoryAsync()
    {
        await RunAsync("Reading the driver inventory from Windows…", async () =>
        {
            var snapshot = await _drivers.GetInventoryAsync();
            _all = snapshot.Drivers.ToList();
            ApplyFilter();

            InventorySummary =
                $"{snapshot.Drivers.Count} devices · {snapshot.SignedCount} signed drivers · {snapshot.ProblemCount} reporting a problem";
            StatusMessage = _privileges.IsElevated ? null : _privileges.ElevationHint;
        });
    }

    [RelayCommand]
    private async Task CheckUpdatesAsync()
    {
        await RunAsync("Querying Windows Update for driver updates…", async () =>
        {
            var scan = await _drivers.FindUpdatesAsync();
            Updates.Clear();
            foreach (var update in scan.Updates)
            {
                Updates.Add(update);
            }

            if (!scan.Succeeded)
            {
                UpdateStatus = scan.Error ?? "Windows Update could not be queried.";
                UpdateSeverity = "Attention";
                ShowUpdatesEmptyState = false;
            }
            else if (scan.Updates.Count == 0)
            {
                UpdateStatus = "No driver-class updates are offered by Windows Update for this PC.";
                UpdateSeverity = "Ok";
                ShowUpdatesEmptyState = true;
            }
            else
            {
                UpdateStatus = $"{scan.Updates.Count} driver update(s) are offered by Windows Update. Install them through Windows Update — NEXUS does not download or install drivers.";
                UpdateSeverity = "Recommendation";
                ShowUpdatesEmptyState = false;
            }

            await _history.RecordOperationAsync(
                "Drivers",
                "Windows Update driver scan",
                scan.Succeeded ? $"{scan.Updates.Count} updates offered" : scan.Error ?? "failed",
                scan.Succeeded ? OperationOutcome.Success : OperationOutcome.Failed);
        });
    }

    [RelayCommand]
    private void OpenWindowsUpdate() =>
        _ = DialogService.OpenExternalAsync("ms-settings:windowsupdate");

    public void SelectDriver(DriverRow? row)
    {
        if (row is null)
        {
            return;
        }

        var match = _all.FirstOrDefault(d => d.DeviceName == row.Device);
        if (match is null)
        {
            return;
        }

        SelectedDriverDetail =
            $"Hardware ID: {match.HardwareId ?? "not reported"}\n" +
            $"Device ID: {match.DeviceId ?? "not reported"}\n" +
            $"INF: {match.InfName ?? "not reported"}\n" +
            $"Signed: {(match.IsSigned ? "yes" : "no")}\n" +
            $"Status: {match.Status}";
    }
}
