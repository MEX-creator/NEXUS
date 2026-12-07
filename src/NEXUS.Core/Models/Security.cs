namespace NEXUS.Core.Models;

public enum FindingSeverity
{
    Info,
    Recommendation,
    Warning,
    Critical
}

public enum FindingState
{
    Ok,
    Attention,
    Unknown,
    Unavailable
}

/// <summary>
/// A read-only security or privacy observation. NEXUS reports; it does not silently change
/// security configuration. <paramref name="SettingsUri"/> lets the UI open the relevant
/// Windows settings page for the user to act on.
/// </summary>
public sealed record SecurityFinding(
    string Id,
    string Category,
    string Title,
    string Detail,
    FindingSeverity Severity,
    FindingState State,
    string? RecommendedAction = null,
    string? SettingsUri = null,
    string? Evidence = null);

public sealed record SecurityReport(IReadOnlyList<SecurityFinding> Findings, DateTimeOffset GeneratedAt)
{
    public int AttentionCount => Findings.Count(f => f.State == FindingState.Attention);

    public int CriticalCount => Findings.Count(f => f.Severity == FindingSeverity.Critical && f.State != FindingState.Ok);

    public int OkCount => Findings.Count(f => f.State == FindingState.Ok);

    public int UnavailableCount => Findings.Count(f => f.State == FindingState.Unavailable);
}

/// <summary>
/// A read-only privacy setting. <paramref name="IsKnown"/> is false when the registry key is
/// absent, in which case the Windows default applies and no judgement is made.
/// </summary>
public sealed record PrivacyCheck(
    string Id,
    string Name,
    string Description,
    string? CurrentValue,
    bool IsPrivate,
    bool IsKnown,
    string SettingsUri);
