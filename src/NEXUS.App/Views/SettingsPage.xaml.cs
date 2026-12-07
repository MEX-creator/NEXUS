using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.ViewModels;

namespace NEXUS.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
        DataContext = ViewModel;
    }

    public SettingsViewModel ViewModel { get; }
}
