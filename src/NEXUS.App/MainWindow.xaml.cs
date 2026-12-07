using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.Services;
using NEXUS.App.Views;
using NEXUS.Core.Interfaces;
using Windows.Graphics;

namespace NEXUS.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dashboard"] = typeof(DashboardPage),
        ["network"] = typeof(NetworkPage),
        ["gaming"] = typeof(GamingPage),
        ["optimizer"] = typeof(OptimizerPage),
        ["hardware"] = typeof(HardwarePage),
        ["drivers"] = typeof(DriversPage),
        ["uninstaller"] = typeof(UninstallerPage),
        ["security"] = typeof(SecurityPage),
        ["settings"] = typeof(SettingsPage)
    };

    private readonly TelemetryService _telemetry;
    private readonly IAppLogger _logger;
    private readonly IPrivilegeService _privileges;
    private string? _currentTag;

    public MainWindow()
    {
        InitializeComponent();

        _logger = App.Services.GetRequiredService<IAppLogger>();
        _telemetry = App.Services.GetRequiredService<TelemetryService>();
        _privileges = App.Services.GetRequiredService<IPrivilegeService>();

        App.Services.GetRequiredService<UiDispatcher>().Initialize(DispatcherQueue);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1400, 920));

        PrivilegeLabel.Text = _privileges.IsElevated ? "ELEVATED" : "STANDARD USER";
        Closed += OnClosed;

        Navigate("dashboard");
        Nav.SelectedItem = Nav.MenuItems[0];
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await _telemetry.StartAsync();
        }
        catch (Exception ex)
        {
            _logger.Error("App", "Telemetry could not start.", ex);
            await App.Services.GetRequiredService<DialogService>().ShowMessageAsync(
                "Monitoring unavailable",
                $"Live monitoring could not start: {ex.Message}");
        }
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            Navigate(tag);
        }
    }

    private void Navigate(string tag)
    {
        if (!Pages.TryGetValue(tag, out var pageType) || string.Equals(tag, _currentTag, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentTag = tag;
        ContentFrame.Navigate(pageType);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        try
        {
            await _telemetry.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.Warning("App", $"Telemetry shutdown reported: {ex.Message}");
        }

        _logger.Info("App", "NEXUS closed.");
    }
}
