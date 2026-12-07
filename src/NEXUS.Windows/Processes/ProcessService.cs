using System.Diagnostics;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Windows.Processes;

/// <summary>
/// Enumerates user-visible processes and closes them politely. Critical Windows processes are
/// never listed as terminable; the user decides what to close and NEXUS does not act silently.
/// </summary>
public sealed class ProcessService : IProcessService
{
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression", "smss", "csrss", "wininit",
        "winlogon", "services", "lsass", "svchost", "fontdrvhost", "dwm", "audiodg",
        "sihost", "taskhostw", "ctfmon", "explorer", "securityhealthservice",
        "msmpeng", "nissrv", "wininit.exe", "spoolsv"
    };

    private readonly IAppLogger _logger;
    private readonly IHistoryStore _history;

    public ProcessService(IAppLogger logger, IHistoryStore history)
    {
        _logger = logger;
        _history = history;
    }

    public Task<IReadOnlyList<ProcessSnapshot>> GetProcessesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var results = new List<ProcessSnapshot>();
            var ownPid = Environment.ProcessId;

            Process[] processes;
            try
            {
                processes = Process.GetProcesses();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _logger.Warning("Processes", $"Could not enumerate processes: {ex.Message}");
                return (IReadOnlyList<ProcessSnapshot>)results;
            }

            try
            {
                foreach (var process in processes)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // PID 0 is the Idle pseudo-process: no executable, no window, cannot be closed.
                    // Listing it would put a row in the manager that can never do anything.
                    if (process.Id == 0)
                    {
                        continue;
                    }

                    try
                    {
                        var name = process.ProcessName;
                        var isProtected = ProtectedProcessNames.Contains(name);

                        // Process access is intentionally limited: only what the list needs.
                        long workingSet = 0;
                        string? title = null;
                        string? path = null;
                        try
                        {
                            workingSet = process.WorkingSet64;
                            title = process.MainWindowTitle;
                            path = process.MainModule?.FileName;
                        }
                        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                        {
                            // Higher-integrity processes deny access; the row is still useful without these details.
                        }

                        results.Add(new ProcessSnapshot(
                            process.Id,
                            name,
                            path,
                            workingSet,
                            string.IsNullOrWhiteSpace(title) ? null : title,
                            isProtected,
                            process.Id == ownPid));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        // The process exited while being inspected.
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }

            return (IReadOnlyList<ProcessSnapshot>)results
                .OrderByDescending(p => p.WorkingSetBytes)
                .ToList();
        }, cancellationToken);
    }

    public async Task<bool> TerminateAsync(int processId, CancellationToken cancellationToken = default)
    {
        if (processId == Environment.ProcessId)
        {
            throw new InvalidOperationException("NEXUS will not close itself.");
        }

        using var process = Process.GetProcessById(processId);
        var name = process.ProcessName;

        if (ProtectedProcessNames.Contains(name))
        {
            throw new InvalidOperationException($"'{name}' is a protected Windows process and cannot be closed from NEXUS.");
        }

        // Ask the window to close first so the application can save state.
        if (process.MainWindowHandle != IntPtr.Zero && process.CloseMainWindow())
        {
            var exited = await WaitForExitAsync(process, TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
            if (exited)
            {
                await RecordAsync(name, true, cancellationToken).ConfigureAwait(false);
                return true;
            }
        }

        try
        {
            process.Kill(entireProcessTree: false);
            var exited = await WaitForExitAsync(process, TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            await RecordAsync(name, exited, cancellationToken).ConfigureAwait(false);
            return exited;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            _logger.Warning("Processes", $"Could not close '{name}': {ex.Message}");
            await RecordAsync($"{name} ({ex.Message})", false, cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    private async Task RecordAsync(string name, bool success, CancellationToken cancellationToken)
    {
        await _history.RecordOperationAsync(
            "Processes",
            "Close application",
            name,
            success ? OperationOutcome.Success : OperationOutcome.Failed,
            cancellationToken).ConfigureAwait(false);

        _logger.Info("Processes", success ? $"Closed '{name}'." : $"Failed to close '{name}'.");
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return process.HasExited;
        }
        catch (OperationCanceledException)
        {
            return process.HasExited;
        }
    }
}
