using System.Management;
using System.Runtime.InteropServices;
using NEXUS.Core.Interfaces;

namespace NEXUS.Windows.Native;

/// <summary>
/// Thin wrapper over <see cref="ManagementObjectSearcher"/> that centralises timeouts and
/// disposal. WMI calls can block for a long time on a failing provider, so every query here
/// is bounded and returns an empty list rather than propagating a provider exception.
/// </summary>
internal static class Wmi
{
    public static IReadOnlyList<ManagementObject> Query(
        string scope,
        string query,
        TimeSpan? timeout = null,
        IAppLogger? logger = null)
    {
        var results = new List<ManagementObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = timeout ?? TimeSpan.FromSeconds(10);
            searcher.Options.ReturnImmediately = true;
            using var collection = searcher.Get();
            foreach (ManagementObject item in collection)
            {
                // Objects are owned by the caller once collected; the searcher must not dispose them.
                results.Add(item);
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger?.Warning("WMI", $"Query failed ({query}): {ex.Message}");
        }

        return results;
    }

    public static string? Text(this ManagementObject item, string property)
    {
        try
        {
            var value = item[property];
            return value?.ToString();
        }
        catch (ManagementException)
        {
            return null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    public static ulong? Number(this ManagementObject item, string property)
    {
        var text = item.Text(property);
        return ulong.TryParse(text, out var value) ? value : null;
    }

    public static int? Int(this ManagementObject item, string property)
    {
        var text = item.Text(property);
        return int.TryParse(text, out var value) ? value : null;
    }

    public static bool? Bool(this ManagementObject item, string property)
    {
        var text = item.Text(property);
        return bool.TryParse(text, out var value) ? value : null;
    }

    /// <summary>Converts a WMI CIM datetime (yyyyMMddHHmmss.ffffff+zzz) into a date.</summary>
    public static DateOnly? CimDate(this ManagementObject item, string property)
    {
        var text = item.Text(property);
        if (string.IsNullOrWhiteSpace(text) || text.Length < 8)
        {
            return null;
        }

        return DateOnly.TryParseExact(text[..8], "yyyyMMdd", out var date) ? date : null;
    }
}
