using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed record CoreRow(int Index, double Percent, string ValueText);

public sealed record VolumeRow(string Root, string Label, string FileSystem, string UsedText, string FreeText, double UsedPercent);

public sealed record DiskRow(string Model, string MediaType, string BusType, string Health, string SizeText)
{
    /// <summary>Never colour a disk as healthy unless Windows reports no problem.</summary>
    public string Severity => string.Equals(Health, "OK", StringComparison.OrdinalIgnoreCase) ? "Ok" : "Attention";
}

public sealed record GpuRow(string Name, string UsageText, string Source);

/// <summary>
/// Full hardware view. Values come from performance counters, memory APIs, WMI and DriveInfo;
/// sensors Windows does not expose without elevation are reported as unavailable rather than
/// estimated.
/// </summary>
public sealed partial class HardwareViewModel : ViewModelBase
{
    private readonly IHardwareMonitor _hardware;
    private readonly TelemetryService _telemetry;
    private readonly UiDispatcher _ui;

    [ObservableProperty] private string _machineName = "—";
    [ObservableProperty] private string _osText = "—";
    [ObservableProperty] private string _cpuName = "—";
    [ObservableProperty] private string _coreCountText = "—";
    [ObservableProperty] private string _ramText = "—";
    [ObservableProperty] private string _uptimeText = "—";
    [ObservableProperty] private double _cpuPercent;
    [ObservableProperty] private string _cpuValueText = "—";
    [ObservableProperty] private double _memoryPercent;
    [ObservableProperty] private string _memoryValueText = "—";
    [ObservableProperty] private bool _hasGpus;
    [ObservableProperty] private string _temperatureNote =
        "CPU and GPU temperatures require a kernel-level sensor driver. NEXUS does not install drivers silently, so temperatures are not shown.";

    public ObservableCollection<CoreRow> Cores { get; } = [];

    public ObservableCollection<GpuRow> Gpus { get; } = [];

    public ObservableCollection<VolumeRow> Volumes { get; } = [];

    public ObservableCollection<DiskRow> Disks { get; } = [];

    public ObservableCollection<AdapterRow> Adapters { get; } = [];

    public HardwareViewModel(IHardwareMonitor hardware, TelemetryService telemetry, UiDispatcher ui)
    {
        _hardware = hardware;
        _telemetry = telemetry;
        _ui = ui;

        _telemetry.SnapshotUpdated += OnSnapshotUpdated;
        Apply(_telemetry.Latest);
    }

    private void OnSnapshotUpdated(object? sender, SystemSnapshot snapshot) => _ui.Post(() => Apply(snapshot));

    private void Apply(SystemSnapshot snapshot)
    {
        if (snapshot.CapturedAt == DateTimeOffset.MinValue)
        {
            return;
        }

        MachineName = snapshot.Identity.MachineName;
        OsText = $"{snapshot.Identity.OsDescription} (build {snapshot.Identity.OsBuild})";
        CpuName = snapshot.Identity.CpuName;
        CoreCountText = $"{snapshot.Identity.PhysicalCores} cores · {snapshot.Identity.LogicalProcessors} threads";
        RamText = Display.Bytes(snapshot.Identity.TotalRamBytes);
        UptimeText = Display.Duration(snapshot.Identity.Uptime);

        CpuPercent = snapshot.Cpu.TotalPercent;
        CpuValueText = Display.Percent(snapshot.Cpu.TotalPercent);
        MemoryPercent = snapshot.Memory.UsedPercent;
        MemoryValueText = $"{Display.Bytes(snapshot.Memory.UsedBytes)} of {Display.Bytes(snapshot.Memory.TotalBytes)}";

        Cores.Clear();
        for (var i = 0; i < snapshot.Cpu.PerCorePercent.Count; i++)
        {
            var value = snapshot.Cpu.PerCorePercent[i];
            Cores.Add(new CoreRow(i, value, Display.Percent(value)));
        }

        Gpus.Clear();
        HasGpus = snapshot.Gpus.Count > 0;
        foreach (var gpu in snapshot.Gpus)
        {
            Gpus.Add(new GpuRow(
                gpu.Name,
                gpu.UsagePercent is null ? "Usage unavailable" : Display.Percent(gpu.UsagePercent),
                gpu.Source));
        }

        Volumes.Clear();
        foreach (var volume in snapshot.Volumes.Where(v => v.IsReady))
        {
            Volumes.Add(new VolumeRow(
                volume.Root,
                string.IsNullOrWhiteSpace(volume.Label) ? "Local disk" : volume.Label,
                volume.FileSystem,
                $"{Display.Bytes(volume.UsedBytes)} used",
                $"{Display.Bytes(volume.FreeBytes)} free",
                volume.UsedPercent));
        }

        Disks.Clear();
        foreach (var disk in snapshot.PhysicalDisks)
        {
            Disks.Add(new DiskRow(disk.Model, disk.MediaType, disk.BusType, disk.HealthStatus, Display.Bytes(disk.SizeBytes)));
        }

        Adapters.Clear();
        foreach (var adapter in snapshot.Adapters.Where(a => !a.IsLoopback))
        {
            Adapters.Add(new AdapterRow(
                adapter.Name,
                adapter.Type,
                adapter.Status,
                Display.BitsPerSecond(adapter.SpeedBps),
                adapter.Ipv4Addresses.FirstOrDefault() ?? "No IPv4 address"));
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await RunAsync("Reading hardware sensors…", async () =>
        {
            var snapshot = await _hardware.CaptureAsync();
            Apply(snapshot);
            StatusMessage = $"Captured at {Display.Date(snapshot.CapturedAt)}.";
        });
    }
}
