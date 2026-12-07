using Microsoft.Win32;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Gaming.Steam;

/// <summary>
/// Discovers Steam installations and their installed apps from Steam's own manifest files.
/// The executable is chosen with a documented heuristic because the manifests do not record it:
/// prefer an executable named after the install folder, otherwise the largest non-installer
/// executable in the game folder.
/// </summary>
public sealed class SteamLibrary
{
    private static readonly string[] InstallerMarkers =
    [
        "unins", "vcredist", "dxsetup", "dxwebsetup", "dotnetfx", "crashhandler",
        "crashreport", "unitycrashhandler", "eac_", "svc", "installer", "setup"
    ];

    private static readonly string[] NonGameAppNames =
    [
        "Steamworks Common Redistributables", "Proton", "Steam Linux Runtime"
    ];

    private readonly IAppLogger _logger;

    public SteamLibrary(IAppLogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<GameEntry> DetectGames(CancellationToken cancellationToken = default)
    {
        var root = FindSteamRoot();
        if (root is null)
        {
            _logger.Info("Games", "No Steam installation found.");
            return [];
        }

        var libraryFolders = FindLibraryFolders(root);
        var games = new List<GameEntry>();

        foreach (var library in libraryFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var steamApps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamApps))
            {
                continue;
            }

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf").ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning("Games", $"Could not read Steam library '{steamApps}': {ex.Message}");
                continue;
            }

            foreach (var manifest in manifests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var game = ReadManifest(manifest, steamApps);
                    if (game is not null)
                    {
                        games.Add(game);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warning("Games", $"Could not read Steam manifest '{manifest}': {ex.Message}");
                }
            }
        }

        _logger.Info("Games", $"Steam detection found {games.Count} installed applications.");
        return games;
    }

    private static string? FindSteamRoot()
    {
        using (var userKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
        {
            if (userKey?.GetValue("SteamPath") is string path && Directory.Exists(path))
            {
                return Path.GetFullPath(path);
            }
        }

        using var machineKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
        if (machineKey?.GetValue("InstallPath") is string installPath && Directory.Exists(installPath))
        {
            return Path.GetFullPath(installPath);
        }

        return null;
    }

    private IReadOnlyList<string> FindLibraryFolders(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        var vdf = Path.Combine(steamRoot, @"steamapps\libraryfolders.vdf");

        if (!File.Exists(vdf))
        {
            return libraries;
        }

        try
        {
            var parsed = KeyValues.Parse(File.ReadAllText(vdf));
            var folders = parsed.GetBlock("libraryfolders") ?? parsed.GetBlock("LibraryFolders");
            if (folders is null)
            {
                return libraries;
            }

            foreach (var (_, value) in folders)
            {
                var path = value switch
                {
                    Dictionary<string, object> block => block.GetString("path"),
                    string direct => direct,
                    _ => null
                };

                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var normalized = path.Replace("\\\\", "\\");
                if (Directory.Exists(normalized) &&
                    !libraries.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                {
                    libraries.Add(normalized);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            _logger.Warning("Games", $"Could not parse libraryfolders.vdf: {ex.Message}");
        }

        return libraries;
    }

    private GameEntry? ReadManifest(string manifestPath, string steamApps)
    {
        var parsed = KeyValues.Parse(File.ReadAllText(manifestPath));
        var appState = parsed.GetBlock("AppState") ?? parsed;

        var appId = appState.GetString("appid") ?? appState.GetString("AppID");
        var name = appState.GetString("name");
        var installDir = appState.GetString("installdir");

        if (string.IsNullOrWhiteSpace(appId) ||
            string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(installDir))
        {
            return null;
        }

        if (NonGameAppNames.Any(blocked => name.Contains(blocked, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var gameDirectory = Path.Combine(steamApps, "common", installDir);
        if (!Directory.Exists(gameDirectory))
        {
            return null;
        }

        return new GameEntry(
            $"steam:{appId}",
            name.Trim(),
            SelectExecutable(gameDirectory, installDir),
            gameDirectory,
            GameSource.Steam,
            appId,
            IsFavorite: false);
    }

    private string? SelectExecutable(string directory, string installDir)
    {
        try
        {
            var candidates = Directory
                .EnumerateFiles(directory, "*.exe", SearchOption.AllDirectories)
                .Where(path => !InstallerMarkers.Any(marker =>
                    Path.GetFileName(path).Contains(marker, StringComparison.OrdinalIgnoreCase)))
                .Select(path =>
                {
                    try
                    {
                        return new FileInfo(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return null;
                    }
                })
                .Where(info => info is not null && info.Length > 0)
                .Select(info => info!)
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            var normalizedInstall = installDir.Replace(" ", string.Empty, StringComparison.Ordinal);
            var named = candidates.FirstOrDefault(info =>
                Path.GetFileNameWithoutExtension(info.FullName)
                    .Replace(" ", string.Empty, StringComparison.Ordinal)
                    .Contains(normalizedInstall, StringComparison.OrdinalIgnoreCase));

            return (named ?? candidates.OrderByDescending(info => info.Length).First()).FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning("Games", $"Could not search '{directory}' for executables: {ex.Message}");
            return null;
        }
    }
}
