using Microsoft.UI.Dispatching;

namespace NEXUS.App.Services;

/// <summary>
/// Wraps the window's dispatcher queue so services can publish updates without knowing about
/// XAML. Initialised once when the main window is created.
/// </summary>
public sealed class UiDispatcher
{
    private DispatcherQueue? _queue;

    public void Initialize(DispatcherQueue queue) => _queue = queue;

    /// <summary>
    /// Queues work on the UI thread. Returns false when the window is gone or shutting down, so a
    /// caller waiting on a completed task can finish instead of blocking forever.
    /// </summary>
    public bool Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var queue = _queue;
        if (queue is null)
        {
            return false;
        }

        return queue.TryEnqueue(() => action());
    }
}
