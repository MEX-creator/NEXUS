using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NEXUS.App.Services;
using NEXUS.Core.Formatting;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.App.ViewModels;

/// <summary>
/// Read-only security and privacy reporting. Every finding links to the Windows settings page
/// where the user can act; NEXUS never changes Defender, firewall or update configuration.
/// </summary>
public sealed partial class SecurityViewModel : ViewModelBase
{
    private readonly ISecurityAudit _audit;
    private readonly IPrivilegeService _privileges;
    private bool _loaded;

    [ObservableProperty] private string _summaryText = "Audit not run yet";
    [ObservableProperty] private string _lastAuditText = "—";
    [ObservableProperty] private string _severitySummary = "Unknown";

    public ObservableCollection<SecurityFinding> Findings { get; } = [];

    public ObservableCollection<PrivacyCheck> PrivacyChecks { get; } = [];

    public SecurityViewModel(ISecurityAudit audit, IPrivilegeService privileges)
    {
        _audit = audit;
        _privileges = privileges;
    }

    public async Task InitializeAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        foreach (var check in _audit.GetPrivacyChecks())
        {
            PrivacyChecks.Add(check);
        }

        await RunAuditAsync();
    }

    [RelayCommand]
    private async Task RunAuditAsync()
    {
        await RunAsync("Reading Windows security status…", async () =>
        {
            var report = await _audit.AuditAsync();
            Findings.Clear();

            foreach (var finding in report.Findings
                .OrderByDescending(f => f.Severity)
                .ThenBy(f => f.Category))
            {
                Findings.Add(finding);
            }

            SummaryText =
                $"{report.OkCount} checks passed · {report.AttentionCount} need attention · {report.UnavailableCount} unavailable";
            SeveritySummary = report.CriticalCount > 0
                ? "Critical"
                : report.AttentionCount > 0 ? "Attention" : "Ok";
            LastAuditText = Display.Date(report.GeneratedAt);

            if (!_privileges.IsElevated)
            {
                StatusMessage = "Some checks may be limited for a standard user; run elevated for full detail.";
            }
        });
    }

    [RelayCommand]
    private async Task OpenSettingAsync(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return;
        }

        var opened = await DialogService.OpenExternalAsync(uri);
        if (!opened)
        {
            ErrorMessage = $"Windows could not open '{uri}'.";
        }
    }
}
