namespace FileWatcherService;

/// <summary>
/// Maps a local watched file to the SharePoint library-relative path used by ETCStorageHelper.
/// </summary>
public static class SharePointPathMapper
{
    public static string GetSharePointPath(string watchPath, string localFilePath)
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
        return fullRelativePath.Trim('/');
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}
