namespace FileWatcherService;

/// <summary>
/// Reads SharePoint settings from appsettings.json, with fallback to the old
/// ETCStorage.Commercial.* keys in FileWatcherService.dll.config / App.config.
/// </summary>
public static class SharePointSettings
{
    public static string? Get(IConfiguration configuration, string jsonKey)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(jsonKey))
            return null;

        var fromSharePoint = configuration[$"SharePoint:{jsonKey}"];
        if (!string.IsNullOrWhiteSpace(fromSharePoint))
            return fromSharePoint;

        var legacyKey = LegacyKey(jsonKey);
        if (legacyKey is not null)
        {
            var fromJsonLegacy = configuration[legacyKey];
            if (!string.IsNullOrWhiteSpace(fromJsonLegacy))
                return fromJsonLegacy;

            try
            {
                var fromAppConfig = System.Configuration.ConfigurationManager.AppSettings[legacyKey];
                if (!string.IsNullOrWhiteSpace(fromAppConfig))
                    return fromAppConfig;
            }
            catch
            {
                // ConfigurationManager is optional when running tests.
            }
        }

        return configuration[jsonKey];
    }

    public static string LegacyKey(string jsonKey) => jsonKey switch
    {
        "TenantId" => "ETCStorage.Commercial.TenantId",
        "ClientId" => "ETCStorage.Commercial.ClientId",
        "ClientSecret" => "ETCStorage.Commercial.ClientSecret",
        "SiteUrl" => "ETCStorage.Commercial.SiteUrl",
        "LibraryName" => "ETCStorage.Commercial.LibraryName",
        "FolderPath" => "ETCStorage.Commercial.FolderPath",
        _ => $"ETCStorage.Commercial.{jsonKey}"
    };
}
