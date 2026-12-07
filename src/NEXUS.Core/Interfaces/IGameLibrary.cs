using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface IGameLibrary
{
    /// <summary>Detects games from installed launchers plus previously added manual entries.</summary>
    Task<IReadOnlyList<GameEntry>> GetGamesAsync(CancellationToken cancellationToken = default);

    Task<GameEntry> AddManualAsync(string executablePath, CancellationToken cancellationToken = default);

    Task RemoveAsync(string gameId, CancellationToken cancellationToken = default);

    Task<GameLaunchResult> LaunchAsync(GameEntry game, CancellationToken cancellationToken = default);
}

/// <summary>
/// Tracks a running game session: start time, CPU usage and peak working set.
/// Ending a session persists it through <see cref="ISessionStore"/>.
/// </summary>
public interface IGameSessionTracker
{
    GameSession? ActiveSession { get; }

    event EventHandler<GameSession>? SessionStarted;

    event EventHandler<GameSession>? SessionCompleted;

    /// <summary>Starts tracking the process behind the game if it is running.</summary>
    Task<bool> TryStartSessionAsync(GameEntry game, CancellationToken cancellationToken = default);

    Task EndSessionAsync(CancellationToken cancellationToken = default);
}
