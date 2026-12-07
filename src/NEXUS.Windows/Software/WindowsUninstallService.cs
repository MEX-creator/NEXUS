using System.Diagnostics;
using Microsoft.Win32;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Windows.Software;

/// <summary>
/// Launches the application's own uninstaller and, once the registration is gone, reports
/// evidence-backed remnants. NEXUS never guesses that a folder belongs to an application just
/// because the name looks similar.
/// </summary>
public sealed class WindowsUninstallService : IUninstallService
{
    private readonly IAppLogger _logger;
    private readonly IHistoryStore _history;

    public WindowsUninstallService(IAppLogger logger, IHistoryStore history)
    {
        _logger = logger;
        _history = history;
    }

    public async Task<UninstallLaunchResult> LaunchUninstallAsync(InstalledProgram program, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);

        try
        {
            var (executable, arguments, method) = ResolveCommand(program);
            if (string.IsNullOrWhiteSpace(executable))
            {
                return new UninstallLaunchResult(false, null,
                    "This entry has no uninstall command. Use Windows Settings › Apps if the publisher did not register one.");
            }

            var normalized = CommandLine.NormalizePath(executable);
            if (!File.Exists(normalized))
            {
                return new UninstallLaunchResult(false, method,
                    $"The registered uninstaller could not be found at '{normalized}'. The application may already be partially removed.");
            }

            var startInfo = new ProcessStartInfo(normalized)
            {
                UseShellExecute = true,
                Arguments = arguments
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new UninstallLaunchResult(false, method, "Windows did not start the uninstaller.");
            }

            _logger.Info("Uninstall", $"Launched uninstaller for '{program.Name}' via {method}: {normalized} {arguments}");
            await _history.RecordOperationAsync(
                "Uninstall",
                "Launch uninstaller",
                $"{program.Name} — {normalized} {arguments}",
                OperationOutcome.Success,
                cancellationToken).ConfigureAwait(false);

            return new UninstallLaunchResult(true, method, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.Error("Uninstall", $"Failed to launch uninstaller for '{program.Name}'.", ex);
            await _history.RecordOperationAsync(
                "Uninstall",
                "Launch uninstaller",
                $"{program.Name} — {ex.Message}",
                OperationOutcome.Failed,
                cancellationToken).ConfigureAwait(false);
            return new UninstallLaunchResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// Chooses the most reliable registered command. MSI products without a usable command fall
    /// back to <c>msiexec /x</c> with the recorded product code.
    /// </summary>
    private static (string? Executable, string Arguments, string Method) ResolveCommand(InstalledProgram program)
    {
        if (!string.IsNullOrWhiteSpace(program.UninstallCommand))
        {
            var parsed = CommandLine.Parse(program.UninstallCommand);

            // MsiExec /I{GUID} opens the maintenance dialog; /X performs the removal.
            if (program.IsMsi &&
                Path.GetFileName(parsed.Executable).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                parsed.Arguments.Contains("/I", StringComparison.OrdinalIgnoreCase))
            {
                var arguments = parsed.Arguments.Replace("/I", "/X", StringComparison.OrdinalIgnoreCase);
                return (parsed.Executable, arguments, "MSI (converted /I to /X)");
            }

            return (parsed.Executable, parsed.Arguments, "Registered uninstall command");
        }

        if (program.IsMsi && !string.IsNullOrWhiteSpace(program.ProductCode))
        {
            return (Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/x {program.ProductCode} /qb", "MSI product code");
        }

        return (null, string.Empty, "Unavailable");
    }

    public Task<IReadOnlyList<LeftoverItem>> FindLeftoversAsync(InstalledProgram program, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);

        return Task.Run<IReadOnlyList<LeftoverItem>>(() =>
        {
            var leftovers = new List<LeftoverItem>();

            // While the product is still registered, Windows considers it installed and there is
            // nothing to clean up. Only remnants after removal are reported.
            if (IsStillRegistered(program))
            {
                return leftovers;
            }

            if (!string.IsNullOrWhiteSpace(program.InstallLocation))
            {
                var directory = CommandLine.NormalizePath(program.InstallLocation);
                if (Directory.Exists(directory))
                {
                    var measure = FileSystemUtil.Measure(directory, maxFiles: 20_000, budget: TimeSpan.FromSeconds(2));
                    leftovers.Add(new LeftoverItem(
                        LeftoverKind.Folder,
                        directory,
                        measure.Bytes,
                        true,
                        "Folder recorded as this application's install location in its uninstall entry.",
                        LeftoverConfidence.High));
                }
            }

            if (leftovers.Count == 0)
            {
                _logger.Info("Uninstall", $"No evidence-backed leftovers found for '{program.Name}'.");
            }

            return leftovers;
        }, cancellationToken);
    }

    private static bool IsStillRegistered(InstalledProgram program)
    {
        if (string.IsNullOrWhiteSpace(program.RegistryKeyPath))
        {
            return false;
        }

        try
        {
            // Format: HKEY_LOCAL_MACHINE\SOFTWARE\...\Uninstall\<key>
            const string hklm = @"HKEY_LOCAL_MACHINE\";
            const string hkcu = @"HKEY_CURRENT_USER\";
            RegistryHive hive;
            string subKey;
            if (program.RegistryKeyPath.StartsWith(hklm, StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.LocalMachine;
                subKey = program.RegistryKeyPath[hklm.Length..];
            }
            else if (program.RegistryKeyPath.StartsWith(hkcu, StringComparison.OrdinalIgnoreCase))
            {
                hive = RegistryHive.CurrentUser;
                subKey = program.RegistryKeyPath[hkcu.Length..];
            }
            else
            {
                return false;
            }

            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(subKey, writable: false);
            if (key is not null)
            {
                return true;
            }

            using var baseKey32 = RegistryKey.OpenBaseKey(hive, RegistryView.Registry32);
            using var key32 = baseKey32.OpenSubKey(subKey, writable: false);
            return key32 is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }
}
