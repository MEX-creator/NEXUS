namespace NEXUS.Core.Models;

public sealed record DriverInfo(
    string DeviceName,
    string DeviceClass,
    string? Manufacturer,
    string? Provider,
    string? DriverVersion,
    DateOnly? DriverDate,
    string? HardwareId,
    string? InfName,
    string? DeviceId,
    string Status,
    bool IsSigned)
{
    public string IdentityKey => DeviceId ?? HardwareId ?? DeviceName;
}

/// <summary>An update offered by Windows Update. NEXUS never downloads these automatically.</summary>
public sealed record DriverUpdateInfo(
    string Title,
    string? DriverVersion,
    string? Provider,
    string? DeviceClass,
    long? SizeBytes,
    bool IsDownloaded,
    string Source);

public sealed record DriverInventorySnapshot(
    IReadOnlyList<DriverInfo> Drivers,
    DateTimeOffset CapturedAt)
{
    public int SignedCount => Drivers.Count(d => d.IsSigned);

    public int ProblemCount => Drivers.Count(d =>
        !string.IsNullOrWhiteSpace(d.Status) &&
        !d.Status.Equals("OK", StringComparison.OrdinalIgnoreCase));
}
