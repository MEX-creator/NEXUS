using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Configuration;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

public sealed record DnsRow(string Host, string Latency, string Addresses, string Status, string Severity);

public sealed record AdapterRow(string Name, string Type, string Status, string Speed, string Address);

/// <summary>
/// Network diagnostics: continuous latency sampling, DNS checks, adapter information and a
/// measured direct-versus-relay comparison. The relay list is user supplied; NEXUS ships no
/// relay infrastructure and never claims an unmeasured improvement.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The token source is cancelled and disposed whenever a comparison is replaced; the view model is an application-lifetime singleton, so the final instance has no earlier disposal point.")]
public sealed partial class NetworkViewModel : ViewModelBase
{
    private readonly INetworkDiagnostics _diagnostics;
    private readonly ILatencyMonitor _latency;
    private readonly IRouteEvaluator _routeEvaluator;
    private readonly IProfileStore _profiles;
    private readonly TelemetryService _telemetry;
    private readonly DialogService _dialogs;
    private readonly UiDispatcher _ui;
    private readonly ISettingsStore _settings;
    private readonly IHistoryStore _history;

    private CancellationTokenSource? _compareCts;
    private bool _initialized;

    [ObservableProperty] private ProbeTarget? _selectedTarget;
    [ObservableProperty] private RelayEndpoint? _selectedRelay;
    [ObservableProperty] private bool _isMonitoring;
    [ObservableProperty] private string _monitorStateText = "Not monitoring";
    [ObservableProperty] private string _latencyText = "—";
    [ObservableProperty] private string _jitterText = "—";
    [ObservableProperty] private string _lossText = "—";
    [ObservableProperty] private string _sampleCountText = "0 samples";
    [ObservableProperty] private IReadOnlyList<double> _chartValues = [];
    [ObservableProperty] private string _localAddress = "—";
    [ObservableProperty] private string _publicAddress = "—";
    [ObservableProperty] private string _gateway = "—";
    [ObservableProperty] private string _dnsServers = "—";
    [ObservableProperty] private string _routeHeadline = "No comparison run";
    [ObservableProperty] private string _routeDetail = "Choose a target and a relay endpoint, then run a comparison. Results are based only on measured round trips.";
    [ObservableProperty] private string _routeSeverity = "Unknown";
    [ObservableProperty] private bool _isComparing;
    [ObservableProperty] private string _newRelayName = string.Empty;
    [ObservableProperty] private string _newRelayHost = string.Empty;
    [ObservableProperty] private string _newRelayPort = "51820";
    [ObservableProperty] private int _compareSeconds = 15;

    public bool CanStartMonitoring => !IsMonitoring && !IsBusy;

    public bool CanStopMonitoring => IsMonitoring && !IsBusy;

    public ObservableCollection<ProbeTarget> Targets { get; } = [];

    public ObservableCollection<RelayEndpoint> Relays { get; } = [];

    public ObservableCollection<DnsRow> DnsResults { get; } = [];

    public ObservableCollection<AdapterRow> Adapters { get; } = [];

    public NetworkViewModel(
        INetworkDiagnostics diagnostics,
        ILatencyMonitor latency,
        IRouteEvaluator routeEvaluator,
        IProfileStore profiles,
        TelemetryService telemetry,
        DialogService dialogs,
        ISettingsStore settings,
        IHistoryStore history,
        UiDispatcher ui)
    {
        _diagnostics = diagnostics;
        _latency = latency;
        _routeEvaluator = routeEvaluator;
        _profiles = profiles;
        _telemetry = telemetry;
        _dialogs = dialogs;
        _settings = settings;
        _history = history;
        _ui = ui;

        _telemetry.QualityUpdated += OnQualityUpdated;
        _telemetry.SnapshotUpdated += OnSnapshotUpdated;
    }

    partial void OnIsMonitoringChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanStopMonitoring));
    }

    protected override void OnBusyStateChanged()
    {
        OnPropertyChanged(nameof(CanStartMonitoring));
        OnPropertyChanged(nameof(CanStopMonitoring));
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await RunAsync("Loading network information…", LoadAsync);
    }

    private async Task LoadAsync()
    {
        var gateway = await _diagnostics.GetDefaultGatewayAsync();
        Gateway = gateway ?? "No gateway reachable";

        Targets.Clear();

        if (gateway is not null)
        {
            Targets.Add(new ProbeTarget("gateway", "Local gateway", gateway, null, ProbeTransport.Icmp));
        }

        foreach (var target in ProbeCatalog.InternetTargets.Concat(ProbeCatalog.ServiceTargets))
        {
            Targets.Add(target);
        }

        try
        {
            foreach (var stored in await _profiles.GetProbeTargetsAsync())
            {
                if (Targets.All(t => !t.Id.Equals(stored.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    Targets.Add(stored);
                }
            }
        }
        catch (Exception)
        {
            // Custom targets are optional; the built-in list is still usable.
        }

        // The shared monitor samples the target built from Settings, whose id is "primary" and is not
        // in the catalogue. Matching on the id alone therefore failed and the selector showed the
        // first entry (the gateway) while a different endpoint was being measured. Match on the
        // endpoint instead, and add the active target when the catalogue has no equivalent.
        var active = _latency.Target;
        SelectedTarget = active is null
            ? Targets.FirstOrDefault()
            : Targets.FirstOrDefault(t => IsSameEndpoint(t, active)) ?? AddActiveTarget(active);

        await ReloadRelaysAsync();

        var identity = await _diagnostics.GetNetworkIdentityAsync();
        LocalAddress = identity.LocalIpAddress ?? "Not assigned";
        PublicAddress = identity.PublicIpAddress ?? "Unavailable";
        DnsServers = identity.DnsServers ?? "Not configured";

        ApplyAdapters(_telemetry.Latest);
        IsMonitoring = _latency.IsRunning;
        ApplyQuality(_latency.Quality);
    }

    private static bool IsSameEndpoint(ProbeTarget candidate, ProbeTarget active) =>
        candidate.Transport == active.Transport &&
        candidate.Port == active.Port &&
        candidate.Host.Equals(active.Host, StringComparison.OrdinalIgnoreCase);

    private ProbeTarget AddActiveTarget(ProbeTarget active)
    {
        Targets.Insert(0, active);
        return active;
    }

    private async Task ReloadRelaysAsync()
    {
        Relays.Clear();
        foreach (var relay in await _profiles.GetRelayEndpointsAsync())
        {
            Relays.Add(relay);
        }

        SelectedRelay ??= Relays.FirstOrDefault();
    }

    private void OnQualityUpdated(object? sender, LinkQuality quality) => _ui.Post(() =>
    {
        ApplyQuality(quality);
        if (_latency.Target is not null)
        {
            IsMonitoring = _latency.IsRunning;
        }
    });

    private void ApplyQuality(LinkQuality quality)
    {
        LatencyText = Display.Milliseconds(quality.LatestMs);
        JitterText = Display.Milliseconds(quality.JitterMs);
        LossText = Display.Percent(quality.PacketLossPercent, 1);
        SampleCountText = quality.HasSamples
            ? $"{quality.SampleCount} samples · {(quality.FailureCount > 0 ? $"{quality.FailureCount} lost" : "no loss")}"
            : "No samples yet";

        ChartValues = _latency.Samples
            .Where(s => s.Succeeded)
            .TakeLast(80)
            .Select(s => s.RoundTripMs!.Value)
            .ToList();

        MonitorStateText = IsMonitoring
            ? quality.HasSamples
                ? $"Monitoring {_latency.Target?.DisplayEndpoint}"
                : $"Monitoring {_latency.Target?.DisplayEndpoint} — waiting for replies"
            : "Not monitoring";
    }

    private void OnSnapshotUpdated(object? sender, SystemSnapshot snapshot) => _ui.Post(() => ApplyAdapters(snapshot));

    private void ApplyAdapters(SystemSnapshot snapshot)
    {
        if (snapshot.Adapters.Count == 0)
        {
            return;
        }

        Adapters.Clear();
        foreach (var adapter in snapshot.Adapters.Where(a => !a.IsLoopback))
        {
            var address = adapter.Ipv4Addresses.FirstOrDefault() ?? adapter.Ipv6Addresses.FirstOrDefault() ?? "No address";
            Adapters.Add(new AdapterRow(
                adapter.Name,
                adapter.Type,
                adapter.Status,
                Display.BitsPerSecond(adapter.SpeedBps),
                address));
        }
    }

    [RelayCommand]
    private async Task StartMonitorAsync()
    {
        if (SelectedTarget is null)
        {
            ErrorMessage = "Select a measurement target first.";
            return;
        }

        await RunAsync($"Measuring {SelectedTarget.DisplayEndpoint}…", async () =>
        {
            var interval = TimeSpan.FromSeconds(_settings.Load().MonitorIntervalSeconds);
            await _latency.StartAsync(SelectedTarget, interval);
            IsMonitoring = true;
            MonitorStateText = $"Monitoring {SelectedTarget.DisplayEndpoint}";
            await _history.RecordOperationAsync("Network", "Start monitoring", SelectedTarget.DisplayEndpoint, OperationOutcome.Success);
        });
    }

    [RelayCommand]
    private async Task StopMonitorAsync()
    {
        await RunAsync("Stopping monitor…", async () =>
        {
            await _latency.StopAsync();
            IsMonitoring = false;
            MonitorStateText = "Not monitoring";
        });
    }

    [RelayCommand]
    private async Task RunDnsDiagnosticsAsync()
    {
        await RunAsync("Resolving host names…", async () =>
        {
            var hosts = ProbeCatalog.DnsHosts.ToList();
            if (SelectedTarget is not null && !hosts.Contains(SelectedTarget.Host))
            {
                hosts.Insert(0, SelectedTarget.Host);
            }

            DnsResults.Clear();
            foreach (var host in hosts)
            {
                var result = await _diagnostics.ResolveAsync(host);
                DnsResults.Add(new DnsRow(
                    host,
                    result.ResolveMs is null ? "—" : Display.Milliseconds(result.ResolveMs),
                    result.Success ? string.Join(", ", result.Addresses.Take(3)) : "—",
                    result.Success ? "Resolved" : result.Error ?? "Failed",
                    result.Success ? "Ok" : "Attention"));
            }
        });
    }

    [RelayCommand]
    private async Task RefreshIdentityAsync()
    {
        await RunAsync("Refreshing network identity…", async () =>
        {
            var identity = await _diagnostics.GetNetworkIdentityAsync();
            LocalAddress = identity.LocalIpAddress ?? "Not assigned";
            PublicAddress = identity.PublicIpAddress ?? "Unavailable";
            DnsServers = identity.DnsServers ?? "Not configured";
            Gateway = identity.Gateway ?? "No gateway reachable";
        });
    }

    [RelayCommand]
    private async Task CompareRouteAsync()
    {
        if (SelectedTarget is null || SelectedRelay is null)
        {
            ErrorMessage = "Select both a measurement target and a relay endpoint.";
            return;
        }

        _compareCts?.Dispose();
        _compareCts = new CancellationTokenSource();
        IsComparing = true;
        ErrorMessage = null;
        RouteHeadline = "Measuring both paths…";
        RouteDetail = $"Sampling {SelectedTarget.DisplayEndpoint} and {SelectedRelay.Host}:{SelectedRelay.Port} for {CompareSeconds} seconds.";

        try
        {
            var progress = new Progress<RouteComparison>(partial => ApplyComparison(partial, isFinal: false));
            var result = await _routeEvaluator.CompareAsync(
                SelectedTarget,
                SelectedRelay,
                TimeSpan.FromSeconds(Math.Clamp(CompareSeconds, 5, 60)),
                progress,
                _compareCts.Token);

            ApplyComparison(result, isFinal: true);
            await _history.RecordOperationAsync(
                "Network",
                "Route comparison",
                $"{SelectedTarget.DisplayEndpoint} vs relay {SelectedRelay.Name}: {result.Verdict}",
                OperationOutcome.Success);
        }
        catch (OperationCanceledException)
        {
            RouteHeadline = "Comparison cancelled";
            RouteDetail = "No recommendation was produced because the measurement did not complete.";
            RouteSeverity = "Unknown";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            RouteHeadline = "Comparison failed";
            RouteDetail = ex.Message;
            RouteSeverity = "Attention";
        }
        finally
        {
            IsComparing = false;
        }
    }

    [RelayCommand]
    private void CancelCompare() => _compareCts?.Cancel();

    private void ApplyComparison(RouteComparison comparison, bool isFinal)
    {
        RouteSeverity = comparison.Verdict.ToString();
        RouteHeadline = comparison.Verdict switch
        {
            RouteVerdict.AcceleratedPreferred => "Relay measured faster",
            RouteVerdict.DirectPreferred => "Direct connection preferred",
            RouteVerdict.Equivalent => "No meaningful difference",
            _ => isFinal ? "Not enough data" : "Measuring…"
        };

        var direct = $"Direct: avg {Display.Milliseconds(comparison.Direct.AverageMs)}, loss {Display.Percent(comparison.Direct.PacketLossPercent, 1)}";
        var relay = $"Relay: avg {Display.Milliseconds(comparison.Accelerated.AverageMs)}, loss {Display.Percent(comparison.Accelerated.PacketLossPercent, 1)}";
        RouteDetail = $"{comparison.Explanation}\n{direct} · {relay}";
    }

    [RelayCommand]
    private async Task AddRelayAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRelayHost) || !int.TryParse(NewRelayPort, out var port) || port is < 1 or > 65535)
        {
            ErrorMessage = "Enter a host name or address and a port between 1 and 65535.";
            return;
        }

        var name = string.IsNullOrWhiteSpace(NewRelayName) ? NewRelayHost : NewRelayName.Trim();
        var endpoint = new RelayEndpoint(
            Guid.NewGuid().ToString("N")[..10],
            name,
            NewRelayHost.Trim(),
            port,
            ProbeTransport.Tcp,
            null,
            true);

        await RunAsync("Saving relay endpoint…", async () =>
        {
            await _profiles.SaveRelayEndpointAsync(endpoint);
            await ReloadRelaysAsync();
            SelectedRelay = Relays.FirstOrDefault(r => r.Id == endpoint.Id);
            NewRelayName = string.Empty;
            NewRelayHost = string.Empty;
            StatusMessage = $"Added relay endpoint '{name}'. It is a measurement target only.";
        });
    }

    [RelayCommand]
    private async Task RemoveRelayAsync(RelayEndpoint? relay)
    {
        if (relay is null)
        {
            return;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            "Remove relay endpoint?",
            $"'{relay.Name}' will be removed from the list. No network configuration is changed.",
            "Remove");

        if (!confirmed)
        {
            return;
        }

        await RunAsync("Removing relay endpoint…", async () =>
        {
            await _profiles.DeleteRelayEndpointAsync(relay.Id);
            await ReloadRelaysAsync();
        });
    }
}
