namespace ETCStorageHelper;

/// <summary>
/// Compile-time stub of the real ETCStorageHelper SharePointSite type.
/// </summary>
public sealed class SharePointSite
{
    public SharePointSite(
        string name,
        string tenantId,
        string clientId,
        string clientSecret,
        string siteUrl,
        string libraryName)
    {
        Name = name;
        TenantId = tenantId;
        ClientId = clientId;
        ClientSecret = clientSecret;
        SiteUrl = siteUrl;
        LibraryName = libraryName;
    }

    public string Name { get; }
    public string TenantId { get; }
    public string ClientId { get; }
    public string ClientSecret { get; }
    public string SiteUrl { get; }
    public string LibraryName { get; }
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public string? ApplicationName { get; set; }

    public void Validate()
    {
    }
}
