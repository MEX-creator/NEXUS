using Microsoft.Data.Sqlite;

namespace NEXUS.Infrastructure.Database;

/// <summary>
/// Owns the SQLite file and applies forward-only schema migrations keyed on <c>PRAGMA user_version</c>.
/// A migration is only recorded when its whole script succeeds, so a partially applied schema
/// cannot be mistaken for a completed version.
/// </summary>
public sealed class SqliteDatabase
{
    private const int CurrentSchemaVersion = 1;
    private readonly string _connectionString;
    private readonly object _initGate = new();
    private bool _initialized;

    public SqliteDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    public string ConnectionString => _connectionString;

    public void Initialize()
    {
        lock (_initGate)
        {
            if (_initialized)
            {
                return;
            }

            using var connection = OpenCore();
            var version = ReadUserVersion(connection);
            if (version > CurrentSchemaVersion)
            {
                throw new InvalidOperationException(
                    $"The database schema version {version} is newer than this build supports ({CurrentSchemaVersion}). Update NEXUS rather than downgrading the file.");
            }

            for (var target = version + 1; target <= CurrentSchemaVersion; target++)
            {
                var script = Migrations.Get(target)
                    ?? throw new InvalidOperationException($"Missing migration for schema version {target}.");

                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = script;
                command.ExecuteNonQuery();
                command.CommandText = $"PRAGMA user_version = {target}";
                command.ExecuteNonQuery();
                transaction.Commit();
            }

            _initialized = true;
        }
    }

    public SqliteConnection Open()
    {
        Initialize();
        return OpenCore();
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        Initialize();
        var connection = OpenCore();
        try
        {
            // Touch the connection so a schema problem surfaces here rather than mid-query.
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private SqliteConnection OpenCore()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 3000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static int ReadUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
