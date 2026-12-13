namespace ETCStorageHelper;

public static class ETCFile
{
    public static void RegisterSite(SharePointSite site)
    {
        ArgumentNullException.ThrowIfNull(site);
    }
}
