using Microsoft.Extensions.DependencyInjection;
using NEXUS.App.ViewModels;
using NEXUS.Core.Interfaces;
using NEXUS.Gaming;
using NEXUS.Gaming.Steam;
using NEXUS.Infrastructure;
using NEXUS.Infrastructure.Database;
using NEXUS.Infrastructure.Persistence;
using NEXUS.Network.Diagnostics;
using NEXUS.Network.Latency;
using NEXUS.Network.Routing;
using NEXUS.Security;
using NEXUS.Windows.Drivers;
using NEXUS.Windows.Hardware;
using NEXUS.Windows.Maintenance;
using NEXUS.Windows.Processes;
using NEXUS.Windows.Software;
using NEXUS.Windows.Startup;

namespace NEXUS.App.Services;

/// <summary>
/// Single place where implementations are wired. Everything except the UI depends on interfaces,
/// which keeps the modules independently testable.
/// </summary>
internal static class ServiceConfiguration
{
    public static IServiceProvider Build()
    {
        var services = new ServiceCollection();

        // Infrastructure
        services.AddSingleton(new NexusPaths());
        services.AddSingleton<FileLogger>();
        services.AddSingleton<IAppLogger>(sp => sp.GetRequiredService<FileLogger>());
        services.AddSingleton(sp => new SqliteDatabase(sp.GetRequiredService<NexusPaths>().DatabaseFile));
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IHistoryStore, SqliteHistoryStore>();
        services.AddSingleton<IProfileStore, SqliteProfileStore>();
        services.AddSingleton<IPrivilegeService, PrivilegeService>();

        // Windows integration
        services.AddSingleton<IHardwareMonitor, HardwareMonitor>();
        services.AddSingleton<ICleanupService, CleanupService>();
        services.AddSingleton<IRecycleBinService, RecycleBinService>();
        services.AddSingleton<IStartupManager, StartupManager>();
        services.AddSingleton<IProcessService, ProcessService>();
        services.AddSingleton<ISoftwareInventory, SoftwareInventory>();
        services.AddSingleton<IUninstallService, WindowsUninstallService>();
        services.AddSingleton<IDriverService, DriverService>();
        services.AddSingleton<ISecurityAudit, SecurityAudit>();

        // Network
        services.AddSingleton<INetworkDiagnostics, NetworkDiagnostics>();
        services.AddSingleton<IRouteEvaluator, RouteEvaluator>();
        services.AddSingleton<ILatencyMonitor>(sp => new LatencyMonitor(
            sp.GetRequiredService<INetworkDiagnostics>(),
            sp.GetRequiredService<IAppLogger>(),
            window: 240,
            history: sp.GetRequiredService<IHistoryStore>()));

        // Gaming
        services.AddSingleton<SteamLibrary>();
        services.AddSingleton<IGameLibrary, GameLibrary>();
        services.AddSingleton<IGameSessionTracker, GameSessionTracker>();

        // UI services
        services.AddSingleton<UiDispatcher>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<TelemetryService>();

        // View models are singletons: pages are recreated on navigation, but their state and
        // telemetry subscriptions must survive so leaving a page does not reset its work.
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<NetworkViewModel>();
        services.AddSingleton<GamingViewModel>();
        services.AddSingleton<OptimizerViewModel>();
        services.AddSingleton<HardwareViewModel>();
        services.AddSingleton<DriversViewModel>();
        services.AddSingleton<UninstallerViewModel>();
        services.AddSingleton<SecurityViewModel>();
        services.AddSingleton<SettingsViewModel>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });
    }
}
