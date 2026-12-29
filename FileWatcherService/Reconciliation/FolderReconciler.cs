namespace FileWatcherService;

public readonly record struct DiscoveredFile(string FullPath, long Size, DateTime LastWriteUtc);

public readonly record struct DiscoveryResult(
    IReadOnlyList<DiscoveredFile> Files,
    IReadOnlyList<string> SkippedFolders,
    IReadOnlyList<string> EnumeratedFolders,
    IReadOnlyList<string> UnreachableFolders,
    bool RootUnreachable)
{
    public static readonly DiscoveryResult Empty = new(
        Array.Empty<DiscoveredFile>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        Array.Empty<string>(),
        false);

    public bool IsPartial => !RootUnreachable && UnreachableFolders.Count > 0;
}

/// <summary>
/// Compares the watched folder against the durable ledger and returns files that still need to be uploaded.
/// </summary>
public static class FolderReconciler
{
    internal const int MaxDirectoryDepth = 64;

    public static DiscoveryResult Discover(
        string watchPath,
        bool includeSubdirectories)
        => Discover(watchPath, includeSubdirectories, FileSystemDirectoryListing.Instance);

    public static DiscoveryResult Discover(
        string watchPath,
        bool includeSubdirectories,
        IDirectoryListing listing)
    {
        if (string.IsNullOrWhiteSpace(watchPath))
            return DiscoveryResult.Empty;

        // Do not trust Directory.Exists on UNC: it can be false while the share is
        // listable, or true while listing fails. Always attempt the walk.
        var files = new List<DiscoveredFile>();
        var skipped = new List<string>();
        var enumerated = new List<string>();
        var unreachable = new List<string>();
        var rootUnreachable = false;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((watchPath, 0));
        visited.Add(Normalize(watchPath));

        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();

            try
            {
                foreach (var file in listing.EnumerateFiles(dir))
                {
                    if (!FileFilters.ShouldWatch(file))
                        continue;

                    try
                    {
                        var info = new FileInfo(file);
                        if (!info.Exists)
                            continue;
                        files.Add(new DiscoveredFile(info.FullName, info.Length, info.LastWriteTimeUtc));
                    }
                    catch (IOException)
                    {
                        // File may have been deleted while enumerating.
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ClassifyFolderFailure(ex, dir, watchPath, skipped, unreachable, ref rootUnreachable))
            {
                continue;
            }

            enumerated.Add(dir);

            if (!includeSubdirectories)
                continue;

            IEnumerable<string> subdirs;
            try
            {
                subdirs = listing.EnumerateDirectories(dir);
            }
            catch (Exception ex) when (ClassifyFolderFailure(ex, dir, watchPath, skipped, unreachable, ref rootUnreachable))
            {
                continue;
            }

            try
            {
                foreach (var sub in subdirs)
                {
                    try
                    {
                        if (depth + 1 > MaxDirectoryDepth)
                            continue;

                        // Follow DFS links / junctions (person folders on the lab UNC share).
                        // Visit by the walk path, not the resolved target, so two DFS links
                        // that share a target are still both scanned. Depth cap stops
                        // junction-to-parent loops.
                        if (!visited.Add(Normalize(sub)))
                            continue;
                        stack.Push((sub, depth + 1));
                    }
                    catch (Exception ex) when (ClassifyFolderFailure(ex, sub, watchPath, skipped, unreachable, ref rootUnreachable))
                    {
                    }
                }
            }
            catch (Exception ex) when (ClassifyFolderFailure(ex, dir, watchPath, skipped, unreachable, ref rootUnreachable))
            {
            }
        }

        return new DiscoveryResult(files, skipped, enumerated, unreachable, rootUnreachable);
    }

    private static bool ClassifyFolderFailure(
        Exception ex,
        string dir,
        string watchPath,
        List<string> skipped,
        List<string> unreachable,
        ref bool rootUnreachable)
    {
        if (NetworkPathError.IsAccessDenied(ex))
        {
            skipped.Add(dir);
            return true;
        }

        if (NetworkPathError.IsShareUnreachable(ex))
        {
            unreachable.Add(dir);
            if (IsSamePath(dir, watchPath))
                rootUnreachable = true;
            return true;
        }

        if (ex is DirectoryNotFoundException && IsSamePath(dir, watchPath))
        {
            unreachable.Add(dir);
            rootUnreachable = true;
            return true;
        }

        if (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            skipped.Add(dir);
            return true;
        }

        return false;
    }

    private static bool IsSamePath(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> FindFilesNeedingUpload(
        IEnumerable<DiscoveredFile> files,
        FileLedger ledger,
        DateTime utcNow,
        int maxBackoffSeconds = 900)
    {
        var needed = new List<string>();

        foreach (var file in files)
        {
            if (NeedsUpload(file, ledger, utcNow, maxBackoffSeconds))
                needed.Add(file.FullPath);
        }

        return needed;
    }

    public static bool NeedsUpload(
        DiscoveredFile file,
        FileLedger ledger,
        DateTime utcNow,
        int maxBackoffSeconds = 900)
    {
        if (ledger.IsUploadedAndUnchanged(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero)))
            return false;

        var entry = ledger.Get(file.FullPath);
        if (entry is null)
            return true;

        if (entry.Status is FileLedgerStatus.Uploaded or FileLedgerStatus.SkippedRemoteExists)
        {
            // Identity changed (new scan of the same name) — upload again.
            return true;
        }

        if (entry.LastAttemptUtc == DateTimeOffset.MinValue || entry.AttemptCount <= 0)
            return true;

        var backoff = GetBackoff(entry.AttemptCount, maxBackoffSeconds);
        return entry.LastAttemptUtc.UtcDateTime + backoff <= utcNow;
    }

    public static TimeSpan GetBackoff(int attemptCount, int maxBackoffSeconds = 900)
    {
        var seconds = Math.Min(Math.Pow(2, Math.Max(attemptCount, 0)), maxBackoffSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    public static int CountPendingBacklog(
        IEnumerable<DiscoveredFile> files,
        FileLedger ledger)
    {
        var count = 0;
        foreach (var file in files)
        {
            if (!ledger.IsUploadedAndUnchanged(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero)))
                count++;
        }

        return count;
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }
}
