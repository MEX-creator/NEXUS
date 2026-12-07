namespace NEXUS.Windows.Software;

/// <summary>
/// Splits a registered Windows command line into an executable and its arguments.
/// Registered uninstall and startup commands are quoted with the rules used by
/// <c>CommandLineToArgvW</c>: a leading quoted path, or the text up to the first space.
/// </summary>
public static class CommandLine
{
    public sealed record Parsed(string Executable, string Arguments);

    public static Parsed Parse(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return new Parsed(string.Empty, string.Empty);
        }

        var text = commandLine.Trim();

        if (text[0] == '"')
        {
            var closing = text.IndexOf('"', 1);
            if (closing > 0)
            {
                var quoted = text[1..closing];
                var remainder = text[(closing + 1)..].TrimStart();
                return new Parsed(quoted, remainder);
            }

            // Unterminated quote: treat the rest as the executable.
            return new Parsed(text[1..].Trim(), string.Empty);
        }

        // An unquoted command can still contain a full path with spaces, but Windows itself
        // resolves only the first token, so match that behaviour.
        var firstSpace = text.IndexOf(' ');
        return firstSpace < 0
            ? new Parsed(text, string.Empty)
            : new Parsed(text[..firstSpace], text[(firstSpace + 1)..].Trim());
    }

    /// <summary>Returns the executable path portion of a command line, if one can be found.</summary>
    public static string? ExtractExecutable(string commandLine)
    {
        var parsed = Parse(commandLine);
        return string.IsNullOrWhiteSpace(parsed.Executable) ? null : parsed.Executable;
    }

    /// <summary>Expands environment variables and strips surrounding quotes from a path.</summary>
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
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
