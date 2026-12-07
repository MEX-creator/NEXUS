using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.ViewModels;

namespace NEXUS.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardPage()
    {
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        InitializeComponent();
    }

    public DashboardViewModel ViewModel { get; }
}
