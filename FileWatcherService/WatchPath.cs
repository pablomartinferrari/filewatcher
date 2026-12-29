namespace FileWatcherService;

/// <summary>
/// Classifies the watch root so a missing UNC/DFS path is never created.
/// </summary>
public static class WatchPath
{
    public static bool IsRemotePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return true;
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return true;

        try
        {
            var root = Path.GetPathRoot(trimmed);
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':')
                return false;

            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Network;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Local folders may be created if missing. UNC, DFS, and mapped network drives must not.
    /// </summary>
    public static bool ShouldCreateIfMissing(string? path) => !IsRemotePath(path);
}
