using System.Globalization;

namespace NEXUS.Core.Formatting;

/// <summary>
/// Single source of truth for human-readable values so every screen formats consistently.
/// Invariant culture is used deliberately: units are fixed and technical values must not
/// change with the user's locale separators.
/// </summary>
public static class Display
{
    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    public static string Bytes(long bytes) => Bytes((double)bytes);

    public static string Bytes(ulong bytes) => Bytes((double)bytes);

    public static string Bytes(double bytes)
    {
        if (double.IsNaN(bytes) || double.IsInfinity(bytes) || bytes < 0)
        {
            return "—";
        }

        var unit = 0;
        while (bytes >= 1024 && unit < ByteUnits.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        var format = unit == 0 ? "0" : bytes >= 100 ? "0" : bytes >= 10 ? "0.0" : "0.00";
        return string.Create(CultureInfo.InvariantCulture, $"{bytes.ToString(format, CultureInfo.InvariantCulture)} {ByteUnits[unit]}");
    }

    public static string BytesPerSecond(long bytesPerSecond) =>
        bytesPerSecond <= 0 ? "0 B/s" : $"{Bytes(bytesPerSecond)}/s";

    public static string BitsPerSecond(long bitsPerSecond) =>
        bitsPerSecond <= 0 ? "—" : $"{Math.Round(bitsPerSecond / 1_000_000.0, bitsPerSecond >= 1_000_000_000 ? 0 : 1)} Mbps";

    public static string Percent(double? value, int decimals = 0) =>
        value is null ? "—" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value.Value, decimals).ToString($"0.{new string('#', decimals)}", CultureInfo.InvariantCulture)}%");

    public static string Milliseconds(double? value) =>
        value is null ? "—" : string.Create(CultureInfo.InvariantCulture, $"{value.Value.ToString("0.0", CultureInfo.InvariantCulture)} ms");

    public static string Duration(TimeSpan? value)
    {
        if (value is null)
        {
            return "—";
        }

        var span = value.Value;
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h";
        }

        if (span.TotalHours >= 1)
        {
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        }

        if (span.TotalMinutes >= 1)
        {
            return $"{(int)span.TotalMinutes}m {span.Seconds}s";
        }

        return $"{(int)Math.Round(span.TotalSeconds)}s";
    }

    public static string Date(DateTimeOffset? value) =>
        value is null ? "—" : value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
}
