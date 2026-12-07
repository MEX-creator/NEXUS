using System.Globalization;
using Microsoft.Data.Sqlite;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Infrastructure.Database;

namespace NEXUS.Infrastructure.Persistence;

public sealed class SqliteProfileStore : IProfileStore
{
    private const string TimestampFormat = "O";
    private readonly SqliteDatabase _database;

    public SqliteProfileStore(SqliteDatabase database)
    {
        _database = database;
    }

    public async Task<IReadOnlyList<GameEntry>> GetManualGamesAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<GameEntry>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT game_id, name, exe_path, install_dir, launcher_id, favorite FROM manual_games ORDER BY name COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new GameEntry(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                GameSource.Manual,
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt64(5) != 0));
        }

        return results;
    }

    public async Task SaveManualGameAsync(GameEntry game, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO manual_games (game_id, name, exe_path, install_dir, launcher_id, favorite, added_at)
            VALUES ($id, $name, $exe, $dir, $launcher, $favorite, $added)
            ON CONFLICT(game_id) DO UPDATE SET
                name = excluded.name,
                exe_path = excluded.exe_path,
                install_dir = excluded.install_dir,
                favorite = excluded.favorite;
            """;
        command.Parameters.AddWithValue("$id", game.Id);
        command.Parameters.AddWithValue("$name", game.Name);
        command.Parameters.AddWithValue("$exe", game.ExecutablePath ?? string.Empty);
        command.Parameters.AddWithValue("$dir", (object?)game.InstallDirectory ?? DBNull.Value);
        command.Parameters.AddWithValue("$launcher", (object?)game.LauncherGameId ?? DBNull.Value);
        command.Parameters.AddWithValue("$favorite", game.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteManualGameAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM manual_games WHERE game_id = $id";
        command.Parameters.AddWithValue("$id", gameId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<GameProfile> GetGameProfileAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT target_id, relay_id, notes, updated_at FROM game_profiles WHERE game_id = $id";
        command.Parameters.AddWithValue("$id", gameId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return GameProfile.Empty(gameId);
        }

        return new GameProfile(
            gameId,
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            DateTimeOffset.TryParse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated)
                ? updated
                : DateTimeOffset.UtcNow);
    }

    public async Task SaveGameProfileAsync(GameProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO game_profiles (game_id, target_id, relay_id, notes, updated_at)
            VALUES ($id, $target, $relay, $notes, $updated)
            ON CONFLICT(game_id) DO UPDATE SET
                target_id = excluded.target_id,
                relay_id = excluded.relay_id,
                notes = excluded.notes,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", profile.GameId);
        command.Parameters.AddWithValue("$target", (object?)profile.PreferredTargetId ?? DBNull.Value);
        command.Parameters.AddWithValue("$relay", (object?)profile.RelayEndpointId ?? DBNull.Value);
        command.Parameters.AddWithValue("$notes", (object?)profile.Notes ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RelayEndpoint>> GetRelayEndpointsAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<RelayEndpoint>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, host, port, transport, region, enabled FROM relay_endpoints ORDER BY name COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new RelayEndpoint(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                Enum.TryParse<ProbeTransport>(reader.GetString(4), out var transport) ? transport : ProbeTransport.Udp,
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetInt64(6) != 0));
        }

        return results;
    }

    public async Task SaveRelayEndpointAsync(RelayEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO relay_endpoints (id, name, host, port, transport, region, enabled)
            VALUES ($id, $name, $host, $port, $transport, $region, $enabled)
            ON CONFLICT(id) DO UPDATE SET
                name = excluded.name, host = excluded.host, port = excluded.port,
                transport = excluded.transport, region = excluded.region, enabled = excluded.enabled;
            """;
        command.Parameters.AddWithValue("$id", endpoint.Id);
        command.Parameters.AddWithValue("$name", endpoint.Name);
        command.Parameters.AddWithValue("$host", endpoint.Host);
        command.Parameters.AddWithValue("$port", endpoint.Port);
        command.Parameters.AddWithValue("$transport", endpoint.Transport.ToString());
        command.Parameters.AddWithValue("$region", (object?)endpoint.Region ?? DBNull.Value);
        command.Parameters.AddWithValue("$enabled", endpoint.Enabled ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteRelayEndpointAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM relay_endpoints WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProbeTarget>> GetProbeTargetsAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ProbeTarget>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, host, port, transport FROM probe_targets ORDER BY display_name COLLATE NOCASE;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new ProbeTarget(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                Enum.TryParse<ProbeTransport>(reader.GetString(4), out var transport) ? transport : ProbeTransport.Icmp));
        }

        return results;
    }

    public async Task SaveProbeTargetAsync(ProbeTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO probe_targets (id, display_name, host, port, transport)
            VALUES ($id, $name, $host, $port, $transport)
            ON CONFLICT(id) DO UPDATE SET
                display_name = excluded.display_name, host = excluded.host,
                port = excluded.port, transport = excluded.transport;
            """;
        command.Parameters.AddWithValue("$id", target.Id);
        command.Parameters.AddWithValue("$name", target.DisplayName);
        command.Parameters.AddWithValue("$host", target.Host);
        command.Parameters.AddWithValue("$port", (object?)target.Port ?? DBNull.Value);
        command.Parameters.AddWithValue("$transport", target.Transport.ToString());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteProbeTargetAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM probe_targets WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> SaveStartupBackupAsync(
        string entryId,
        string registryPath,
        string valueName,
        string command,
        CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var sql = connection.CreateCommand();
        sql.CommandText = """
            INSERT INTO startup_backups (id, entry_id, registry_path, value_name, command, created_at)
            VALUES ($id, $entry, $path, $value, $command, $created);
            """;
        sql.Parameters.AddWithValue("$id", id);
        sql.Parameters.AddWithValue("$entry", entryId);
        sql.Parameters.AddWithValue("$path", registryPath);
        sql.Parameters.AddWithValue("$value", valueName);
        sql.Parameters.AddWithValue("$command", command);
        sql.Parameters.AddWithValue("$created", DateTimeOffset.UtcNow.ToString(TimestampFormat, CultureInfo.InvariantCulture));
        await sql.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    public async Task<IReadOnlyList<StartupBackup>> GetStartupBackupsAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<StartupBackup>();
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, entry_id, registry_path, value_name, command, created_at FROM startup_backups ORDER BY created_at DESC;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new StartupBackup(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                DateTimeOffset.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var created)
                    ? created
                    : DateTimeOffset.MinValue));
        }

        return results;
    }

    public async Task DeleteStartupBackupAsync(string backupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM startup_backups WHERE id = $id";
        command.Parameters.AddWithValue("$id", backupId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
