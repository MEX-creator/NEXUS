using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NEXUS.App.ViewModels;

namespace NEXUS.App.Views;

public sealed partial class DriversPage : Page
{
    public DriversPage()
    {
        ViewModel = App.Services.GetRequiredService<DriversViewModel>();
        InitializeComponent();
        DataContext = ViewModel;
        Loaded += OnLoaded;
    }

    public DriversViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.InitializeAsync();
        }
        catch (Exception)
        {
            // Errors are surfaced through the view model.
        }
    }
}
