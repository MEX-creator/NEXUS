using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed record SessionRow(string GameName, string StartedText, string DurationText, string CpuText, string MemoryText);

/// <summary>
/// Game library and session centre. Detection comes from installed launchers, manual entries are
/// user-chosen, and session statistics are measured from the game process itself.
/// </summary>
public sealed partial class GamingViewModel : ViewModelBase
{
    private readonly IGameLibrary _library;
    private readonly IGameSessionTracker _tracker;
    private readonly IHistoryStore _history;
    private readonly DialogService _dialogs;
    private readonly UiDispatcher _ui;
    private readonly IAppLogger _logger;
    private bool _loaded;

    [ObservableProperty] private GameEntry? _selectedGame;
    [ObservableProperty] private string _selectedGameName = "No game selected";
    [ObservableProperty] private string _selectedGameLocation = "—";
    [ObservableProperty] private bool _isTracking;
    [ObservableProperty] private string _activeSessionText = "No game session is being tracked";
    [ObservableProperty] private string _sessionDetailText = "Launch a game from this page or start tracking a running one.";
    [ObservableProperty] private string _librarySummary = "Library not loaded";
    [ObservableProperty] private bool _hasSessions;

    public ObservableCollection<GameEntry> Games { get; } = [];

    public ObservableCollection<SessionRow> Sessions { get; } = [];

    public GamingViewModel(
        IGameLibrary library,
        IGameSessionTracker tracker,
        IHistoryStore history,
        DialogService dialogs,
        UiDispatcher ui,
        IAppLogger logger)
    {
        _library = library;
        _tracker = tracker;
        _history = history;
        _dialogs = dialogs;
        _ui = ui;
        _logger = logger;

        _tracker.SessionStarted += (_, session) => _ui.Post(() => UpdateSession(session, "Tracking session"));
        _tracker.SessionCompleted += (_, session) =>
        {
            _ui.Post(() =>
            {
                IsTracking = false;
                ActiveSessionText = "No game session is being tracked";
                SessionDetailText = $"Last session: {session.GameName} for {Display.Duration(session.Duration)}.";
                _ = RefreshSessionsAsync();
            });
        };
    }

    partial void OnSelectedGameChanged(GameEntry? value)
    {
        SelectedGameName = value?.Name ?? "No game selected";
        SelectedGameLocation = value?.InstallDirectory ?? value?.ExecutablePath ?? "—";
    }

    public async Task InitializeAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        await RunAsync("Detecting installed games…", async () =>
        {
            await ReloadGamesAsync();
            await RefreshSessionsAsync();
        });
    }

    private async Task ReloadGamesAsync()
    {
        var games = await _library.GetGamesAsync();
        Games.Clear();
        foreach (var game in games)
        {
            Games.Add(game);
        }

        SelectedGame ??= Games.FirstOrDefault();
        LibrarySummary = games.Count == 0
            ? "No games detected. Use Add game to point NEXUS at an executable."
            : $"{games.Count} games · {games.Count(g => g.Source == GameSource.Steam)} from Steam · {games.Count(g => g.Source == GameSource.Manual)} added manually";
    }

    private async Task RefreshSessionsAsync()
    {
        try
        {
            var sessions = await _history.GetSessionsAsync(50);
            Sessions.Clear();
            foreach (var session in sessions)
            {
                Sessions.Add(new SessionRow(
                    session.GameName,
                    Display.Date(session.StartedAt),
                    Display.Duration(session.Duration),
                    Display.Percent(session.AverageCpuPercent, 1),
                    Display.Bytes(session.PeakWorkingSetBytes)));
            }

            HasSessions = Sessions.Count > 0;
        }
        catch (Exception ex)
        {
            _logger.Warning("Gaming", $"Could not load session history: {ex.Message}");
        }
    }

    private void UpdateSession(GameSession session, string state)
    {
        IsTracking = true;
        ActiveSessionText = $"{session.GameName} — {state}";
        SessionDetailText = $"Started {Display.Date(session.StartedAt)}. Statistics are recorded when the session ends.";
    }

    [RelayCommand]
    private async Task RefreshLibraryAsync()
    {
        await RunAsync("Refreshing library…", ReloadGamesAsync);
    }

    [RelayCommand]
    private async Task AddGameAsync()
    {
        var path = await _dialogs.PickExecutableAsync();
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await RunAsync("Adding game…", async () =>
        {
            await _library.AddManualAsync(path);
            await ReloadGamesAsync();
            StatusMessage = "Game added to the library.";
        });
    }

    [RelayCommand]
    private async Task RemoveGameAsync(GameEntry? game)
    {
        if (game is null)
        {
            return;
        }

        if (game.Source != GameSource.Manual)
        {
            ErrorMessage = "Detected launcher games are managed by their launcher and cannot be removed here.";
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Remove from library?",
            $"'{game.Name}' will be removed from the NEXUS library. The game itself is not modified.",
            "Remove");

        if (!confirmed)
        {
            return;
        }

        await RunAsync("Removing game…", async () =>
        {
            await _library.RemoveAsync(game.Id);
            SelectedGame = null;
            await ReloadGamesAsync();
        });
    }

    [RelayCommand]
    private async Task LaunchGameAsync()
    {
        if (SelectedGame is null)
        {
            ErrorMessage = "Select a game first.";
            return;
        }

        var game = SelectedGame;
        await RunAsync($"Launching {game.Name}…", async () =>
        {
            var result = await _library.LaunchAsync(game);
            if (!result.Started)
            {
                ErrorMessage = result.Error;
                return;
            }

            StatusMessage = "Game launched. Waiting for the process to appear…";

            // The game process takes a moment to start; poll briefly, then offer tracking.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(2000);
                if (await _tracker.TryStartSessionAsync(game))
                {
                    StatusMessage = "Session tracking started.";
                    return;
                }
            }

            StatusMessage = "The game started but its process was not detected, so no session is being tracked.";
        });
    }

    [RelayCommand]
    private async Task TrackRunningGameAsync()
    {
        if (SelectedGame is null)
        {
            ErrorMessage = "Select the game that is currently running.";
            return;
        }

        await RunAsync("Looking for the game process…", async () =>
        {
            var started = await _tracker.TryStartSessionAsync(SelectedGame);
            if (!started)
            {
                ErrorMessage = "That game is not running. Start it first, or launch it from here.";
                return;
            }

            StatusMessage = "Session tracking started.";
        });
    }

    [RelayCommand]
    private async Task EndTrackingAsync()
    {
        await RunAsync("Ending session…", async () =>
        {
            await _tracker.EndSessionAsync();
            IsTracking = false;
            ActiveSessionText = "No game session is being tracked";
        });
    }
}
