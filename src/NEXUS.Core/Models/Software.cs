namespace NEXUS.Core.Models;

public enum ProgramArchitecture
{
    X86,
    X64,
    Arm64,
    Neutral,
    Unknown
}

public enum InstallScope
{
    Machine,
    User
}

/// <summary>
/// An entry from the Windows "Apps &amp; features" registry. Nothing here is inferred:
/// every field comes from the uninstall key itself.
/// </summary>
public sealed record InstalledProgram(
    string Id,
    string Name,
    string? Version,
    string? Publisher,
    DateOnly? InstallDate,
    long? EstimatedSizeBytes,
    ProgramArchitecture Architecture,
    InstallScope Scope,
    string? InstallLocation,
    string? UninstallCommand,
    string? QuietUninstallCommand,
    string? RegistryKeyPath,
    string? ProductCode,
    bool IsMsi)
{
    public bool HasUninstaller => !string.IsNullOrWhiteSpace(UninstallCommand);
}

public sealed record UninstallLaunchResult(bool Started, string? Method, string? Error);

public enum LeftoverKind
{
    Folder,
    RegistryKey
}

public enum LeftoverConfidence
{
    Low,
    Medium,
    High
}

/// <summary>
/// A possible remnant of an uninstalled application. Confidence reflects the strength of the
/// evidence (recorded install path &gt; matching publisher key &gt; name-only match).
/// Name-only matches are never offered for deletion.
/// </summary>
public sealed record LeftoverItem(
    LeftoverKind Kind,
    string Path,
    long? SizeBytes,
    bool Exists,
    string Evidence,
    LeftoverConfidence Confidence)
{
    public bool IsSafeToOffer => Exists && Confidence >= LeftoverConfidence.Medium;
}
