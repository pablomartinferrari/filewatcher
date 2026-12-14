using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Text.Json;

namespace FileWatcherService;

/// <summary>
/// Service that handles SharePoint uploads using REST API
/// </summary>
public class SharePointUploadService : ISharePointUploader
{
    private readonly ILogger<SharePointUploadService> _logger;
    private readonly HttpClient _httpClient;
    private readonly string _siteUrl;
    private readonly string _libraryName;
    private readonly string _clientId;
    private readonly string _clientSecret;
    private readonly string _tenantId;
    private string? _accessToken;
    private DateTime _tokenExpiry = DateTime.MinValue;

    public SharePointUploadService(ILogger<SharePointUploadService> logger, IConfiguration configuration)
    {
        _logger = logger;
        _httpClient = new HttpClient();

        // Debug: Log all configuration sections and values
        _logger.LogInformation("Available configuration sections:");
        foreach (var section in configuration.GetChildren())
        {
            _logger.LogInformation("Section: {Section}", section.Key);
            foreach (var child in section.GetChildren())
            {
                var value = child.Key.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
                            child.Key.Contains("ConnectionString", StringComparison.OrdinalIgnoreCase)
                    ? "(redacted)"
                    : child.Value;
                _logger.LogInformation("  {Key}: {Value}", child.Key, value);
            }
        }

        // Read configuration from appsettings.json and environment variables
        _tenantId = configuration.GetValue<string>("SharePoint:TenantId") ??
                   Environment.GetEnvironmentVariable("SHAREPOINT_TENANT_ID") ??
                   string.Empty;

        _logger.LogInformation("TenantId from config: {Value}", configuration.GetValue<string>("SharePoint:TenantId"));
        _logger.LogInformation("TenantId from env: {Value}", Environment.GetEnvironmentVariable("SHAREPOINT_TENANT_ID"));
        _logger.LogInformation("Final TenantId: {Value}", _tenantId);

        if (string.IsNullOrEmpty(_tenantId))
            throw new InvalidOperationException("SharePoint TenantId not configured");

        _clientId = configuration.GetValue<string>("SharePoint:ClientId") ??
                   Environment.GetEnvironmentVariable("SHAREPOINT_CLIENT_ID") ??
                   throw new InvalidOperationException("SharePoint ClientId not configured");

        _clientSecret = configuration.GetValue<string>("SharePoint:ClientSecret") ??
                       Environment.GetEnvironmentVariable("SHAREPOINT_CLIENT_SECRET") ??
                       throw new InvalidOperationException("SharePoint ClientSecret not configured");

        _siteUrl = configuration.GetValue<string>("SharePoint:SiteUrl") ??
                  Environment.GetEnvironmentVariable("SHAREPOINT_SITE_URL") ??
                  throw new InvalidOperationException("SharePoint SiteUrl not configured");

        _libraryName = configuration.GetValue<string>("SharePoint:LibraryName") ??
                      Environment.GetEnvironmentVariable("SHAREPOINT_LIBRARY") ??
                      "Documents";

        _logger.LogInformation("SharePoint uploader initialized");
        _logger.LogInformation("Site URL: {SiteUrl}", _siteUrl);
        _logger.LogInformation("Library: {LibraryName}", _libraryName);
    }

    /// <summary>
    /// Ensures we have a valid access token
    /// </summary>
    private async Task EnsureAccessTokenAsync()
    {
        if (_accessToken != null && DateTime.Now < _tokenExpiry.AddMinutes(-5))
            return;

        _logger.LogDebug("Refreshing SharePoint access token");

        var tokenUrl = $"https://login.microsoftonline.com/{_tenantId}/oauth2/token";
        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("grant_type", "client_credentials"),
            new KeyValuePair<string, string>("client_id", _clientId),
            new KeyValuePair<string, string>("client_secret", _clientSecret),
            new KeyValuePair<string, string>("resource", $"https://{_tenantId}.sharepoint.com")
        });

        var response = await _httpClient.PostAsync(tokenUrl, content);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadAsStringAsync();
        var tokenResponse = JsonDocument.Parse(result).RootElement;

        _accessToken = tokenResponse.GetProperty("access_token").GetString();
        var expiresIn = tokenResponse.GetProperty("expires_in").GetInt32();
        _tokenExpiry = DateTime.Now.AddSeconds(expiresIn);

        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
    }

    public async Task UploadAsync(string localFilePath)
    {
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException($"File to upload does not exist: {localFilePath}");
        }

        try
        {
            var fileName = Path.GetFileName(localFilePath);
            _logger.LogInformation("Starting upload of file: {FilePath}", localFilePath);

            await EnsureAccessTokenAsync();

            // Read the file content
            var fileContent = await File.ReadAllBytesAsync(localFilePath);

            // SharePoint REST API endpoint for file upload
            var uploadUrl = $"{_siteUrl}/_api/web/lists/getbytitle('{_libraryName}')/RootFolder/Files/add(url='{fileName}',overwrite=true)";

            using var content = new ByteArrayContent(fileContent);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            var response = await _httpClient.PostAsync(uploadUrl, content);
            response.EnsureSuccessStatusCode();

            _logger.LogInformation("Successfully uploaded file: {FileName} ({Size} bytes)",
                fileName, fileContent.Length);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file: {FilePath}", localFilePath);
            throw;
        }
    }
}
