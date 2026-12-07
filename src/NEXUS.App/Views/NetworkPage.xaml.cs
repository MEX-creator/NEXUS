using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.ViewModels;

namespace NEXUS.App.Views;

public sealed partial class NetworkPage : Page
{
    public NetworkPage()
    {
        ViewModel = App.Services.GetRequiredService<NetworkViewModel>();
        InitializeComponent();
        DataContext = ViewModel;
        Loaded += OnLoaded;
    }

    public NetworkViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.InitializeAsync();
        }
        catch (Exception)
        {
            // The view model surfaces its own error message.
        }
    }
}
