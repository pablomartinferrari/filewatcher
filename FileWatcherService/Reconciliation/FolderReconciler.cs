namespace FileWatcherService;

public readonly record struct DiscoveredFile(string FullPath, long Size, DateTime LastWriteUtc);

/// <summary>
/// Compares the watched folder against the durable ledger and returns files that still need to be uploaded.
/// </summary>
public static class FolderReconciler
{
    public static IReadOnlyList<DiscoveredFile> Discover(
        string watchPath,
        bool includeSubdirectories)
    {
        if (!Directory.Exists(watchPath))
            return Array.Empty<DiscoveredFile>();

        // SearchOption.AllDirectories aborts the whole walk on UnauthorizedAccessException
        // (production: unreadable subfolders such as "...\Chris\Ice storm damage").
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = includeSubdirectories,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.None,
            ReturnSpecialDirectories = false
        };
        var results = new List<DiscoveredFile>();

        foreach (var file in Directory.EnumerateFiles(watchPath, "*", enumeration))
        {
            if (!FileFilters.ShouldWatch(file))
                continue;

            try
            {
                var info = new FileInfo(file);
                if (!info.Exists)
                    continue;
                results.Add(new DiscoveredFile(info.FullName, info.Length, info.LastWriteTimeUtc));
            }
            catch (IOException)
            {
                // File may have been deleted while enumerating.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return results;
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
}
