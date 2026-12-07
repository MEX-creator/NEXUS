using System.Security.Principal;
using NEXUS.Core.Interfaces;

namespace NEXUS.Infrastructure;

/// <summary>
/// Detects whether the current process is elevated. NEXUS runs unelevated by default and
/// reports precisely which operations need a separate elevated action.
/// </summary>
public sealed class PrivilegeService : IPrivilegeService
{
    public PrivilegeService()
    {
        IsElevated = CheckElevated();
        ElevationHint = IsElevated
            ? "Running elevated. Privileged operations are available."
            : "Running as a standard user. Machine-wide startup entries, protected cleanup locations and driver changes require an elevated run.";
    }

    public bool IsElevated { get; }

    public string ElevationHint { get; }

    private static bool CheckElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
