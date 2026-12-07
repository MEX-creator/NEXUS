namespace NEXUS.Infrastructure;

/// <summary>
/// Central place for writable locations. All runtime state lives under the user's local
/// application data folder so the installation directory stays read-only safe.
/// </summary>
public sealed class NexusPaths
{
    public NexusPaths(string? rootOverride = null)
    {
        Root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NEXUS");

        DataDirectory = Path.Combine(Root, "data");
        LogDirectory = Path.Combine(Root, "logs");
        CacheDirectory = Path.Combine(Root, "cache");
    }

    public string Root { get; }

    public string DataDirectory { get; }

    public string LogDirectory { get; }

    public string CacheDirectory { get; }

    public string DatabaseFile => Path.Combine(DataDirectory, "nexus.db");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(CacheDirectory);
    }
}
