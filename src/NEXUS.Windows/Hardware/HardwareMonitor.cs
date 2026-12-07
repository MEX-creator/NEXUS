using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Windows.Native;

namespace NEXUS.Windows.Hardware;

/// <summary>
/// Captures real hardware telemetry from documented Windows sources:
/// performance counters for CPU, GlobalMemoryStatusEx for memory, GPU Engine counters for GPU
/// load, DriveInfo plus WMI for storage, and NetworkInterface for adapters.
/// Unsupported sensors return null instead of an invented value.
/// </summary>
public sealed class HardwareMonitor : IHardwareMonitor, IDisposable
{
    private const string CimV2 = @"root\CIMv2";

    private readonly IAppLogger _logger;
    private readonly object _identityGate = new();
    private readonly GpuUsageReader _gpuUsage;
    private readonly List<PerformanceCounter> _coreCounters = [];
    private PerformanceCounter? _totalCpuCounter;
    private IReadOnlyList<string> _gpuNames = [];
    private IReadOnlyList<PhysicalDiskInfo> _physicalDisks = [];
    private SystemIdentity? _identity;
    private DateTimeOffset _staticRefreshAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public HardwareMonitor(IAppLogger logger)
    {
        _logger = logger;
        _gpuUsage = new GpuUsageReader("GPU Engine", logger);
        PrimeCpuCounters();
    }

    public SystemIdentity Identity
    {
        get
        {
            lock (_identityGate)
            {
                return _identity ??= ResolveIdentity();
            }
        }
    }

    public async Task<SystemSnapshot> CaptureAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // WMI and counter reads block; keep them off the caller's thread.
        return await Task.Run(() => CaptureCore(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private SystemSnapshot CaptureCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var identity = Identity;

        if (DateTimeOffset.UtcNow - _staticRefreshAt > TimeSpan.FromSeconds(30))
        {
            RefreshStaticData();
            _staticRefreshAt = DateTimeOffset.UtcNow;
        }

        var cpu = ReadCpu();
        var memory = ReadMemory();
        var gpus = ReadGpus();
        var volumes = ReadVolumes();
        var adapters = ReadAdapters();

        return new SystemSnapshot(
            identity,
            cpu,
            memory,
            gpus,
            volumes,
            _physicalDisks,
            adapters,
            DateTimeOffset.UtcNow);
    }

    // --- CPU -------------------------------------------------------------

    private void PrimeCpuCounters()
    {
        try
        {
            _totalCpuCounter = new PerformanceCounter("Processor Information", "% Processor Time", "_Total", readOnly: true);
            _totalCpuCounter.NextValue();

            if (PerformanceCounterCategory.Exists("Processor Information"))
            {
                var category = new PerformanceCounterCategory("Processor Information");
                foreach (var instance in category.GetInstanceNames())
                {
                    // Per-core instances are named "<group>,<index>"; "_Total" and group totals are excluded.
                    if (instance.Length < 3 || !char.IsAsciiDigit(instance[0]) || !instance.Contains(','))
                    {
                        continue;
                    }

                    var counter = new PerformanceCounter("Processor Information", "% Processor Time", instance, readOnly: true);
                    counter.NextValue();
                    _coreCounters.Add(counter);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _logger.Warning("Hardware", $"CPU performance counters unavailable, falling back to WMI: {ex.Message}");
            _totalCpuCounter?.Dispose();
            _totalCpuCounter = null;
        }
    }

    private CpuSample ReadCpu()
    {
        if (_totalCpuCounter is not null)
        {
            try
            {
                var total = _totalCpuCounter.NextValue();
                var perCore = new List<double>(_coreCounters.Count);
                foreach (var counter in _coreCounters)
                {
                    perCore.Add(Math.Clamp(counter.NextValue(), 0, 100));
                }

                return new CpuSample(Math.Clamp(total, 0, 100), perCore, null);
            }
            catch (InvalidOperationException)
            {
                // Fall through to WMI.
            }
        }

        return ReadCpuFromWmi();
    }

    private CpuSample ReadCpuFromWmi()
    {
        var objects = Wmi.Query(CimV2, "SELECT Name, PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor", logger: _logger);
        try
        {
            double total = 0;
            var perCore = new List<double>();
            foreach (var item in objects)
            {
                var name = item.Text("Name");
                var percent = item.Number("PercentProcessorTime");
                if (name is null || percent is null)
                {
                    continue;
                }

                if (name == "_Total")
                {
                    total = percent.Value;
                }
                else if (int.TryParse(name, out _))
                {
                    perCore.Add(percent.Value);
                }
            }

            return new CpuSample(total, perCore, null);
        }
        finally
        {
            foreach (var item in objects)
            {
                item.Dispose();
            }
        }
    }

    // --- Memory ----------------------------------------------------------

    private MemorySample ReadMemory()
    {
        var status = NativeMethods.MemoryStatusEx.Create();
        if (!NativeMethods.GlobalMemoryStatusEx(ref status))
        {
            return MemorySample.Empty;
        }

        ulong committed = 0;
        ulong cache = 0;
        var performance = new NativeMethods.PerformanceInformation { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.PerformanceInformation>() };
        if (NativeMethods.GetPerformanceInfo(ref performance, performance.Size))
        {
            var pageSize = (ulong)performance.PageSize.ToInt64();
            committed = (ulong)performance.CommitTotal.ToInt64() * pageSize;
            cache = (ulong)performance.SystemCache.ToInt64() * pageSize;
        }

        return new MemorySample(status.TotalPhys, status.AvailPhys, committed, cache);
    }

    // --- GPU -------------------------------------------------------------

    private IReadOnlyList<GpuSample> ReadGpus()
    {
        if (_gpuNames.Count == 0)
        {
            return [];
        }

        var usage = _gpuUsage.Read();
        var results = new List<GpuSample>(_gpuNames.Count);
        for (var index = 0; index < _gpuNames.Count; index++)
        {
            // Windows exposes one aggregate 3D utilisation figure, not per-adapter on every system.
            // Reporting it against every adapter would present one number as if it were measured
            // per GPU, so only the primary adapter carries it and the rest say why they do not.
            var isPrimary = index == 0;
            results.Add(new GpuSample(
                _gpuNames[index],
                isPrimary ? usage : null,
                null,
                null,
                usage is null
                    ? "GPU Engine counters unavailable"
                    : isPrimary
                        ? "Windows GPU Engine counters (aggregate 3D utilisation across adapters)"
                        : "Windows does not expose per-adapter utilisation for this GPU; no value is shown rather than an estimate."));
        }

        return results;
    }

    // --- Storage ---------------------------------------------------------

    private IReadOnlyList<DiskVolumeInfo> ReadVolumes()
    {
        var volumes = new List<DiskVolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network))
                {
                    continue;
                }

                if (!drive.IsReady)
                {
                    volumes.Add(new DiskVolumeInfo(drive.Name, string.Empty, string.Empty, 0, 0, false));
                    continue;
                }

                volumes.Add(new DiskVolumeInfo(
                    drive.Name,
                    drive.VolumeLabel,
                    drive.DriveFormat,
                    drive.TotalSize,
                    drive.TotalFreeSpace,
                    true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.Warning("Hardware", $"Could not read volume {drive.Name}: {ex.Message}");
            }
        }

        return volumes;
    }

    private void RefreshStaticData()
    {
        var gpus = Wmi.Query(CimV2, "SELECT Name FROM Win32_VideoController", logger: _logger);
        try
        {
            var names = gpus
                .Select(g => g.Text("Name"))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count > 0)
            {
                _gpuNames = names;
            }
        }
        finally
        {
            DisposeAll(gpus);
        }

        var disks = Wmi.Query(CimV2, "SELECT Model, MediaType, InterfaceType, Status, Size, SerialNumber FROM Win32_DiskDrive", logger: _logger);
        try
        {
            var list = new List<PhysicalDiskInfo>();
            foreach (var disk in disks)
            {
                var model = disk.Text("Model");
                if (string.IsNullOrWhiteSpace(model))
                {
                    continue;
                }

                list.Add(new PhysicalDiskInfo(
                    model!,
                    disk.Text("MediaType") ?? "Unknown",
                    disk.Text("InterfaceType") ?? "Unknown",
                    disk.Text("Status") ?? "Unknown",
                    (long)(disk.Number("Size") ?? 0),
                    disk.Text("SerialNumber")));
            }

            _physicalDisks = list;
        }
        finally
        {
            DisposeAll(disks);
        }
    }

    // --- Network adapters ------------------------------------------------

    private IReadOnlyList<NetworkAdapterSnapshot> ReadAdapters()
    {
        var adapters = new List<NetworkAdapterSnapshot>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var properties = nic.GetIPProperties();
            var ipv4 = properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString())
                .ToList();
            var ipv6 = properties.UnicastAddresses
                .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString())
                .ToList();

            var stats = nic.GetIPStatistics();
            adapters.Add(new NetworkAdapterSnapshot(
                nic.Id,
                nic.Name,
                nic.Description,
                nic.NetworkInterfaceType.ToString(),
                nic.OperationalStatus.ToString(),
                nic.Speed,
                ipv4,
                ipv6,
                stats.BytesSent,
                stats.BytesReceived,
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback));
        }

        return adapters;
    }

    // --- Identity --------------------------------------------------------

    private SystemIdentity ResolveIdentity()
    {
        string cpuName = "Unknown CPU";
        int cores = 0;
        int logical = Environment.ProcessorCount;

        var processors = Wmi.Query(CimV2, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor", logger: _logger);
        try
        {
            var first = processors.FirstOrDefault();
            if (first is not null)
            {
                cpuName = first.Text("Name")?.Trim() ?? cpuName;
                cores = first.Int("NumberOfCores") ?? 0;
                logical = first.Int("NumberOfLogicalProcessors") ?? logical;
            }
        }
        finally
        {
            DisposeAll(processors);
        }

        string caption = "Windows";
        string build = "unknown";
        ulong totalRam = 0;
        var os = Wmi.Query(CimV2, "SELECT Caption, BuildNumber, TotalVisibleMemorySize FROM Win32_OperatingSystem", logger: _logger);
        try
        {
            var first = os.FirstOrDefault();
            if (first is not null)
            {
                caption = first.Text("Caption")?.Trim() ?? caption;
                build = first.Text("BuildNumber") ?? build;
                // TotalVisibleMemorySize is reported in kilobytes.
                totalRam = (first.Number("TotalVisibleMemorySize") ?? 0) * 1024;
            }
        }
        finally
        {
            DisposeAll(os);
        }

        if (totalRam == 0)
        {
            var status = NativeMethods.MemoryStatusEx.Create();
            totalRam = NativeMethods.GlobalMemoryStatusEx(ref status) ? status.TotalPhys : 0;
        }

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return new SystemIdentity(
            Environment.MachineName,
            caption,
            build,
            cpuName,
            logical,
            cores,
            totalRam,
            uptime);
    }

    private static void DisposeAll(IEnumerable<ManagementObject> objects)
    {
        foreach (var item in objects)
        {
            item.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _totalCpuCounter?.Dispose();
        foreach (var counter in _coreCounters)
        {
            counter.Dispose();
        }

        _coreCounters.Clear();
        _gpuUsage.Dispose();
    }
}
