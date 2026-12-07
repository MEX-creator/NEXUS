using System.Diagnostics;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Windows.Hardware;

/// <summary>
/// Reads GPU utilisation from the documented "GPU Engine" performance counter category.
/// Instances appear and disappear as processes start and stop, so the counter set is cached
/// and refreshed periodically rather than rebuilt on every sample.
/// </summary>
internal sealed class GpuUsageReader : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, PerformanceCounter> _counters = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _categoryName;
    private readonly IAppLogger _logger;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private bool _available = true;
    private bool _disposed;

    public GpuUsageReader(string categoryName, IAppLogger logger)
    {
        _categoryName = categoryName;
        _logger = logger;
    }

    /// <summary>Total 3D engine utilisation across adapters, clamped to 0-100, or null if unsupported.</summary>
    public double? Read()
    {
        if (!_available || _disposed)
        {
            return null;
        }

        try
        {
            if (DateTimeOffset.UtcNow - _lastRefresh > RefreshInterval)
            {
                RefreshInstances();
            }

            if (_counters.Count == 0)
            {
                return null;
            }

            double total = 0;
            foreach (var counter in _counters.Values)
            {
                total += counter.NextValue();
            }

            return Math.Clamp(total, 0, 100);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _available = false;
            _logger.Warning("Hardware", $"GPU performance counters became unavailable: {ex.Message}");
            return null;
        }
    }

    private void RefreshInstances()
    {
        _lastRefresh = DateTimeOffset.UtcNow;
        if (!PerformanceCounterCategory.Exists(_categoryName))
        {
            _available = false;
            return;
        }

        var category = new PerformanceCounterCategory(_categoryName);
        var names = category.GetInstanceNames();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            // Only 3D engines: summing compute/video engines alongside 3D misrepresents game load.
            if (!name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            seen.Add(name);
            if (_counters.ContainsKey(name))
            {
                continue;
            }

            try
            {
                // First read primes the counter; a fresh counter reports 0 until sampled twice.
                var counter = new PerformanceCounter(_categoryName, "Utilization Percentage", name, readOnly: true);
                counter.NextValue();
                _counters[name] = counter;
            }
            catch (InvalidOperationException)
            {
                // The instance vanished between enumeration and creation.
            }
        }

        var stale = _counters.Keys.Where(key => !seen.Contains(key)).ToList();
        foreach (var key in stale)
        {
            _counters[key].Dispose();
            _counters.Remove(key);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var counter in _counters.Values)
        {
            counter.Dispose();
        }

        _counters.Clear();
    }
}
