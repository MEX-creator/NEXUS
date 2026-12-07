using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.ViewModels;

namespace NEXUS.App.Views;

public sealed partial class HardwarePage : Page
{
    public HardwarePage()
    {
        ViewModel = App.Services.GetRequiredService<HardwareViewModel>();
        InitializeComponent();
        DataContext = ViewModel;
    }

    public HardwareViewModel ViewModel { get; }
}
