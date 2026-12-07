using NEXUS.Core.Interfaces;

namespace NEXUS.Tests;

internal sealed class TestLogger : IAppLogger
{
    public List<string> Messages { get; } = [];

    public void Info(string area, string message) => Messages.Add($"INFO {area}: {message}");

    public void Warning(string area, string message) => Messages.Add($"WARN {area}: {message}");

    public void Error(string area, string message, Exception? exception = null) =>
        Messages.Add($"ERROR {area}: {message} {exception?.Message}");
}

/// <summary>Creates an isolated folder under the system temp directory for a test.</summary>
internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), $"nexus-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string DatabasePath => Path.Combine(Root, "data", "nexus.db");

    public string CreateFile(string relativePath, string content = "test")
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Leftover temp data is harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
