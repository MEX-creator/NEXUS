namespace NEXUS.Core.Models;

/// <summary>Static facts about the machine, resolved once per session.</summary>
public sealed record SystemIdentity(
    string MachineName,
    string OsDescription,
    string OsBuild,
    string CpuName,
    int LogicalProcessors,
    int PhysicalCores,
    ulong TotalRamBytes,
    TimeSpan Uptime)
{
    public static SystemIdentity Unknown { get; } = new(
        "unknown", "Windows", "0", "Unknown CPU", 0, 0, 0, TimeSpan.Zero);
}

/// <summary>A single CPU utilisation reading. Percent values are 0-100.</summary>
public sealed record CpuSample(double TotalPercent, IReadOnlyList<double> PerCorePercent, double? ClockMhz)
{
    public static CpuSample Empty { get; } = new(0, Array.Empty<double>(), null);
}

public sealed record MemorySample(ulong TotalBytes, ulong AvailableBytes, ulong CommittedBytes, ulong CacheBytes)
{
    public static MemorySample Empty { get; } = new(0, 0, 0, 0);

    public ulong UsedBytes => TotalBytes > AvailableBytes ? TotalBytes - AvailableBytes : 0;

    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;

    public double CommittedPercent => TotalBytes == 0 ? 0 : CommittedBytes * 100.0 / TotalBytes;
}

/// <summary>
/// GPU reading. <paramref name="Source"/> records how the value was obtained so the UI can
/// distinguish real counters from unavailable sensors.
/// </summary>
public sealed record GpuSample(
    string Name,
    double? UsagePercent,
    long? DedicatedMemoryUsedBytes,
    double? TemperatureCelsius,
    string Source)
{
    public bool HasTemperature => TemperatureCelsius is not null;
}

public sealed record DiskVolumeInfo(
    string Root,
    string Label,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    bool IsReady)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);

    public double UsedPercent => TotalBytes <= 0 ? 0 : UsedBytes * 100.0 / TotalBytes;
}

public sealed record PhysicalDiskInfo(
    string Model,
    string MediaType,
    string BusType,
    string HealthStatus,
    long SizeBytes,
    string? SerialNumber);

public sealed record NetworkAdapterSnapshot(
    string Id,
    string Name,
    string Description,
    string Type,
    string Status,
    long SpeedBps,
    IReadOnlyList<string> Ipv4Addresses,
    IReadOnlyList<string> Ipv6Addresses,
    long BytesSent,
    long BytesReceived,
    bool IsLoopback)
{
    public bool IsConnected =>
        Status.Equals("Up", StringComparison.OrdinalIgnoreCase) ||
        Status.Equals("Operational", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One coherent set of hardware readings captured at a point in time.</summary>
public sealed record SystemSnapshot(
    SystemIdentity Identity,
    CpuSample Cpu,
    MemorySample Memory,
    IReadOnlyList<GpuSample> Gpus,
    IReadOnlyList<DiskVolumeInfo> Volumes,
    IReadOnlyList<PhysicalDiskInfo> PhysicalDisks,
    IReadOnlyList<NetworkAdapterSnapshot> Adapters,
    DateTimeOffset CapturedAt)
{
    public static SystemSnapshot Empty { get; } = new(
        SystemIdentity.Unknown,
        CpuSample.Empty,
        MemorySample.Empty,
        Array.Empty<GpuSample>(),
        Array.Empty<DiskVolumeInfo>(),
        Array.Empty<PhysicalDiskInfo>(),
        Array.Empty<NetworkAdapterSnapshot>(),
        DateTimeOffset.MinValue);
}
