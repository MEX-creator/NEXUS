namespace NEXUS.Windows;

internal static class FileSystemUtil
{
    public sealed record MeasureResult(long Bytes, int Files, bool Locked, bool Truncated);

    /// <summary>
    /// Measures a file or directory while detecting files that are locked by a running process.
    /// Traversal is bounded so a huge cache folder cannot stall the UI.
    /// </summary>
    public static MeasureResult Measure(string path, int maxFiles = 40_000, TimeSpan? budget = null)
    {
        var deadline = DateTimeOffset.UtcNow + (budget ?? TimeSpan.FromSeconds(3));
        long bytes = 0;
        var files = 0;
        var locked = false;
        var truncated = false;

        try
        {
            var attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                var info = new FileInfo(path);
                bytes = info.Exists ? info.Length : 0;
                files = info.Exists ? 1 : 0;
                locked = !CanOpen(info.FullName);
                return new MeasureResult(bytes, files, locked, false);
            }

            var stack = new Stack<string>();
            stack.Push(path);
            while (stack.Count > 0)
            {
                if (files >= maxFiles || DateTimeOffset.UtcNow > deadline)
                {
                    truncated = true;
                    break;
                }

                var current = stack.Pop();
                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(current);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    if (files >= maxFiles || DateTimeOffset.UtcNow > deadline)
                    {
                        truncated = true;
                        break;
                    }

                    FileAttributes entryAttributes;
                    try
                    {
                        entryAttributes = File.GetAttributes(entry);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (entryAttributes.HasFlag(FileAttributes.Directory))
                    {
                        // Do not follow junctions: they can point outside the cleanup root.
                        if (!entryAttributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            stack.Push(entry);
                        }

                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(entry);
                        bytes += info.Length;
                        files++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (!locked && files % 25 == 0 && !CanOpen(entry))
                    {
                        locked = true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new MeasureResult(0, 0, false, false);
        }

        return new MeasureResult(bytes, files, locked, truncated);
    }

    /// <summary>Checks for an exclusive open, which fails when another process holds the file.</summary>
    public static bool CanOpen(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Verifies write access by creating and removing a tiny probe file.</summary>
    public static bool CanWriteToDirectory(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, $".nexus-probe-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                stream.WriteByte(0);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
