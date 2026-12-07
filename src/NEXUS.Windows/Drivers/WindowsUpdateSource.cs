using System.Runtime.InteropServices;
using NEXUS.Core.Interfaces;
using NEXUS.Core.Models;

namespace NEXUS.Windows.Drivers;

/// <summary>
/// Queries Windows Update through the documented COM interface for driver-class updates that
/// are not installed. The search is read-only: nothing is downloaded or installed, and no
/// third-party driver sites are contacted.
/// </summary>
internal static class WindowsUpdateSource
{
    public static async Task<DriverUpdateScan> FindDriverUpdatesAsync(IAppLogger logger, CancellationToken cancellationToken)
    {
        // The COM search cannot be cancelled, so it runs off the calling thread and the token is
        // observed before and after.
        return await Task.Run(() => Scan(logger, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static DriverUpdateScan Scan(IAppLogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        object? session = null;
        object? searcher = null;
        object? result = null;
        var released = new List<object>();

        try
        {
            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (sessionType is null)
            {
                return DriverUpdateScan.Failed("The Windows Update agent COM interface is not available on this system.");
            }

            session = Activator.CreateInstance(sessionType);
            if (session is null)
            {
                return DriverUpdateScan.Failed("The Windows Update session could not be created.");
            }

            dynamic sessionProxy = session;
            searcher = sessionProxy.CreateUpdateSearcher();
            dynamic searcherProxy = searcher;

            // Type='Driver' is the documented criterion for driver-class updates.
            result = searcherProxy.Search("IsInstalled=0 AND Type='Driver'");
            dynamic resultProxy = result;

            var updates = new List<DriverUpdateInfo>();
            int count = resultProxy.Updates.Count;
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                object? update = null;
                try
                {
                    update = resultProxy.Updates.Item(i);
                    dynamic updateProxy = update;

                    string title = SafeString(() => (string)updateProxy.Title) ?? "Unnamed driver update";
                    var driverVerDate = SafeDate(() => (DateTime)updateProxy.DriverVerDate);
                    string? deviceClass = SafeString(() => (string)updateProxy.DriverClass);
                    string? hardwareId = SafeString(() => (string)updateProxy.DriverHardwareID);
                    bool isDownloaded = SafeBool(() => (bool)updateProxy.IsDownloaded);

                    updates.Add(new DriverUpdateInfo(
                        title,
                        DriverVersion: driverVerDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        Provider: null,
                        DeviceClass: deviceClass,
                        SizeBytes: SafeLong(() => (long)updateProxy.MaxDownloadSize),
                        IsDownloaded: isDownloaded,
                        Source: string.IsNullOrWhiteSpace(hardwareId) ? "Windows Update" : $"Windows Update · {hardwareId}"));
                }
                catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidOperationException)
                {
                    logger.Warning("Drivers", $"An update entry could not be read: {ex.Message}");
                }
                finally
                {
                    if (update is not null && Marshal.IsComObject(update))
                    {
                        released.Add(update);
                    }
                }
            }

            logger.Info("Drivers", $"Windows Update returned {updates.Count} uninstalled driver updates.");
            return new DriverUpdateScan(updates, true, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidOperationException or UnauthorizedAccessException)
        {
            logger.Warning("Drivers", $"Windows Update driver search failed: {ex.Message}");
            return DriverUpdateScan.Failed($"Windows Update could not be queried: {ex.Message}");
        }
        finally
        {
            foreach (var comObject in released)
            {
                if (Marshal.IsComObject(comObject))
                {
                    Marshal.ReleaseComObject(comObject);
                }
            }

            foreach (var comObject in new[] { result, searcher, session })
            {
                if (comObject is not null && Marshal.IsComObject(comObject))
                {
                    Marshal.ReleaseComObject(comObject);
                }
            }
        }
    }

    private static string? SafeString(Func<string> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
    }

    private static DateTime? SafeDate(Func<DateTime> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            return null;
        }
    }

    private static bool SafeBool(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            return false;
        }
    }

    private static long? SafeLong(Func<long> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            return null;
        }
    }
}
