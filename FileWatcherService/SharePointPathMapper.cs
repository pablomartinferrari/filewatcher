namespace FileWatcherService;

/// <summary>
/// Maps a local watched file to the SharePoint library-relative path used by ETCStorageHelper.
/// </summary>
public static class SharePointPathMapper
{
    public static string GetSharePointPath(string watchPath, string localFilePath, string? folderPath = null)
    {
        var watch = Normalize(watchPath).TrimEnd('/');
        var local = Normalize(localFilePath);

        string relativePath;
        if (local.StartsWith(watch + "/", StringComparison.OrdinalIgnoreCase) ||
            local.Equals(watch, StringComparison.OrdinalIgnoreCase))
        {
            relativePath = local.Length > watch.Length
                ? local[(watch.Length)..].TrimStart('/')
                : FileFilters.GetFileName(local);
        }
        else
        {
            relativePath = FileFilters.GetFileName(local);
        }

        var watchFolderName = FileFilters.GetFileName(watch);
        var fullRelativePath = string.IsNullOrEmpty(watchFolderName)
            ? relativePath
            : $"{watchFolderName}/{relativePath}";
        fullRelativePath = fullRelativePath.Trim('/');

        var prefix = NormalizeFolderPath(folderPath);
        if (prefix is null)
            return fullRelativePath;

        return string.IsNullOrEmpty(fullRelativePath) ? prefix : $"{prefix}/{fullRelativePath}";
    }

    /// <summary>
    /// Trims whitespace and slashes. Empty / missing FolderPath returns null (no prefix).
    /// </summary>
    public static string? NormalizeFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return null;

        var prefix = folderPath.Replace('\\', '/').Trim().Trim('/');
        return string.IsNullOrEmpty(prefix) ? null : prefix;
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}
