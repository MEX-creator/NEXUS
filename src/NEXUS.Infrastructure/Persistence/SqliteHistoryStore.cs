using System.Globalization;
using Microsoft.Data.Sqlite;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Infrastructure.Database;

namespace NEXUS.Infrastructure.Persistence;

public sealed class SqliteHistoryStore : IHistoryStore
{
    private const string TimestampFormat = "O";
    private readonly SqliteDatabase _database;
    private readonly IAppLogger _logger;

    public SqliteHistoryStore(SqliteDatabase database, IAppLogger logger)
    {
        _database = database;
        _logger = logger;
    }

    public async Task RecordLatencyAsync(string targetId, LatencySample sample, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        try
        {
            await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO latency_samples (target_id, ts, rtt_ms) VALUES ($target, $ts, $rtt)";
            command.Parameters.AddWithValue("$target", targetId);
            command.Parameters.AddWithValue("$ts", sample.Timestamp.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$rtt", (object?)sample.RoundTripMs ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            // Historical sampling is best-effort: a failed write must not stop monitoring.
            _logger.Warning("History", $"Latency sample not persisted for '{targetId}': {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<LatencySample>> GetLatencyHistoryAsync(string targetId, int limit = 500, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        var results = new List<LatencySample>(Math.Min(limit, 500));
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ts, rtt_ms FROM latency_samples
            WHERE target_id = $target
            ORDER BY ts DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$target", targetId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 5000));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new LatencySample(ParseTimestamp(reader.GetString(0)), reader.IsDBNull(1) ? null : reader.GetDouble(1)));
        }

        results.Reverse();
        return results;
    }

    public async Task RecordOperationAsync(string area, string action, string detail, OperationOutcome outcome, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO operations (ts, area, action, detail, outcome)
                VALUES ($ts, $area, $action, $detail, $outcome);
                """;
            command.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString(TimestampFormat, CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$area", area);
            command.Parameters.AddWithValue("$action", action);
            command.Parameters.AddWithValue("$detail", detail);
            command.Parameters.AddWithValue("$outcome", outcome.ToString());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException ex)
        {
            _logger.Warning("History", $"Operation not persisted: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<OperationLogEntry>> GetOperationsAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        var results = new List<OperationLogEntry>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, ts, area, action, detail, outcome FROM operations
            ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 2000));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var outcome = Enum.TryParse<OperationOutcome>(reader.GetString(5), out var parsed) ? parsed : OperationOutcome.Success;
            results.Add(new OperationLogEntry(
                reader.GetInt64(0),
                ParseTimestamp(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                outcome));
        }

        return results;
    }

    public async Task<long> RecordSessionAsync(GameSession session, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO game_sessions (game_id, game_name, started_at, ended_at, avg_cpu, peak_ws_bytes)
            VALUES ($gameId, $name, $started, $ended, $cpu, $peak);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$gameId", session.GameId);
        command.Parameters.AddWithValue("$name", session.GameName);
        command.Parameters.AddWithValue("$started", session.StartedAt.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$ended", session.EndedAt is null
            ? DBNull.Value
            : session.EndedAt.Value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$cpu", session.AverageCpuPercent);
        command.Parameters.AddWithValue("$peak", session.PeakWorkingSetBytes);
        var id = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        return id;
    }

    public async Task<IReadOnlyList<GameSession>> GetSessionsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var results = new List<GameSession>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, game_id, game_name, started_at, ended_at, avg_cpu, peak_ws_bytes
            FROM game_sessions ORDER BY started_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new GameSession(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                ParseTimestamp(reader.GetString(3)),
                reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
                reader.GetDouble(5),
                reader.GetInt64(6)));
        }

        return results;
    }

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : DateTimeOffset.MinValue;
}
