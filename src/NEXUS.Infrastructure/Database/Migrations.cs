namespace NEXUS.Infrastructure.Database;

/// <summary>
/// Forward-only migrations. Never edit a released migration: add the next numbered script so
/// existing databases upgrade deterministically.
/// </summary>
internal static class Migrations
{
    private static readonly Dictionary<int, string> Scripts = new()
    {
        [1] = """
            CREATE TABLE settings (
                key   TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            );

            CREATE TABLE operations (
                id      INTEGER PRIMARY KEY AUTOINCREMENT,
                ts      TEXT NOT NULL,
                area    TEXT NOT NULL,
                action  TEXT NOT NULL,
                detail  TEXT NOT NULL,
                outcome TEXT NOT NULL
            );
            CREATE INDEX ix_operations_ts ON operations (ts DESC);

            CREATE TABLE latency_samples (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                target_id TEXT NOT NULL,
                ts        TEXT NOT NULL,
                rtt_ms    REAL NULL
            );
            CREATE INDEX ix_latency_target_ts ON latency_samples (target_id, ts DESC);

            CREATE TABLE game_sessions (
                id             INTEGER PRIMARY KEY AUTOINCREMENT,
                game_id        TEXT NOT NULL,
                game_name      TEXT NOT NULL,
                started_at     TEXT NOT NULL,
                ended_at       TEXT NULL,
                avg_cpu        REAL NOT NULL,
                peak_ws_bytes  INTEGER NOT NULL
            );
            CREATE INDEX ix_sessions_started ON game_sessions (started_at DESC);

            CREATE TABLE manual_games (
                game_id      TEXT PRIMARY KEY NOT NULL,
                name         TEXT NOT NULL,
                exe_path     TEXT NOT NULL,
                install_dir  TEXT NULL,
                launcher_id  TEXT NULL,
                favorite     INTEGER NOT NULL DEFAULT 0,
                added_at     TEXT NOT NULL
            );

            CREATE TABLE game_profiles (
                game_id      TEXT PRIMARY KEY NOT NULL,
                target_id    TEXT NULL,
                relay_id     TEXT NULL,
                notes        TEXT NULL,
                updated_at   TEXT NOT NULL
            );

            CREATE TABLE relay_endpoints (
                id        TEXT PRIMARY KEY NOT NULL,
                name      TEXT NOT NULL,
                host      TEXT NOT NULL,
                port      INTEGER NOT NULL,
                transport TEXT NOT NULL,
                region    TEXT NULL,
                enabled   INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE probe_targets (
                id           TEXT PRIMARY KEY NOT NULL,
                display_name TEXT NOT NULL,
                host         TEXT NOT NULL,
                port         INTEGER NULL,
                transport    TEXT NOT NULL
            );

            CREATE TABLE startup_backups (
                id            TEXT PRIMARY KEY NOT NULL,
                entry_id      TEXT NOT NULL,
                registry_path TEXT NOT NULL,
                value_name    TEXT NOT NULL,
                command       TEXT NOT NULL,
                created_at    TEXT NOT NULL
            );
            """,
    };

    public static string? Get(int version) => Scripts.TryGetValue(version, out var script) ? script : null;
}
