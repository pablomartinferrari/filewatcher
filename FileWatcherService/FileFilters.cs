namespace FileWatcherService;

/// <summary>
/// Shared rules for files the service should ignore (Office/Windows/macOS junk and in-progress downloads).
/// </summary>
public static class FileFilters
{
    private static readonly HashSet<string> SystemFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumb.db",
        "thumbs.db",
        "desktop.ini",
        ".ds_store",
        "folder.jpg",
        "folder.gif",
        "albumartsmall.jpg",
        "albumart.jpg",
        "autorun.inf",
        ".trashes",
        ".fseventsd",
        ".documentrevisions-v100",
        ".temporaryitems",
        ".apdisk",
        ".appledouble",
        ".lsoverride",
        "icon?",
        ".volumeicon.icns",
        ".appledb",
        ".applesingle",
        ".metadata_never_index",
        ".ql_disablethumbnails",
        ".ql_disablecache",
        "ledger.json",
        "ledger.json.bak",
        "ledger.json.tmp"
    };

    private static readonly HashSet<string> TemporaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp",
        ".temp",
        ".bak",
        ".backup",
        ".old",
        ".orig",
        ".swp",
        ".swo",
        ".lock",
        ".lck",
        ".part",
        ".partial",
        ".crdownload",
        ".download",
        ".tmpdownload"
    };

    public static bool IsTemporaryFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return true;

        var fileName = GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName))
            return true;

        if (fileName.Contains("~$", StringComparison.Ordinal))
            return true;

        if (SystemFileNames.Contains(fileName))
            return true;

        var extension = Path.GetExtension(fileName);
        return TemporaryExtensions.Contains(extension);
    }

    /// <summary>
    /// Path.GetFileName is OS-specific; scanner paths always use Windows separators.
    /// </summary>
    public static string GetFileName(string filePath)
    {
        var normalized = filePath.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    public static bool ShouldWatch(string filePath) => !IsTemporaryFile(filePath);
}
