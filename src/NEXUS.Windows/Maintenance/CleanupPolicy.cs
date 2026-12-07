namespace NEXUS.Windows.Maintenance;

/// <summary>
/// Decides whether a path may be handed to the shell for removal. This is deliberately
/// conservative and independent of the scanner so it can be unit tested exhaustively:
/// a path is only approved when it is a fully qualified child of an approved root and does
/// not resolve into any protected system or personal location.
/// </summary>
public sealed class CleanupPolicy
{
    private readonly IReadOnlyList<string> _protectedRoots;
    private readonly IReadOnlyList<string> _allowedExceptions;

    public CleanupPolicy(IEnumerable<string> protectedRoots)
        : this(protectedRoots, Array.Empty<string>())
    {
    }

    /// <param name="protectedRoots">Locations whose contents must never be removed.</param>
    /// <param name="allowedExceptions">Well-known cache folders inside a protected root that are
    /// explicitly permitted (for example the Windows temporary folder).</param>
    public CleanupPolicy(IEnumerable<string> protectedRoots, IEnumerable<string> allowedExceptions)
    {
        ArgumentNullException.ThrowIfNull(protectedRoots);
        ArgumentNullException.ThrowIfNull(allowedExceptions);
        _protectedRoots = protectedRoots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(NormalizeRoot)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _allowedExceptions = allowedExceptions
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(NormalizeRoot)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Builds the policy from the actual machine layout.</summary>
    public static CleanupPolicy CreateDefault()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var systemDrive = Path.GetPathRoot(windows) ?? "C:\\";

        var roots = new List<string>
        {
            windows,
            programFiles,
            programFilesX86,
            Path.Combine(programData, "Microsoft"),
            systemDrive,
            Path.Combine(systemDrive, "$Recycle.Bin"),
            Path.Combine(profile, "Documents"),
            Path.Combine(profile, "Desktop"),
            Path.Combine(profile, "Downloads"),
            Path.Combine(profile, "Pictures"),
            Path.Combine(profile, "Videos"),
            Path.Combine(profile, "Music"),
            Path.Combine(profile, "OneDrive"),
            Path.Combine(profile, ".ssh"),
        };

        // The Windows directory is protected, but its own temp and update caches are legitimate
        // cleanup targets, so they are listed as narrow, explicit exceptions.
        var exceptions = new[]
        {
            Path.Combine(windows, "Temp"),
            Path.Combine(windows, @"SoftwareDistribution\Download")
        };

        return new CleanupPolicy(roots, exceptions);
    }

    public IReadOnlyList<string> ProtectedRoots => _protectedRoots;

    /// <summary>
    /// Returns null when the path is approved for deletion, otherwise a human-readable reason.
    /// </summary>
    public string? Validate(string path, string? requiredRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Empty path.";
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return "Path is not absolute.";
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Path could not be normalised.";
        }

        if (string.IsNullOrWhiteSpace(requiredRoot))
        {
            return "Path is not associated with a known cleanup location.";
        }

        string root;
        try
        {
            root = Path.GetFullPath(requiredRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "Cleanup root could not be normalised.";
        }

        if (IsSamePath(full, root))
        {
            return "The cleanup root itself is never removed.";
        }

        if (!IsUnder(full, root))
        {
            return "Path is outside its declared cleanup location.";
        }

        var isExcepted = _allowedExceptions.Any(exception => IsUnder(full, exception));

        foreach (var protectedRoot in _protectedRoots)
        {
            if (isExcepted)
            {
                break;
            }

            if (IsSamePath(full, protectedRoot))
            {
                return "Path is a protected system location.";
            }

            // Program Files / Windows are protected entirely; personal folders protect children.
            if (IsUnder(full, protectedRoot) && RequiresStrictProtection(protectedRoot))
            {
                return "Path is inside a protected system or personal location.";
            }
        }

        try
        {
            var attributes = File.GetAttributes(full);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return "Path is a link or junction and is not followed.";
            }

            if (attributes.HasFlag(FileAttributes.System))
            {
                return "Path is marked as a system file.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A missing path is not a safety problem; the scanner simply has nothing to delete.
            if (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                return "Path attributes could not be verified.";
            }
        }

        return null;
    }

    /// <summary>True when <paramref name="path"/> is inside <paramref name="root"/> (not equal to it).</summary>
    public static bool IsUnder(string path, string root)
    {
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSamePath(string left, string right) =>
        string.Equals(
            TrimSeparator(left),
            TrimSeparator(right),
            StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparator(string value) =>
        value.Length > 3 ? value.TrimEnd(Path.DirectorySeparatorChar) : value;

    private static bool RequiresStrictProtection(string root)
    {
        // A drive root such as "C:\" protects nothing on its own (everything would match);
        // protection for system folders comes from their specific entries instead.
        var trimmed = TrimSeparator(root);
        return trimmed.Length > 3;
    }

    private static string NormalizeRoot(string value)
    {
        var expanded = Environment.ExpandEnvironmentVariables(value);
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return expanded;
        }
    }
}
