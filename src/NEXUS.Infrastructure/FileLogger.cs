using System.Globalization;
using System.Text;
using NEXUS.Core.Interfaces;

namespace NEXUS.Infrastructure;

/// <summary>
/// Minimal, dependency-free logger. Writes one line per event to a daily file and keeps the
/// file under a size cap by rolling to a numbered suffix. Logging must never take the app down,
/// so every failure is swallowed after a single console fallback.
/// </summary>
public sealed class FileLogger : IAppLogger, IDisposable
{
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _directory;
    private bool _disposed;

    public FileLogger(NexusPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _directory = paths.LogDirectory;
        try
        {
            Directory.CreateDirectory(_directory);
        }
        catch (IOException)
        {
            // A missing log directory only disables file logging; the app still runs.
        }
    }

    public void Info(string area, string message) => Write("INFO", area, message, null);

    public void Warning(string area, string message) => Write("WARN", area, message, null);

    public void Error(string area, string message, Exception? exception = null) => Write("ERROR", area, message, exception);

    private void Write(string level, string area, string message, Exception? exception)
    {
        if (_disposed)
        {
            return;
        }

        var builder = new StringBuilder(160);
        builder.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(' ')
            .Append(level.PadRight(5))
            .Append(" [")
            .Append(area)
            .Append("] ")
            .Append(message);

        if (exception is not null)
        {
            builder.Append(" | ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
            if (exception.StackTrace is not null)
            {
                builder.AppendLine().Append(exception.StackTrace);
            }
        }

        builder.AppendLine();

        lock (_gate)
        {
            try
            {
                var path = Path.Combine(_directory, $"nexus-{DateTime.Now:yyyyMMdd}.log");
                RollIfNeeded(path);
                File.AppendAllText(path, builder.ToString(), Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(builder.ToString());
            }
        }
    }

    private static void RollIfNeeded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < MaxFileBytes)
        {
            return;
        }

        var rolled = $"{path}.{DateTime.Now:HHmmss}.bak";
        try
        {
            File.Move(path, rolled, overwrite: true);
        }
        catch (IOException)
        {
            // If rolling fails we simply keep appending; the cap is a convenience, not a guarantee.
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
