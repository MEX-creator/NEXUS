using System.Management;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Windows.Native;

namespace NEXUS.Windows.Drivers;

/// <summary>
/// Inventories installed drivers through <c>Win32_PnPSignedDriver</c> and reports a device's
/// configuration status from <c>Win32_PnPEntity</c>. Updates come only from Windows Update.
/// </summary>
public sealed class DriverService : IDriverService
{
    private const string CimV2 = @"root\CIMv2";
    private readonly IAppLogger _logger;

    public DriverService(IAppLogger logger)
    {
        _logger = logger;
    }

    public Task<DriverInventorySnapshot> GetInventoryAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var deviceStatus = ReadDeviceStatus(cancellationToken);
            var drivers = new List<DriverInfo>();

            var objects = Wmi.Query(
                CimV2,
                "SELECT DeviceName, DeviceClass, Manufacturer, DriverProviderName, DriverVersion, DriverDate, HardwareID, InfName, DeviceID, IsSigned FROM Win32_PnPSignedDriver",
                TimeSpan.FromSeconds(20),
                _logger);

            try
            {
                foreach (var item in objects)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var deviceName = item.Text("DeviceName");
                    if (string.IsNullOrWhiteSpace(deviceName))
                    {
                        continue;
                    }

                    var deviceId = item.Text("DeviceID");
                    var status = deviceId is not null && deviceStatus.TryGetValue(deviceId, out var mapped) ? mapped : "Unknown";

                    drivers.Add(new DriverInfo(
                        deviceName!.Trim(),
                        item.Text("DeviceClass") ?? "Unknown",
                        item.Text("Manufacturer"),
                        item.Text("DriverProviderName"),
                        item.Text("DriverVersion"),
                        item.CimDate("DriverDate"),
                        item.Text("HardwareID"),
                        item.Text("InfName"),
                        deviceId,
                        status,
                        IsSigned: item.Bool("IsSigned") ?? false));
                }
            }
            finally
            {
                foreach (var item in objects)
                {
                    item.Dispose();
                }
            }

            var snapshot = new DriverInventorySnapshot(
                drivers
                    .GroupBy(d => d.IdentityKey, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .OrderBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                DateTimeOffset.UtcNow);

            _logger.Info("Drivers", $"Driver inventory: {snapshot.Drivers.Count} devices, {snapshot.ProblemCount} with a reported problem.");
            return snapshot;
        }, cancellationToken);
    }

    private Dictionary<string, string> ReadDeviceStatus(CancellationToken cancellationToken)
    {
        var statuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entities = Wmi.Query(
            CimV2,
            "SELECT DeviceID, ConfigManagerErrorCode, Status FROM Win32_PnPEntity",
            TimeSpan.FromSeconds(20),
            _logger);

        try
        {
            foreach (var entity in entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var deviceId = entity.Text("DeviceID");
                if (string.IsNullOrWhiteSpace(deviceId))
                {
                    continue;
                }

                var code = entity.Int("ConfigManagerErrorCode") ?? 0;
                statuses[deviceId!] = code switch
                {
                    0 => "OK",
                    22 => "Disabled",
                    28 => "Driver not installed",
                    _ => $"Device problem ({code})"
                };
            }
        }
        finally
        {
            foreach (var entity in entities)
            {
                entity.Dispose();
            }
        }

        return statuses;
    }

    public async Task<DriverUpdateScan> FindUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var scan = await WindowsUpdateSource.FindDriverUpdatesAsync(_logger, cancellationToken).ConfigureAwait(false);
        return scan;
    }
}
