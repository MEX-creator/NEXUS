using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Gaming.Steam;

namespace NEXUS.Gaming;

/// <summary>
/// The game library combines launcher detection (Steam is supported today) with entries the
/// user adds manually. Manual entries are stored in SQLite and are never inferred.
/// </summary>
public sealed class GameLibrary : IGameLibrary
{
    private readonly IProfileStore _profiles;
    private readonly SteamLibrary _steam;
    private readonly IAppLogger _logger;
    private readonly IHistoryStore _history;

    public GameLibrary(IProfileStore profiles, SteamLibrary steam, IAppLogger logger, IHistoryStore history)
    {
        _profiles = profiles;
        _steam = steam;
        _logger = logger;
        _history = history;
    }

    public async Task<IReadOnlyList<GameEntry>> GetGamesAsync(CancellationToken cancellationToken = default)
    {
        var manual = await _profiles.GetManualGamesAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyList<GameEntry> detected;
        try
        {
            detected = await Task.Run(() => _steam.DetectGames(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("Games", "Launcher detection failed.", ex);
            detected = [];
        }

        var combined = new List<GameEntry>(detected.Count + manual.Count);
        combined.AddRange(manual);
        combined.AddRange(detected.Where(d => !manual.Any(m =>
            string.Equals(m.ExecutablePath, d.ExecutablePath, StringComparison.OrdinalIgnoreCase))));

        return combined
            .OrderByDescending(g => g.IsFavorite)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<GameEntry> AddManualAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("An executable path is required.", nameof(executablePath));
        }

        var fullPath = Path.GetFullPath(executablePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The selected executable does not exist.", fullPath);
        }

        if (!Path.GetExtension(fullPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Select a Windows executable (.exe).", nameof(executablePath));
        }

        var name = ResolveDisplayName(fullPath);
        var id = $"manual:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..16]}";
        var entry = new GameEntry(
            id,
            name,
            fullPath,
            Path.GetDirectoryName(fullPath),
            GameSource.Manual,
            null,
            IsFavorite: false);

        await _profiles.SaveManualGameAsync(entry, cancellationToken).ConfigureAwait(false);
        await _history.RecordOperationAsync("Games", "Add manual game", fullPath, OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
        _logger.Info("Games", $"Added manual game '{name}' ({fullPath}).");
        return entry;
    }

    public Task RemoveAsync(string gameId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        return _profiles.DeleteManualGameAsync(gameId, cancellationToken);
    }

    public async Task<GameLaunchResult> LaunchAsync(GameEntry game, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);

        if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath))
        {
            return new GameLaunchResult(false, "The game executable could not be found. Re-detect the library or add the game again.");
        }

        try
        {
            var startInfo = new ProcessStartInfo(game.ExecutablePath)
            {
                UseShellExecute = true,
                WorkingDirectory = game.InstallDirectory ?? Path.GetDirectoryName(game.ExecutablePath) ?? Environment.CurrentDirectory
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return new GameLaunchResult(false, "Windows did not start the game.");
            }

            await _history.RecordOperationAsync("Games", "Launch", game.Name, OperationOutcome.Success, cancellationToken).ConfigureAwait(false);
            _logger.Info("Games", $"Launched '{game.Name}'.");
            return new GameLaunchResult(true, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.Error("Games", $"Could not launch '{game.Name}'.", ex);
            return new GameLaunchResult(false, ex.Message);
        }
    }

    private static string ResolveDisplayName(string executablePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(executablePath);
            if (!string.IsNullOrWhiteSpace(info.ProductName))
            {
                return info.ProductName.Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fall back to the file name below.
        }

        return Path.GetFileNameWithoutExtension(executablePath);
    }
}
