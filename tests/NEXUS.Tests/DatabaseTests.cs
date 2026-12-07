using System.Globalization;
using NEXUS.Core.Models;
using NEXUS.Infrastructure;
using NEXUS.Infrastructure.Database;
using NEXUS.Infrastructure.Persistence;
using Xunit;

namespace NEXUS.Tests;

public class DatabaseTests
{
    [Fact]
    public void MigrationsCreateSchemaAndAreIdempotent()
    {
        using var workspace = new TempWorkspace();
        var database = new SqliteDatabase(workspace.DatabasePath);

        database.Initialize();
        database.Initialize();

        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture));

        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('settings','operations','latency_samples','game_sessions','manual_games','game_profiles','relay_endpoints','probe_targets','startup_backups')";
        Assert.Equal(9, Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    [Fact]
    public void SettingsRoundTripAndNormalisation()
    {
        using var workspace = new TempWorkspace();
        var database = new SqliteDatabase(workspace.DatabasePath);
        var store = new SqliteSettingsStore(database, new TestLogger());

        store.Save(new AppSettings("  8.8.8.8 ", 70000, 0, 5, true, false));
        var loaded = store.Load();

        Assert.Equal("8.8.8.8", loaded.PrimaryTargetHost);
        Assert.Equal(65535, loaded.PrimaryTargetPort);
        Assert.Equal(1, loaded.MonitorIntervalSeconds);
        Assert.Equal(20, loaded.HistoryWindow);
        Assert.True(loaded.StartMinimized);
    }

    [Fact]
    public void MissingSettingsReturnDefaults()
    {
        using var workspace = new TempWorkspace();
        var store = new SqliteSettingsStore(new SqliteDatabase(workspace.DatabasePath), new TestLogger());

        Assert.Equal(AppSettings.Default, store.Load());
    }

    [Fact]
    public async Task LatencySamplesAreStoredInTimeOrder()
    {
        using var workspace = new TempWorkspace();
        var store = new SqliteHistoryStore(new SqliteDatabase(workspace.DatabasePath), new TestLogger());
        var start = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        await store.RecordLatencyAsync("t1", new LatencySample(start, 10));
        await store.RecordLatencyAsync("t1", new LatencySample(start.AddSeconds(1), null));
        await store.RecordLatencyAsync("t2", new LatencySample(start.AddSeconds(2), 99));

        var history = await store.GetLatencyHistoryAsync("t1");

        Assert.Equal(2, history.Count);
        Assert.Equal(10, history[0].RoundTripMs!.Value, 3);
        Assert.False(history[1].Succeeded);
    }

    [Fact]
    public async Task OperationsAndSessionsPersist()
    {
        using var workspace = new TempWorkspace();
        var store = new SqliteHistoryStore(new SqliteDatabase(workspace.DatabasePath), new TestLogger());

        await store.RecordOperationAsync("Cleanup", "Delete", "C:\\temp\\x", OperationOutcome.Success);
        var operations = await store.GetOperationsAsync();
        Assert.Single(operations);
        Assert.Equal(OperationOutcome.Success, operations[0].Outcome);

        // One timestamp for both ends: two UtcNow calls differ by microseconds, which the stored
        // round-trip preserves exactly (the previous version of this test compared 30 min against
        // 30 min + the gap between two clock reads).
        var endedAt = DateTimeOffset.UtcNow;
        var session = new GameSession(0, "steam:1", "Game", endedAt.AddMinutes(-30), endedAt, 12.5, 1024);
        var id = await store.RecordSessionAsync(session);
        Assert.True(id > 0);

        var sessions = await store.GetSessionsAsync();
        Assert.Single(sessions);
        Assert.Equal("Game", sessions[0].GameName);
        Assert.Equal(TimeSpan.FromMinutes(30), sessions[0].Duration!.Value);
    }

    [Fact]
    public async Task ProfilesTargetsAndBackupsRoundTrip()
    {
        using var workspace = new TempWorkspace();
        var store = new SqliteProfileStore(new SqliteDatabase(workspace.DatabasePath));

        await store.SaveManualGameAsync(new GameEntry("manual:1", "My Game", @"C:\Games\a.exe", @"C:\Games", GameSource.Manual, null, true));
        var games = await store.GetManualGamesAsync();
        Assert.Single(games);
        Assert.True(games[0].IsFavorite);

        await store.SaveGameProfileAsync(new GameProfile("manual:1", "target-1", "relay-1", "notes", DateTimeOffset.UtcNow));
        var profile = await store.GetGameProfileAsync("manual:1");
        Assert.Equal("target-1", profile.PreferredTargetId);
        Assert.Equal("notes", profile.Notes);

        await store.SaveRelayEndpointAsync(new RelayEndpoint("relay-1", "Relay", "relay.example.com", 51820, ProbeTransport.Udp, "EU", true));
        var relays = await store.GetRelayEndpointsAsync();
        Assert.Single(relays);
        Assert.Equal(ProbeTransport.Udp, relays[0].Transport);

        await store.SaveProbeTargetAsync(new ProbeTarget("target-1", "Target", "1.1.1.1", null, ProbeTransport.Icmp));
        Assert.Single(await store.GetProbeTargetsAsync());

        var backupId = await store.SaveStartupBackupAsync("reg:hkcu:App", @"HKEY_CURRENT_USER\...\Run", "App", @"C:\app.exe");
        var backups = await store.GetStartupBackupsAsync();
        Assert.Single(backups);
        Assert.Equal(backupId, backups[0].Id);

        await store.DeleteStartupBackupAsync(backupId);
        Assert.Empty(await store.GetStartupBackupsAsync());
    }

    [Fact]
    public void CorruptSettingsJsonFallsBackToDefaults()
    {
        using var workspace = new TempWorkspace();
        var database = new SqliteDatabase(workspace.DatabasePath);
        database.Initialize();

        using (var connection = database.Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO settings (key, value) VALUES ('app.settings', 'not json')";
            command.ExecuteNonQuery();
        }

        var store = new SqliteSettingsStore(database, new TestLogger());
        Assert.Equal(AppSettings.Default, store.Load());
    }
}
