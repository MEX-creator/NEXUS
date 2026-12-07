using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace NEXUS.App.Services;

/// <summary>
/// User-facing confirmations. Destructive or irreversible actions always route through here so
/// nothing happens without explicit consent.
/// </summary>
public sealed class DialogService
{
    private readonly UiDispatcher _dispatcher;

    public DialogService(UiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    private static XamlRoot? Root => (Application.Current as App)?.MainWindow?.Content?.XamlRoot;

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "Continue", string closeText = "Cancel")
    {
        var tcs = new TaskCompletionSource<bool>();
        var posted = _dispatcher.Post(async () =>
        {
            try
            {
                var root = Root;
                if (root is null)
                {
                    tcs.TrySetResult(false);
                    return;
                }

                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = confirmText,
                    CloseButtonText = closeText,
                    DefaultButton = ContentDialogButton.Close
                };

                var result = await dialog.ShowAsync();
                tcs.TrySetResult(result == ContentDialogResult.Primary);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!posted)
        {
            // No window to host a dialog yet: treat it as a declined confirmation.
            tcs.TrySetResult(false);
        }

        return await tcs.Task;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var tcs = new TaskCompletionSource<bool>();
        var posted = _dispatcher.Post(async () =>
        {
            try
            {
                var root = Root;
                if (root is null)
                {
                    tcs.TrySetResult(true);
                    return;
                }

                var dialog = new ContentDialog
                {
                    XamlRoot = root,
                    Title = title,
                    Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = "Close"
                };

                await dialog.ShowAsync();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!posted)
        {
            tcs.TrySetResult(true);
        }

        await tcs.Task;
    }

    /// <summary>Opens a file picker for an executable. Returns null when cancelled.</summary>
    public async Task<string?> PickExecutableAsync()
    {
        var tcs = new TaskCompletionSource<string?>();
        var posted = _dispatcher.Post(async () =>
        {
            try
            {
                var window = (Application.Current as App)?.MainWindow;
                if (window is null)
                {
                    tcs.TrySetResult(null);
                    return;
                }

                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
                picker.FileTypeFilter.Add(".exe");
                picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;

                var file = await picker.PickSingleFileAsync();
                tcs.TrySetResult(file?.Path);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!posted)
        {
            tcs.TrySetResult(null);
        }

        return await tcs.Task;
    }

    /// <summary>Opens a Windows settings page or URL via the shell.</summary>
    public static Task<bool> OpenExternalAsync(string target)
    {
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true };
            using var process = System.Diagnostics.Process.Start(info);
            return Task.FromResult(process is not null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Task.FromResult(false);
        }
    }
}
