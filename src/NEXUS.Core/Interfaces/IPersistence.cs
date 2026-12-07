using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface ISettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

public interface IHistoryStore
{
    Task RecordLatencyAsync(string targetId, LatencySample sample, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LatencySample>> GetLatencyHistoryAsync(string targetId, int limit = 500, CancellationToken cancellationToken = default);

    Task RecordOperationAsync(string area, string action, string detail, OperationOutcome outcome, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationLogEntry>> GetOperationsAsync(int limit = 200, CancellationToken cancellationToken = default);

    Task<long> RecordSessionAsync(GameSession session, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GameSession>> GetSessionsAsync(int limit = 100, CancellationToken cancellationToken = default);
}

public interface IProfileStore
{
    Task<IReadOnlyList<GameEntry>> GetManualGamesAsync(CancellationToken cancellationToken = default);

    Task SaveManualGameAsync(GameEntry game, CancellationToken cancellationToken = default);

    Task DeleteManualGameAsync(string gameId, CancellationToken cancellationToken = default);

    Task<GameProfile> GetGameProfileAsync(string gameId, CancellationToken cancellationToken = default);

    Task SaveGameProfileAsync(GameProfile profile, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RelayEndpoint>> GetRelayEndpointsAsync(CancellationToken cancellationToken = default);

    Task SaveRelayEndpointAsync(RelayEndpoint endpoint, CancellationToken cancellationToken = default);

    Task DeleteRelayEndpointAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProbeTarget>> GetProbeTargetsAsync(CancellationToken cancellationToken = default);

    Task SaveProbeTargetAsync(ProbeTarget target, CancellationToken cancellationToken = default);

    Task DeleteProbeTargetAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Persists the original value of a startup entry so it can be restored.</summary>
    Task<string> SaveStartupBackupAsync(string entryId, string registryPath, string valueName, string command, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StartupBackup>> GetStartupBackupsAsync(CancellationToken cancellationToken = default);

    Task DeleteStartupBackupAsync(string backupId, CancellationToken cancellationToken = default);
}

public sealed record StartupBackup(
    string Id,
    string EntryId,
    string RegistryPath,
    string ValueName,
    string Command,
    DateTimeOffset CreatedAt);

public interface IAppLogger
{
    void Info(string area, string message);

    void Warning(string area, string message);

    void Error(string area, string message, Exception? exception = null);
}

public interface IPrivilegeService
{
    bool IsElevated { get; }

    /// <summary>Human-readable explanation of what is unavailable without elevation.</summary>
    string ElevationHint { get; }
}
