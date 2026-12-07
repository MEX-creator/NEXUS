using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using NEXUS.App.Services;
using NEXUS.Core.Interfaces;
using NEXUS.Infrastructure;

namespace NEXUS.App;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    /// <summary>Composition root. Pages resolve their view models from here.</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    public static new App Current => (App)Application.Current;

    public Window? MainWindow => _window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services = ServiceConfiguration.Build();
        var logger = Services.GetRequiredService<IAppLogger>();
        var privileges = Services.GetRequiredService<IPrivilegeService>();

        Services.GetRequiredService<NexusPaths>().EnsureCreated();
        logger.Info("App", $"NEXUS starting. Elevated: {privileges.IsElevated}. OS: {Environment.OSVersion.VersionString}");

        try
        {
            Services.GetRequiredService<Infrastructure.Database.SqliteDatabase>().Initialize();
        }
        catch (Exception ex)
        {
            logger.Error("App", "The local database could not be initialised.", ex);
        }

        _window = new MainWindow();
        _window.Activate();

        // Starting minimised is opt-in: the window is still created and activated, then sent to
        // the taskbar so the app does not steal focus on login.
        try
        {
            if (Services.GetRequiredService<ISettingsStore>().Load().StartMinimized &&
                _window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            {
                presenter.Minimize();
            }
        }
        catch (Exception ex)
        {
            logger.Error("App", "The start-minimised preference could not be applied.", ex);
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            Services?.GetService<IAppLogger>()?.Error("App", "Unhandled UI exception.", e.Exception);
        }
        catch
        {
            // Nothing else can be done at this point.
        }
    }
}
