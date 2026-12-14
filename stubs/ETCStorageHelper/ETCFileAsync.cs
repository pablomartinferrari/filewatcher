namespace ETCStorageHelper;

public static class ETCFileAsync
{
    public static UploadHandle WriteAllBytesAsync(
        string path,
        byte[] data,
        SharePointSite site,
        Action<string>? onSuccess = null,
        Action<string, Exception>? onError = null)
    {
        var ex = new InvalidOperationException(
            "This build is linked against the ETCStorageHelper stub. Copy the real ETCStorageHelper.dll next to FileWatcherService.exe before running in production.");
        onError?.Invoke(path, ex);
        throw ex;
    }

    public static Task<bool> ExistsAsync(string path, SharePointSite site)
    {
        return Task.FromResult(false);
    }
}
