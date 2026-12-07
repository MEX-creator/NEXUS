using System.Diagnostics;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Gaming;

/// <summary>
/// Tracks a running game process and records a session when it ends. CPU usage is computed from
/// the process's processor-time delta normalised by elapsed time and core count; memory is the
/// process's peak working set. Nothing is sampled if the process ends immediately.
/// </summary>
public sealed class GameSessionTracker : IGameSessionTracker, IDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(5);
    private readonly IHistoryStore _history;
    private readonly IAppLogger _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private GameSession? _session;
    private bool _disposed;

    public GameSessionTracker(IHistoryStore history, IAppLogger logger)
    {
        _history = history;
        _logger = logger;
    }

    public GameSession? ActiveSession
    {
        get
        {
            lock (_gate)
            {
                return _session;
            }
        }
    }

    public event EventHandler<GameSession>? SessionStarted;

    public event EventHandler<GameSession>? SessionCompleted;

    public async Task<bool> TryStartSessionAsync(GameEntry game, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.ExecutablePath is null)
        {
            return false;
        }

        var process = FindGameProcess(game.ExecutablePath);
        if (process is null)
        {
            return false;
        }

        await EndSessionAsync(CancellationToken.None).ConfigureAwait(false);

        var session = new GameSession(0, game.Id, game.Name, DateTimeOffset.UtcNow, null, 0, 0);
        lock (_gate)
        {
            _session = session;
        }

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => MonitorAsync(process, session, token), CancellationToken.None);

        SessionStarted?.Invoke(this, session);
        _logger.Info("Games", $"Session started for '{game.Name}' (PID {process.Id}).");
        return true;
    }

    private static Process? FindGameProcess(string executablePath)
    {
        var name = Path.GetFileNameWithoutExtension(executablePath);
        Process[] candidates;
        try
        {
            candidates = Process.GetProcessesByName(name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var path = candidate.MainModule?.FileName;
                if (path is not null && string.Equals(path, executablePath, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Keep scanning other processes.
            }

            candidate.Dispose();
        }

        return null;
    }

    private async Task MonitorAsync(Process process, GameSession session, CancellationToken token)
    {
        using (process)
        {
            var startedAt = Stopwatch.StartNew();
            TimeSpan lastCpuTime = TimeSpan.Zero;
            var cpuSamples = new List<double>();
            long peakWorkingSet = 0;

            try
            {
                lastCpuTime = process.TotalProcessorTime;
                peakWorkingSet = process.PeakWorkingSet64;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Access denied: the session still records duration.
            }

            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(SampleInterval, token).ConfigureAwait(false);
                    if (process.HasExited)
                    {
                        break;
                    }

                    try
                    {
                        var currentCpu = process.TotalProcessorTime;
                        var elapsed = SampleInterval.TotalSeconds * Environment.ProcessorCount;
                        var percent = elapsed > 0
                            ? Math.Clamp((currentCpu - lastCpuTime).TotalSeconds / elapsed * 100, 0, 100)
                            : 0;
                        lastCpuTime = currentCpu;
                        cpuSamples.Add(percent);
                        peakWorkingSet = Math.Max(peakWorkingSet, process.WorkingSet64);
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped on request.
            }

            startedAt.Stop();
            var endedAt = DateTimeOffset.UtcNow;
            var averageCpu = cpuSamples.Count == 0 ? 0 : cpuSamples.Average();
            var completed = session with
            {
                EndedAt = endedAt,
                AverageCpuPercent = averageCpu,
                PeakWorkingSetBytes = peakWorkingSet
            };

            lock (_gate)
            {
                _session = null;
            }

            try
            {
                var id = await _history.RecordSessionAsync(completed, CancellationToken.None).ConfigureAwait(false);
                completed = completed with { Id = id };
                _logger.Info("Games", $"Session for '{completed.GameName}' ended after {startedAt.Elapsed.TotalMinutes:0.0} min.");
            }
            catch (Exception ex)
            {
                _logger.Warning("Games", $"Could not persist game session: {ex.Message}");
            }

            SessionCompleted?.Invoke(this, completed);
        }
    }

    public async Task EndSessionAsync(CancellationToken cancellationToken = default)
    {
        var cts = _cts;
        var loop = _loop;
        _cts = null;
        _loop = null;

        if (cts is null)
        {
            return;
        }

        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                _logger.Warning("Games", "Session monitor did not stop in time.");
            }
        }

        cts.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            EndSessionAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }
}
