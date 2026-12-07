using Microsoft.Win32;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Windows.Software;

/// <summary>
/// Reads the Windows "Apps &amp; features" inventory from the three uninstall registry views
/// (machine 64-bit, machine 32-bit, per-user). Entries without a display name and Windows
/// servicing updates are excluded, matching what Windows itself shows.
/// </summary>
public sealed class SoftwareInventory : ISoftwareInventory
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly IAppLogger _logger;

    public SoftwareInventory(IAppLogger logger)
    {
        _logger = logger;
    }

    private sealed record View(RegistryHive Hive, RegistryView View32Or64, InstallScope Scope, ProgramArchitecture Architecture, string Prefix);

    private static readonly View[] Views =
    [
        new(RegistryHive.LocalMachine, RegistryView.Registry64, InstallScope.Machine, ProgramArchitecture.X64, "m64"),
        new(RegistryHive.LocalMachine, RegistryView.Registry32, InstallScope.Machine, ProgramArchitecture.X86, "m32"),
        new(RegistryHive.CurrentUser, RegistryView.Registry64, InstallScope.User, ProgramArchitecture.X64, "u64"),
        new(RegistryHive.CurrentUser, RegistryView.Registry32, InstallScope.User, ProgramArchitecture.X86, "u32")
    ];

    public Task<IReadOnlyList<InstalledProgram>> GetInstalledAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var programs = new List<InstalledProgram>();

            foreach (var view in Views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(view.Hive, view.View32Or64);
                    using var uninstallKey = baseKey.OpenSubKey(UninstallPath, writable: false);
                    if (uninstallKey is null)
                    {
                        continue;
                    }

                    foreach (var subKeyName in uninstallKey.GetSubKeyNames())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            using var entry = uninstallKey.OpenSubKey(subKeyName, writable: false);
                            var program = ReadEntry(entry, subKeyName, view);
                            if (program is not null)
                            {
                                programs.Add(program);
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                        {
                            _logger.Warning("Software", $"Unreadable uninstall key '{subKeyName}': {ex.Message}");
                        }
                    }
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    _logger.Warning("Software", $"Could not read uninstall view {view.Prefix}: {ex.Message}");
                }
            }

            // The same product can appear in more than one view; keep the 64-bit machine entry.
            return (IReadOnlyList<InstalledProgram>)programs
                .GroupBy(p => (p.Name.ToUpperInvariant(), (p.Version ?? string.Empty).ToUpperInvariant(), (p.Publisher ?? string.Empty).ToUpperInvariant()))
                .Select(g => g
                    .OrderBy(p => p.Scope == InstallScope.Machine ? 0 : 1)
                    .ThenBy(p => p.Architecture == ProgramArchitecture.X64 ? 0 : 1)
                    .First())
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    private static InstalledProgram? ReadEntry(RegistryKey? entry, string subKeyName, View view)
    {
        if (entry is null)
        {
            return null;
        }

        var displayName = (entry.GetValue("DisplayName") as string)?.Trim();
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        if (ReadInt(entry, "SystemComponent") == 1)
        {
            return null;
        }

        var releaseType = entry.GetValue("ReleaseType") as string;
        if (releaseType is not null &&
            (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) ||
             releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(entry.GetValue("ParentKeyName") as string))
        {
            return null;
        }

        var estimatedKb = ReadInt(entry, "EstimatedSize");
        var installDateRaw = entry.GetValue("InstallDate") as string;
        DateOnly? installDate = null;
        if (!string.IsNullOrWhiteSpace(installDateRaw) &&
            DateOnly.TryParseExact(installDateRaw.Trim(), "yyyyMMdd", out var parsedDate))
        {
            installDate = parsedDate;
        }

        var windowsInstaller = ReadInt(entry, "WindowsInstaller") == 1;
        var isProductCode = Guid.TryParse(subKeyName.Trim('{', '}'), out _);

        return new InstalledProgram(
            Id: $"{view.Prefix}:{subKeyName}",
            Name: displayName!,
            Version: (entry.GetValue("DisplayVersion") as string)?.Trim(),
            Publisher: (entry.GetValue("Publisher") as string)?.Trim(),
            InstallDate: installDate,
            EstimatedSizeBytes: estimatedKb is > 0 ? estimatedKb.Value * 1024L : null,
            Architecture: view.Architecture,
            Scope: view.Scope,
            InstallLocation: (entry.GetValue("InstallLocation") as string)?.Trim(),
            UninstallCommand: (entry.GetValue("UninstallString") as string)?.Trim(),
            QuietUninstallCommand: (entry.GetValue("QuietUninstallString") as string)?.Trim(),
            RegistryKeyPath: $@"HKEY_{view.Hive}\{UninstallPath}\{subKeyName}",
            ProductCode: windowsInstaller && isProductCode ? $"{{{subKeyName.Trim('{', '}')}}}" : null,
            IsMsi: windowsInstaller);
    }

    private static int? ReadInt(RegistryKey key, string name)
    {
        var value = key.GetValue(name);
        return value switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => null
        };
    }
}
