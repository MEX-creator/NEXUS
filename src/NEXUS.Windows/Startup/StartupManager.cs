using System.Diagnostics;
using Microsoft.Win32;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Infrastructure;
using NEXUS.Windows.Software;

namespace NEXUS.Windows.Startup;

/// <summary>
/// Reads and toggles startup entries from the two documented mechanisms: the Run registry keys
/// and the Startup folders. Disabling never destroys data — registry values are backed up to
/// the database and shortcuts are moved into a NEXUS-managed folder, and both can be restored.
/// </summary>
public sealed class StartupManager : IStartupManager
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    private readonly IProfileStore _profileStore;
    private readonly IHistoryStore _history;
    private readonly IAppLogger _logger;
    private readonly IPrivilegeService _privileges;
    private readonly string _disabledFolder;

    public StartupManager(
        IProfileStore profileStore,
        IHistoryStore history,
        IAppLogger logger,
        IPrivilegeService privileges,
        NexusPaths paths)
    {
        _profileStore = profileStore;
        _history = history;
        _logger = logger;
        _privileges = privileges;
        _disabledFolder = Path.Combine(paths.CacheDirectory, "startup-disabled");
        Directory.CreateDirectory(_disabledFolder);
    }

    private sealed record RegistrySource(string Id, RegistryHive Hive, string View, bool RequiresElevation);

    private static readonly RegistrySource[] RegistrySources =
    [
        new("hkcu", RegistryHive.CurrentUser, "64", false),
        new("hklm64", RegistryHive.LocalMachine, "64", true),
        new("hklm32", RegistryHive.LocalMachine, "32", true)
    ];

    public async Task<IReadOnlyList<StartupEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        var entries = new List<StartupEntry>();
        var backups = await _profileStore.GetStartupBackupsAsync(cancellationToken).ConfigureAwait(false);
        var disabledTargets = backups
            .Select(b => (b.EntryId, b.Id))
            .ToDictionary(x => x.EntryId, x => x.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var source in RegistrySources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(source.Hive, source.View == "32" ? RegistryView.Registry32 : RegistryView.Registry64);
                using var runKey = baseKey.OpenSubKey(RunKeyPath, writable: false);
                if (runKey is null)
                {
                    continue;
                }

                foreach (var valueName in runKey.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(valueName))
                    {
                        continue;
                    }

                    var command = runKey.GetValue(valueName) as string ?? string.Empty;
                    var id = $"reg:{source.Id}:{valueName}";
                    entries.Add(new StartupEntry(
                        id,
                        source.Hive == RegistryHive.CurrentUser ? StartupSource.RegistryUserRun : StartupSource.RegistryMachineRun,
                        valueName,
                        command,
                        ResolvePublisher(command),
                        $@"HKEY_{source.Hive}\{RunKeyPath}",
                        IsEnabled: true,
                        RequiresElevation: source.RequiresElevation && !_privileges.IsElevated,
                        BackupId: null));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                _logger.Warning("Startup", $"Could not read {source.Id} startup entries: {ex.Message}");
            }
        }

        // Disabled entries are reconstructed from their backup so they remain visible and restorable.
        foreach (var backup in backups)
        {
            if (entries.Any(e => string.Equals(e.Id, backup.EntryId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!backup.EntryId.StartsWith("reg:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = backup.EntryId.Split(':');
            if (parts.Length < 3)
            {
                continue;
            }

            entries.Add(new StartupEntry(
                backup.EntryId,
                parts[1].StartsWith("hklm", StringComparison.OrdinalIgnoreCase) ? StartupSource.RegistryMachineRun : StartupSource.RegistryUserRun,
                backup.ValueName,
                backup.Command,
                ResolvePublisher(backup.Command),
                backup.RegistryPath,
                IsEnabled: false,
                RequiresElevation: parts[1].StartsWith("hklm", StringComparison.OrdinalIgnoreCase) && !_privileges.IsElevated,
                BackupId: backup.Id));
        }

        entries.AddRange(ReadStartupFolders(disabledTargets));
        return entries
            .OrderByDescending(e => e.IsEnabled)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private IEnumerable<StartupEntry> ReadStartupFolders(IReadOnlyDictionary<string, string> disabledTargets)
    {
        var folders = new (string Path, StartupSource Source, bool Elevated)[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.StartupFolderUser, false),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.StartupFolderMachine, true)
        };

        foreach (var (folder, source, elevated) in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning("Startup", $"Could not enumerate {folder}: {ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var id = $"folder:{source}:{name}";
                yield return new StartupEntry(
                    id,
                    source,
                    name,
                    file,
                    null,
                    folder,
                    IsEnabled: true,
                    RequiresElevation: elevated && !_privileges.IsElevated,
                    BackupId: disabledTargets.TryGetValue(id, out var backupId) ? backupId : null);
            }
        }

        // Shortcuts moved aside by a previous disable are reported as disabled entries so they
        // can be restored from the same list.
        if (!Directory.Exists(_disabledFolder))
        {
            yield break;
        }

        foreach (var file in SafeEnumerateFiles(_disabledFolder, "*__*.lnk"))
        {
            var fileName = Path.GetFileName(file);
            var separator = fileName.IndexOf("__", StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var sourceText = fileName[..separator];
            if (!Enum.TryParse<StartupSource>(sourceText, out var source))
            {
                continue;
            }

            var originalName = Path.GetFileNameWithoutExtension(fileName[(separator + 2)..]);
            yield return new StartupEntry(
                $"folder:{source}:{originalName}",
                source,
                originalName,
                file,
                null,
                _disabledFolder,
                IsEnabled: false,
                RequiresElevation: source == StartupSource.StartupFolderMachine && !_privileges.IsElevated,
                BackupId: null);
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string directory, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(directory, pattern).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public async Task<StartupEntry> SetEnabledAsync(StartupEntry entry, bool enabled, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsEnabled == enabled)
        {
            return entry;
        }

        if (entry.Id.StartsWith("reg:", StringComparison.OrdinalIgnoreCase))
        {
            return enabled
                ? await EnableRegistryAsync(entry, cancellationToken).ConfigureAwait(false)
                : await DisableRegistryAsync(entry, cancellationToken).ConfigureAwait(false);
        }

        if (entry.Id.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
        {
            return enabled
                ? await EnableShortcutAsync(entry, cancellationToken).ConfigureAwait(false)
                : await DisableShortcutAsync(entry, cancellationToken).ConfigureAwait(false);
        }

        throw new NotSupportedException($"Unknown startup entry type: {entry.Id}");
    }

    private async Task<StartupEntry> DisableRegistryAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        var parts = entry.Id.Split(':');
        if (parts.Length < 3)
        {
            throw new InvalidOperationException("Malformed startup entry identifier.");
        }

        var source = RegistrySources.FirstOrDefault(s => s.Id == parts[1])
            ?? throw new InvalidOperationException("Unknown startup registry source.");

        var backupId = await _profileStore.SaveStartupBackupAsync(
            entry.Id, $@"HKEY_{source.Hive}\{RunKeyPath}", entry.Name, entry.Command, cancellationToken).ConfigureAwait(false);

        using var baseKey = RegistryKey.OpenBaseKey(source.Hive, source.View == "32" ? RegistryView.Registry32 : RegistryView.Registry64);
        using var runKey = baseKey.OpenSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("The startup registry key could not be opened for writing.");

        if (runKey.GetValue(entry.Name) is null)
        {
            await _profileStore.DeleteStartupBackupAsync(backupId, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("The startup value no longer exists.");
        }

        try
        {
            runKey.DeleteValue(entry.Name, throwOnMissingValue: false);
        }
        catch
        {
            await _profileStore.DeleteStartupBackupAsync(backupId, cancellationToken).ConfigureAwait(false);
            throw;
        }

        await _history.RecordOperationAsync("Startup", "Disable", $"{entry.Name} → {entry.Command}", OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
        _logger.Info("Startup", $"Disabled startup entry '{entry.Name}'.");
        return entry with { IsEnabled = false, BackupId = backupId };
    }

    private async Task<StartupEntry> EnableRegistryAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        var backup = (await _profileStore.GetStartupBackupsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(b => string.Equals(b.EntryId, entry.Id, StringComparison.OrdinalIgnoreCase));

        if (backup is null)
        {
            throw new InvalidOperationException("No backup exists for this entry, so it cannot be restored here.");
        }

        var parts = entry.Id.Split(':');
        var source = RegistrySources.FirstOrDefault(s => s.Id == parts[1])
            ?? throw new InvalidOperationException("Unknown startup registry source.");

        using var baseKey = RegistryKey.OpenBaseKey(source.Hive, source.View == "32" ? RegistryView.Registry32 : RegistryView.Registry64);
        using var runKey = baseKey.OpenSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("The startup registry key could not be opened for writing.");

        runKey.SetValue(backup.ValueName, backup.Command, RegistryValueKind.String);
        await _profileStore.DeleteStartupBackupAsync(backup.Id, cancellationToken).ConfigureAwait(false);
        await _history.RecordOperationAsync("Startup", "Enable", $"{entry.Name} → {backup.Command}", OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
        _logger.Info("Startup", $"Restored startup entry '{entry.Name}'.");
        return entry with { IsEnabled = true, BackupId = null };
    }

    private async Task<StartupEntry> DisableShortcutAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        var file = entry.Command;
        if (!File.Exists(file))
        {
            throw new FileNotFoundException("The startup shortcut no longer exists.", file);
        }

        Directory.CreateDirectory(_disabledFolder);
        var destination = Path.Combine(_disabledFolder, $"{entry.Source}__{Path.GetFileName(file)}");
        File.Move(file, destination, overwrite: true);

        await _history.RecordOperationAsync("Startup", "Disable shortcut", $"{file} → {destination}", OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
        _logger.Info("Startup", $"Moved startup shortcut '{file}' to '{destination}'.");
        return entry with { IsEnabled = false, Command = destination, Location = _disabledFolder };
    }

    private async Task<StartupEntry> EnableShortcutAsync(StartupEntry entry, CancellationToken cancellationToken)
    {
        if (!File.Exists(entry.Command))
        {
            throw new FileNotFoundException("The saved startup shortcut could not be found.", entry.Command);
        }

        // A shortcut taken from an "all users" startup folder must go back there, not into the
        // current user's folder, otherwise restoring silently changes which accounts it affects.
        var targetFolder = entry.Location.Equals(_disabledFolder, StringComparison.OrdinalIgnoreCase)
            ? entry.Source == StartupSource.StartupFolderMachine
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                : Environment.GetFolderPath(Environment.SpecialFolder.Startup)
            : entry.Location;

        var fileName = Path.GetFileName(entry.Command);
        if (entry.Command.Contains($"{entry.Source}__", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[(fileName.IndexOf("__", StringComparison.Ordinal) + 2)..];
        }

        var destination = Path.Combine(targetFolder, fileName);
        Directory.CreateDirectory(targetFolder);
        File.Move(entry.Command, destination, overwrite: true);

        await _history.RecordOperationAsync("Startup", "Enable shortcut", $"{entry.Command} → {destination}", OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
        return entry with { IsEnabled = true, Command = destination, Location = targetFolder };
    }

    private static string? ResolvePublisher(string command)
    {
        var executable = CommandLine.ExtractExecutable(command);
        if (executable is null)
        {
            return null;
        }

        try
        {
            var path = CommandLine.NormalizePath(executable);
            if (!File.Exists(path))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(path);
            return string.IsNullOrWhiteSpace(info.CompanyName) ? null : info.CompanyName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
