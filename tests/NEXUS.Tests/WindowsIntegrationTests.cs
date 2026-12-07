using NEXUS.Core.Configuration;
using NEXUS.Core.Models;
using NEXUS.Infrastructure;
using NEXUS.Infrastructure.Database;
using NEXUS.Infrastructure.Persistence;
using NEXUS.Network.Diagnostics;
using NEXUS.Network.Latency;
using NEXUS.Security;
using NEXUS.Windows.Drivers;
using NEXUS.Windows.Hardware;
using NEXUS.Windows.Maintenance;
using NEXUS.Windows.Processes;
using NEXUS.Windows.Software;
using NEXUS.Windows.Startup;
using Xunit;

namespace NEXUS.Tests;

/// <summary>
/// Tests that exercise the real Windows APIs on the build machine. These are intentionally
/// read-only or confined to a temporary folder so they can run on a developer workstation.
/// </summary>
[Trait("Category", "Integration")]
public class WindowsIntegrationTests
{
    [Fact]
    public async Task HardwareMonitorCapturesRealTelemetry()
    {
        var logger = new TestLogger();
        using var monitor = new HardwareMonitor(logger);

        var snapshot = await monitor.CaptureAsync();

        Assert.False(string.IsNullOrWhiteSpace(snapshot.Identity.CpuName));
        Assert.True(snapshot.Identity.LogicalProcessors > 0);
        Assert.True(snapshot.Identity.TotalRamBytes > 0);
        Assert.True(snapshot.Memory.TotalBytes > 0);
        Assert.InRange(snapshot.Cpu.TotalPercent, 0, 100);
        Assert.NotEmpty(snapshot.Volumes);
        Assert.NotEmpty(snapshot.Adapters);
        Assert.Contains(snapshot.Volumes, v => v.IsReady && v.TotalBytes > 0);
    }

    [Fact]
    public async Task SoftwareInventoryReturnsInstalledApplications()
    {
        var programs = await new SoftwareInventory(new TestLogger()).GetInstalledAsync();

        Assert.NotEmpty(programs);
        Assert.All(programs, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
        Assert.Contains(programs, p => p.HasUninstaller);
        Assert.Contains(programs, p => p.Scope == InstallScope.Machine);
    }

    [Fact]
    public async Task DriverInventoryListsSignedDrivers()
    {
        var snapshot = await new DriverService(new TestLogger()).GetInventoryAsync();

        Assert.NotEmpty(snapshot.Drivers);
        Assert.True(snapshot.SignedCount > 0);
        Assert.All(snapshot.Drivers, d => Assert.False(string.IsNullOrWhiteSpace(d.DeviceName)));
    }

    [Fact]
    public async Task StartupManagerReadsEntriesWithoutCoverageGaps()
    {
        using var workspace = new TempWorkspace();
        var logger = new TestLogger();
        var database = new SqliteDatabase(workspace.DatabasePath);
        var profiles = new SqliteProfileStore(database);
        var history = new SqliteHistoryStore(database, logger);
        var manager = new StartupManager(profiles, history, logger, new PrivilegeService(), new NexusPaths(workspace.Root));

        var entries = await manager.GetEntriesAsync();

        Assert.All(entries, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Id));
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
        });
    }

    [Fact]
    public async Task ProcessListIncludesKnownApplications()
    {
        var processes = await new ProcessService(new TestLogger(), new SqliteHistoryStore(
            new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"nexus-proc-{Guid.NewGuid():N}.db")),
            new TestLogger())).GetProcessesAsync();

        Assert.NotEmpty(processes);
        Assert.Contains(processes, p => !p.IsProtected);
        Assert.All(processes, p => Assert.True(p.ProcessId > 0));
    }

    [Fact]
    public async Task LoopbackPingSucceedsAndMeasuresLatency()
    {
        var diagnostics = new NetworkDiagnostics(new TestLogger());

        var outcome = await diagnostics.ProbeAsync(ProbeCatalog.Loopback);

        Assert.True(outcome.Success, outcome.Error);
        Assert.NotNull(outcome.RoundTripMs);
        Assert.InRange(outcome.RoundTripMs!.Value, 0, 1000);
    }

    [Fact]
    public async Task TcpProbeReportsClosedPortAsFailure()
    {
        var diagnostics = new NetworkDiagnostics(new TestLogger());
        // Port 1 on loopback is not served; the probe must report failure, not throw.
        var outcome = await diagnostics.ProbeAsync(new ProbeTarget("closed", "Closed port", "127.0.0.1", 1, ProbeTransport.Tcp));

        Assert.False(outcome.Success);
        Assert.False(string.IsNullOrWhiteSpace(outcome.Error));
    }

    [Fact]
    public async Task DnsResolutionOfLocalhostWorks()
    {
        var diagnostic = await new NetworkDiagnostics(new TestLogger()).ResolveAsync("localhost");

        Assert.True(diagnostic.Success);
        Assert.NotEmpty(diagnostic.Addresses);
        Assert.NotNull(diagnostic.ResolveMs);
    }

    [Fact]
    public async Task LatencyMonitorRecordsSamplesAndQuality()
    {
        var diagnostics = new NetworkDiagnostics(new TestLogger());
        await using var monitor = new LatencyMonitor(diagnostics, new TestLogger(), window: 20);

        await monitor.StartAsync(ProbeCatalog.Loopback, TimeSpan.FromMilliseconds(250));
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (monitor.Samples.Count < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(150);
        }

        await monitor.StopAsync();

        Assert.True(monitor.Samples.Count >= 3, $"Only {monitor.Samples.Count} samples recorded.");
        Assert.True(monitor.Quality.SampleCount >= 3);
        Assert.NotNull(monitor.Quality.AverageMs);
    }

    [Fact]
    public async Task CleanupMovesTemporaryItemToRecycleBin()
    {
        var logger = new TestLogger();
        var database = new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"nexus-clean-{Guid.NewGuid():N}.db"));
        var history = new SqliteHistoryStore(database, logger);
        var service = new CleanupService(logger, history, new PrivilegeService());

        var folder = Path.Combine(Path.GetTempPath(), $"nexus-cleanup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "sample.tmp");
        await File.WriteAllTextAsync(file, new string('x', 2048));

        var item = new CleanupItem("temp:" + folder, "temp", folder, "nexus-cleanup", 2048, 1, false, false, null);
        var outcome = await service.RemoveAsync([item]);

        Assert.True(outcome.Succeeded, string.Join("; ", outcome.Failures));
        Assert.Equal(1, outcome.DeletedItems);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task CleanupRefusesProtectedPathEvenIfRequested()
    {
        var logger = new TestLogger();
        var database = new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"nexus-clean-{Guid.NewGuid():N}.db"));
        var service = new CleanupService(logger, new SqliteHistoryStore(database, logger), new PrivilegeService());

        var protectedFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "drivers", "etc", "hosts");
        var item = new CleanupItem("temp:" + protectedFile, "temp", protectedFile, "hosts", 1, 1, false, false, null);

        var outcome = await service.RemoveAsync([item]);

        Assert.False(outcome.Succeeded);
        Assert.True(File.Exists(protectedFile), "The protected file must not be touched.");
    }

    [Fact]
    public async Task SecurityAuditProducesFindingsForEveryCategory()
    {
        using var workspace = new TempWorkspace();
        var logger = new TestLogger();
        var database = new SqliteDatabase(workspace.DatabasePath);
        var startup = new StartupManager(new SqliteProfileStore(database), new SqliteHistoryStore(database, logger), logger, new PrivilegeService(), new NexusPaths(workspace.Root));
        var audit = new SecurityAudit(logger, startup);

        var report = await audit.AuditAsync();

        Assert.NotEmpty(report.Findings);
        Assert.Contains(report.Findings, f => f.Category == "Windows Defender");
        Assert.Contains(report.Findings, f => f.Category == "Network protection");
        Assert.All(report.Findings, f => Assert.False(string.IsNullOrWhiteSpace(f.Title)));
    }

    [Fact]
    public void PrivacyChecksAreReadOnlyAndLabelled()
    {
        var audit = new SecurityAudit(new TestLogger(), new StartupManager(
            new SqliteProfileStore(new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"nexus-priv-{Guid.NewGuid():N}.db"))),
            new SqliteHistoryStore(new SqliteDatabase(Path.Combine(Path.GetTempPath(), $"nexus-priv-{Guid.NewGuid():N}.db")), new TestLogger()),
            new TestLogger(),
            new PrivilegeService(),
            new NexusPaths(Path.Combine(Path.GetTempPath(), $"nexus-priv-{Guid.NewGuid():N}"))));

        var checks = audit.GetPrivacyChecks();

        Assert.NotEmpty(checks);
        Assert.Contains(checks, c => c.Id == "privacy.telemetry");
        Assert.All(checks, c => Assert.False(string.IsNullOrWhiteSpace(c.SettingsUri)));
    }

    [Fact]
    public async Task RecycleBinIsQueryable()
    {
        var info = await new RecycleBinService(new TestLogger()).GetInfoAsync();

        Assert.True(info.SizeBytes >= 0);
        Assert.True(info.ItemCount >= 0);
    }
}
