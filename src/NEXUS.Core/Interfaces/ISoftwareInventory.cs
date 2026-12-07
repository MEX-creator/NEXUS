using NEXUS.Core.Models;

namespace NEXUS.Core.Interfaces;

public interface ISoftwareInventory
{
    /// <summary>Reads installed applications from the Windows uninstall registry views.</summary>
    Task<IReadOnlyList<InstalledProgram>> GetInstalledAsync(CancellationToken cancellationToken = default);
}

public interface IUninstallService
{
    /// <summary>Launches the application's own uninstaller. The user sees and drives it.</summary>
    Task<UninstallLaunchResult> LaunchUninstallAsync(InstalledProgram program, CancellationToken cancellationToken = default);

    /// <summary>
    /// Looks for remnants after removal. Only evidence-backed matches are returned and
    /// name-only matches are downgraded to low confidence.
    /// </summary>
    Task<IReadOnlyList<LeftoverItem>> FindLeftoversAsync(InstalledProgram program, CancellationToken cancellationToken = default);
}
