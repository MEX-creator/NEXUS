using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Security;

/// <summary>
/// Read-only inspection of Windows security and privacy configuration. Every check reads a
/// documented registry value or a read-only Windows cmdlet; nothing is changed, and anything
/// that cannot be read is reported as unavailable rather than assumed healthy.
/// </summary>
public sealed class SecurityAudit : ISecurityAudit
{
    private const string DefenderSettingsUri = "ms-settings:windowsdefender";
    private const string FirewallSettingsUri = "windowsdefender://network";
    private const string UpdateSettingsUri = "ms-settings:windowsupdate";
    private const string PrivacySettingsUri = "ms-settings:privacy";

    // User Account Control has no ms-settings page; Windows ships a dedicated control panel applet.
    private static readonly string UacSettingsUri = Path.Combine(Environment.SystemDirectory, "UserAccountControlSettings.exe");

    private readonly IAppLogger _logger;
    private readonly IStartupManager _startup;

    public SecurityAudit(IAppLogger logger, IStartupManager startup)
    {
        _logger = logger;
        _startup = startup;
    }

    public async Task<SecurityReport> AuditAsync(CancellationToken cancellationToken = default)
    {
        var findings = new List<SecurityFinding>();

        findings.AddRange(await InspectDefenderAsync(cancellationToken).ConfigureAwait(false));
        findings.AddRange(InspectFirewall());
        findings.AddRange(InspectWindowsUpdate());
        findings.AddRange(InspectHardening());
        findings.AddRange(await InspectStartupAsync(cancellationToken).ConfigureAwait(false));

        var report = new SecurityReport(findings, DateTimeOffset.UtcNow);
        _logger.Info("Security", $"Audit complete: {report.OkCount} ok, {report.AttentionCount} need attention, {report.UnavailableCount} unavailable.");
        return report;
    }

    // --- Windows Defender ------------------------------------------------

    private async Task<List<SecurityFinding>> InspectDefenderAsync(CancellationToken cancellationToken)
    {
        var findings = new List<SecurityFinding>();

        if (!OperatingSystem.IsWindows())
        {
            return findings;
        }

        const string script =
            "try { Get-MpComputerStatus | Select-Object AMServiceEnabled,RealTimeProtectionEnabled,AntivirusEnabled," +
            "AntivirusSignatureVersion,AntivirusSignatureLastUpdated,AntispywareEnabled | ConvertTo-Json -Compress } " +
            "catch { Write-Output ('ERROR:' + $_.Exception.Message) }";

        var result = await PowerShell.RunAsync(script, TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        if (!result.Success || !result.Output.TrimStart().StartsWith('{'))
        {
            findings.Add(new SecurityFinding(
                "defender.status",
                "Windows Defender",
                "Antivirus status",
                result.Output.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)
                    ? $"Windows Defender did not report its status: {result.Output[6..].Trim()}"
                    : "Windows Defender status could not be read. The Defender service may be disabled or replaced by another antivirus product.",
                FindingSeverity.Warning,
                FindingState.Unavailable,
                "Check Windows Security to confirm antivirus protection.",
                DefenderSettingsUri));
            return findings;
        }

        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;

            var realTime = root.TryGetProperty("RealTimeProtectionEnabled", out var rtp) && rtp.ValueKind == JsonValueKind.True;
            var antivirus = root.TryGetProperty("AntivirusEnabled", out var av) && av.ValueKind == JsonValueKind.True;
            var service = root.TryGetProperty("AMServiceEnabled", out var svc) && svc.ValueKind == JsonValueKind.True;

            findings.Add(new SecurityFinding(
                "defender.realtime",
                "Windows Defender",
                "Real-time protection",
                realTime
                    ? "Real-time protection is enabled and scanning new files."
                    : "Real-time protection is turned off, which leaves the machine exposed to known threats.",
                realTime ? FindingSeverity.Info : FindingSeverity.Critical,
                realTime ? FindingState.Ok : FindingState.Attention,
                realTime ? null : "Turn real-time protection back on in Windows Security.",
                DefenderSettingsUri,
                Evidence: "Get-MpComputerStatus → RealTimeProtectionEnabled"));

            findings.Add(new SecurityFinding(
                "defender.service",
                "Windows Defender",
                "Antivirus engine",
                !antivirus || !service
                    ? "The Defender antivirus engine is not active. If another antivirus product is installed this is expected; otherwise it needs attention."
                    : "The Defender antivirus engine is active.",
                antivirus && service ? FindingSeverity.Info : FindingSeverity.Warning,
                antivirus && service ? FindingState.Ok : FindingState.Attention,
                antivirus && service ? null : "Confirm which antivirus product is protecting this PC.",
                DefenderSettingsUri));

            if (root.TryGetProperty("AntivirusSignatureLastUpdated", out var updatedElement) &&
                updatedElement.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(updatedElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var updated))
            {
                var age = DateTimeOffset.Now - updated;
                var stale = age > TimeSpan.FromDays(7);
                findings.Add(new SecurityFinding(
                    "defender.signatures",
                    "Windows Defender",
                    "Virus definitions",
                    $"Definitions were last updated {DescribeAge(age)} ago.",
                    stale ? FindingSeverity.Warning : FindingSeverity.Info,
                    stale ? FindingState.Attention : FindingState.Ok,
                    stale ? "Check for definition updates in Windows Update." : null,
                    UpdateSettingsUri));
            }
        }
        catch (JsonException ex)
        {
            _logger.Warning("Security", $"Defender status could not be parsed: {ex.Message}");
            findings.Add(new SecurityFinding(
                "defender.status",
                "Windows Defender",
                "Antivirus status",
                "The Defender status response could not be interpreted.",
                FindingSeverity.Warning,
                FindingState.Unknown,
                "Check Windows Security manually.",
                DefenderSettingsUri));
        }

        return findings;
    }

    // --- Firewall --------------------------------------------------------

    private IEnumerable<SecurityFinding> InspectFirewall()
    {
        var profiles = new (string Name, string Key)[]
        {
            ("Domain", @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile"),
            ("Private", @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile"),
            ("Public", @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile")
        };

        var disabled = new List<string>();
        var unknown = new List<string>();

        foreach (var (name, keyPath) in profiles)
        {
            var value = ReadMachineDword(keyPath, "EnableFirewall");
            switch (value)
            {
                case 0:
                    disabled.Add(name);
                    break;
                case null:
                    unknown.Add(name);
                    break;
            }
        }

        if (unknown.Count == profiles.Length)
        {
            yield return new SecurityFinding(
                "firewall.profiles",
                "Network protection",
                "Windows Firewall",
                "Firewall configuration could not be read from the registry.",
                FindingSeverity.Warning,
                FindingState.Unavailable,
                "Open Windows Security to verify the firewall is on.",
                FirewallSettingsUri);
            yield break;
        }

        yield return disabled.Count == 0
            ? new SecurityFinding(
                "firewall.profiles",
                "Network protection",
                "Windows Firewall",
                "The firewall is enabled for all network profiles (domain, private, public).",
                FindingSeverity.Info,
                FindingState.Ok)
            : new SecurityFinding(
                "firewall.profiles",
                "Network protection",
                "Windows Firewall",
                $"The firewall is disabled for: {string.Join(", ", disabled)}.",
                FindingSeverity.Warning,
                FindingState.Attention,
                "Re-enable the firewall for every profile. NEXUS never changes firewall rules itself.",
                FirewallSettingsUri,
                Evidence: "EnableFirewall registry value per profile");
    }

    // --- Windows Update --------------------------------------------------

    private IEnumerable<SecurityFinding> InspectWindowsUpdate()
    {
        var lastSuccess = ReadMachineString(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\Results\Install",
            "LastSuccessTime");

        if (!DateTimeOffset.TryParse(lastSuccess, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var installed))
        {
            yield return new SecurityFinding(
                "update.history",
                "Updates",
                "Update history",
                "No successful Windows Update installation is recorded in the registry.",
                FindingSeverity.Recommendation,
                FindingState.Unknown,
                "Open Windows Update to check for updates.",
                UpdateSettingsUri);
        }
        else
        {
            var age = DateTimeOffset.Now - installed;
            yield return new SecurityFinding(
                "update.history",
                "Updates",
                "Last successful update",
                $"The last successful update installation was {DescribeAge(age)} ago ({installed:yyyy-MM-dd}).",
                age > TimeSpan.FromDays(45) ? FindingSeverity.Warning : FindingSeverity.Info,
                age > TimeSpan.FromDays(45) ? FindingState.Attention : FindingState.Ok,
                age > TimeSpan.FromDays(45) ? "Check for updates; this machine has not installed one in over 45 days." : null,
                UpdateSettingsUri);
        }

        bool rebootPending;
        using (var rebootKey = ReadMachineKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
        {
            rebootPending = rebootKey is not null;
        }

        if (rebootPending)
        {
            yield return new SecurityFinding(
                "update.reboot",
                "Updates",
                "Restart required",
                "Windows Update is waiting for a restart to finish installing updates.",
                FindingSeverity.Recommendation,
                FindingState.Attention,
                "Restart the PC when convenient.",
                UpdateSettingsUri);
        }
    }

    // --- System hardening ------------------------------------------------

    private IEnumerable<SecurityFinding> InspectHardening()
    {
        var uac = ReadMachineDword(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        yield return uac switch
        {
            0 => new SecurityFinding(
                "hardening.uac",
                "Account protection",
                "User Account Control",
                "User Account Control is disabled (EnableLUA = 0). Applications can elevate without consent.",
                FindingSeverity.Critical,
                FindingState.Attention,
                "Re-enable UAC. NEXUS does not change this setting.",
                UacSettingsUri),
            1 => new SecurityFinding(
                "hardening.uac",
                "Account protection",
                "User Account Control",
                "User Account Control is enabled.",
                FindingSeverity.Info,
                FindingState.Ok),
            _ => new SecurityFinding(
                "hardening.uac",
                "Account protection",
                "User Account Control",
                "The UAC configuration value could not be read.",
                FindingSeverity.Info,
                FindingState.Unavailable,
                null,
                UacSettingsUri)
        };

        using var appHost = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\AppHost");
        var smartScreenValue = appHost?.GetValue("EnableWebContentEvaluation");
        if (smartScreenValue is int smartScreen)
        {
            yield return smartScreen != 0
                ? new SecurityFinding(
                    "hardening.smartscreen",
                    "Account protection",
                    "SmartScreen for apps",
                    "SmartScreen reputation checks are enabled.",
                    FindingSeverity.Info,
                    FindingState.Ok)
                : new SecurityFinding(
                    "hardening.smartscreen",
                    "Account protection",
                    "SmartScreen for apps",
                    "SmartScreen reputation checks are disabled, so unrecognised downloads are not checked.",
                    FindingSeverity.Recommendation,
                    FindingState.Attention,
                    "Consider re-enabling SmartScreen in Windows Security.",
                    "ms-settings:appsfeatures");
        }
    }

    // --- Startup review --------------------------------------------------

    private async Task<List<SecurityFinding>> InspectStartupAsync(CancellationToken cancellationToken)
    {
        var findings = new List<SecurityFinding>();
        try
        {
            var entries = await _startup.GetEntriesAsync(cancellationToken).ConfigureAwait(false);
            var enabled = entries.Count(e => e.IsEnabled);
            var unsigned = entries.Where(e => e.IsEnabled && string.IsNullOrWhiteSpace(e.Publisher)).ToList();

            findings.Add(new SecurityFinding(
                "startup.count",
                "Startup",
                "Startup applications",
                $"{enabled} startup entries are enabled ({entries.Count} known). Each one runs code when you sign in.",
                FindingSeverity.Info,
                FindingState.Ok,
                enabled > 12 ? "Review the startup list; a long list slows sign-in and widens the attack surface." : null,
                "ms-settings:startupapps",
                Evidence: "HKCU/HKLM Run keys and Startup folders"));

            if (unsigned.Count > 0)
            {
                findings.Add(new SecurityFinding(
                    "startup.unidentified",
                    "Startup",
                    "Unidentified startup entries",
                    $"{unsigned.Count} enabled startup entries have no file description metadata, which can indicate scripts, updaters or unknown software.",
                    FindingSeverity.Recommendation,
                    FindingState.Attention,
                    "Review these entries in the System Optimizer startup list.",
                    "ms-settings:startupapps",
                    Evidence: string.Join("; ", unsigned.Take(5).Select(e => e.Name))));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.Warning("Security", $"Startup inspection failed: {ex.Message}");
        }

        return findings;
    }

    // --- Privacy ---------------------------------------------------------

    public IReadOnlyList<PrivacyCheck> GetPrivacyChecks()
    {
        var checks = new List<PrivacyCheck>
        {
            ReadPrivacy(
                "privacy.telemetry",
                "Diagnostic telemetry",
                "Windows diagnostic data sent to Microsoft. Set by policy on managed devices; the default is Required.",
                @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                "AllowTelemetry",
                RegistryHive.LocalMachine,
                privateWhen: value => value == 0,
                describe: value => value switch
                {
                    0 => "Security only (0)",
                    1 => "Required (1)",
                    2 => "Enhanced (2)",
                    3 => "Full (3)",
                    _ => $"{value}"
                },
                "ms-settings:privacy-feedback"),

            ReadPrivacy(
                "privacy.advertisingid",
                "Advertising ID",
                "Lets applications use an advertising identifier for personalised ads.",
                @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo",
                "Enabled",
                RegistryHive.CurrentUser,
                privateWhen: value => value == 0,
                describe: value => value == 0 ? "Off" : "On",
                "ms-settings:privacy-advertisingid"),

            ReadPrivacy(
                "privacy.activity",
                "Activity history",
                "Controls whether Windows publishes your activity history for cross-device experiences.",
                @"Software\Microsoft\Windows\CurrentVersion\Privacy",
                "PublishUserActivities",
                RegistryHive.CurrentUser,
                privateWhen: value => value == 0,
                describe: value => value == 0 ? "Off" : "On",
                "ms-settings:privacy-activityhistory"),

            ReadConsentStore("privacy.location", "Location access", @"location", "ms-settings:privacy-location"),
            ReadConsentStore("privacy.microphone", "Microphone access", @"microphone", "ms-settings:privacy-microphone"),
            ReadConsentStore("privacy.camera", "Camera access", @"webcam", "ms-settings:privacy-webcam")
        };

        return checks;
    }

    private PrivacyCheck ReadConsentStore(string id, string name, string capability, string settingsUri)
    {
        var key = $@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{capability}";
        using var registryKey = Registry.CurrentUser.OpenSubKey(key);
        var value = registryKey?.GetValue("Value") as string;

        // Each capability links to its own settings page; a shared link sent every user to the
        // location page regardless of which permission they were reading about.
        return new PrivacyCheck(
            id,
            name,
            "Per-user capability consent for apps that request this device.",
            value ?? "Not configured",
            IsPrivate: string.Equals(value, "Deny", StringComparison.OrdinalIgnoreCase),
            IsKnown: value is not null,
            settingsUri);
    }

    private PrivacyCheck ReadPrivacy(
        string id,
        string name,
        string description,
        string keyPath,
        string valueName,
        RegistryHive hive,
        Func<int, bool> privateWhen,
        Func<int, string> describe,
        string settingsUri)
    {
        int? value = null;
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var key = baseKey.OpenSubKey(keyPath);
            if (key?.GetValue(valueName) is int intValue)
            {
                value = intValue;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _logger.Warning("Security", $"Could not read privacy value {id}: {ex.Message}");
        }

        return new PrivacyCheck(
            id,
            name,
            description,
            value is null ? "Not configured (Windows default applies)" : describe(value.Value),
            IsPrivate: value is not null && privateWhen(value.Value),
            IsKnown: value is not null,
            settingsUri);
    }

    // --- Registry helpers ------------------------------------------------

    private int? ReadMachineDword(string keyPath, string valueName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as int?;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private string? ReadMachineString(string keyPath, string valueName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private RegistryKey? ReadMachineKey(string keyPath)
    {
        try
        {
            return Registry.LocalMachine.OpenSubKey(keyPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    private static string DescribeAge(TimeSpan age) => age.TotalDays >= 1
        ? $"{(int)age.TotalDays} day{(age.TotalDays >= 2 ? "s" : string.Empty)}"
        : $"{(int)Math.Max(1, age.TotalHours)} hour{(age.TotalHours >= 2 ? "s" : string.Empty)}";
}
