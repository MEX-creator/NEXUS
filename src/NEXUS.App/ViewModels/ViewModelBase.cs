using CommunityToolkit.Mvvm.ComponentModel;

namespace NEXUS.App.ViewModels;

/// <summary>
/// Shared state for every page: busy flag, user-facing status line and error surface.
/// Long-running operations go through <see cref="RunAsync"/> so failures are reported
/// consistently instead of crashing the page.
/// </summary>
public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    // Pages that expose computed "can run this" flags refresh them when a long operation starts
    // or finishes, so buttons cannot be pressed twice or while a page is still loading.
    partial void OnIsBusyChanged(bool value) => OnBusyStateChanged();

    protected virtual void OnBusyStateChanged()
    {
    }

    protected void ClearMessages()
    {
        StatusMessage = null;
        ErrorMessage = null;
    }

    /// <summary>Runs an operation with busy state and error capture.</summary>
    protected async Task RunAsync(string busyMessage, Func<Task> operation)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        var placeholder = busyMessage;
        StatusMessage = placeholder;

        try
        {
            await operation().ConfigureAwait(true);

            // Keep the outcome the operation reported; only clear the progress placeholder.
            // Clearing unconditionally erased every success message the page set.
            if (string.Equals(StatusMessage, placeholder, StringComparison.Ordinal))
            {
                StatusMessage = null;
            }
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Operation cancelled.";
        }
        catch (UnauthorizedAccessException)
        {
            ErrorMessage = "Windows denied access. This action needs administrator rights.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
