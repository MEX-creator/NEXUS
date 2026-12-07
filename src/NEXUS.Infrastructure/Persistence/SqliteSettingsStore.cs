using System.Text.Json;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;
using NEXUS.Infrastructure.Database;

namespace NEXUS.Infrastructure.Persistence;

/// <summary>
/// Stores application settings as a versioned JSON document. Unknown or unreadable documents
/// fall back to defaults instead of failing startup.
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore
{
    private const string SettingsKey = "app.settings";
    private const int CurrentDocumentVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General);

    private readonly SqliteDatabase _database;
    private readonly IAppLogger _logger;

    public SqliteSettingsStore(SqliteDatabase database, IAppLogger logger)
    {
        _database = database;
        _logger = logger;
    }

    public AppSettings Load()
    {
        try
        {
            using var connection = _database.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT value FROM settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", SettingsKey);
            var raw = command.ExecuteScalar() as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return AppSettings.Default;
            }

            var document = JsonSerializer.Deserialize<SettingsDocument>(raw, JsonOptions);
            if (document?.Settings is null)
            {
                return AppSettings.Default;
            }

            if (document.Version > CurrentDocumentVersion)
            {
                _logger.Warning("Settings", $"Settings document version {document.Version} is newer than supported; using defaults.");
                return AppSettings.Default;
            }

            return document.Settings.Normalize();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.Error("Settings", "Could not read persisted settings; defaults will be used.", ex);
            return AppSettings.Default;
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalize();
        var document = new SettingsDocument(CurrentDocumentVersion, normalized);
        var json = JsonSerializer.Serialize(document, JsonOptions);

        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$key", SettingsKey);
        command.Parameters.AddWithValue("$value", json);
        command.ExecuteNonQuery();
    }

    private sealed record SettingsDocument(int Version, AppSettings? Settings);
}
