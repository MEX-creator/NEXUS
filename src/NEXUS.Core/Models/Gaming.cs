namespace NEXUS.Core.Models;

public enum GameSource
{
    Steam,
    Manual,
    RunningProcess
}

public sealed record GameEntry(
    string Id,
    string Name,
    string? ExecutablePath,
    string? InstallDirectory,
    GameSource Source,
    string? LauncherGameId,
    bool IsFavorite)
{
    public bool IsLaunchable => !string.IsNullOrWhiteSpace(ExecutablePath);
}

public sealed record GameSession(
    long Id,
    string GameId,
    string GameName,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    double AverageCpuPercent,
    long PeakWorkingSetBytes)
{
    public TimeSpan? Duration => EndedAt is null ? null : EndedAt - StartedAt;

    public bool IsActive => EndedAt is null;
}

/// <summary>Per-game configuration. Network preferences reference measured targets by id.</summary>
public sealed record GameProfile(
    string GameId,
    string? PreferredTargetId,
    string? RelayEndpointId,
    string? Notes,
    DateTimeOffset UpdatedAt)
{
    public static GameProfile Empty(string gameId) =>
        new(gameId, null, null, null, DateTimeOffset.UtcNow);
}

public sealed record GameLaunchResult(bool Started, string? Error);
