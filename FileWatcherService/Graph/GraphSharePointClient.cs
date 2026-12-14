using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FileWatcherService;

/// <summary>
/// App-only Microsoft Graph client used for credential health checks and optional remote-exists probes.
/// Uses the same tenant/client/secret as ETCStorageHelper (Graph), not the SharePoint REST path.
/// </summary>
public sealed class GraphSharePointClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<GraphSharePointClient> _logger;
    private readonly string _tenantId;
    private readonly string _clientId;
    private readonly string _clientSecret;
    private readonly string _siteUrl;
    private readonly string _libraryName;

    private string? _accessToken;
    private DateTimeOffset _tokenExpiry = DateTimeOffset.MinValue;
    private string? _siteId;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    public GraphSharePointClient(HttpClient httpClient, ILogger<GraphSharePointClient> logger, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _logger = logger;
        _tenantId = SharePointSettings.Get(configuration, "TenantId") ?? string.Empty;
        _clientId = SharePointSettings.Get(configuration, "ClientId") ?? string.Empty;
        _clientSecret = SharePointSettings.Get(configuration, "ClientSecret") ?? string.Empty;
        _siteUrl = SharePointSettings.Get(configuration, "SiteUrl") ?? string.Empty;
        _libraryName = SharePointSettings.Get(configuration, "LibraryName") ?? "Documents";
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_tenantId) &&
        !string.IsNullOrWhiteSpace(_clientId) &&
        !string.IsNullOrWhiteSpace(_clientSecret) &&
        !string.IsNullOrWhiteSpace(_siteUrl);

    public async Task CheckCredentialAndSiteAccessAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            throw new InvalidOperationException("SharePoint Graph configuration is incomplete.");

        await EnsureAccessTokenAsync(cancellationToken);
        await GetSiteIdAsync(cancellationToken);
    }

    public async Task<bool> FileExistsAsync(string sharePointRelativePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sharePointRelativePath))
            return false;

        await EnsureAccessTokenAsync(cancellationToken);
        var siteId = await GetSiteIdAsync(cancellationToken);
        var encodedPath = EncodeDrivePath(sharePointRelativePath.Trim('/'));
        var url = $"https://graph.microsoft.com/v1.0/sites/{siteId}/drive/root:/{encodedPath}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return false;

        if (response.IsSuccessStatusCode)
            return true;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        _logger.LogWarning("Graph file exists check failed: {Status} {Body}", (int)response.StatusCode, Truncate(body));
        response.EnsureSuccessStatusCode();
        return false;
    }

    private async Task EnsureAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_accessToken is not null && DateTimeOffset.UtcNow < _tokenExpiry - TimeSpan.FromMinutes(5))
            return;

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_accessToken is not null && DateTimeOffset.UtcNow < _tokenExpiry - TimeSpan.FromMinutes(5))
                return;

            var tokenUrl = $"https://login.microsoftonline.com/{_tenantId}/oauth2/v2.0/token";
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _clientId,
                ["client_secret"] = _clientSecret,
                ["scope"] = "https://graph.microsoft.com/.default"
            });

            using var response = await _httpClient.PostAsync(tokenUrl, content, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                SharePointAuthError.TryClassify(body, out var code, out var expired);
                var message = expired
                    ? $"SharePointAuthFailure: expired client secret ({SharePointAuthError.ExpiredSecretCode}). Rotate the Azure AD app registration client secret and update SharePoint:ClientSecret. {Truncate(body)}"
                    : $"SharePointAuthFailure: failed to acquire Graph token. ErrorCode={code ?? "(unknown)"}. {Truncate(body)}";
                throw new SharePointAuthException(message, code, expired);
            }

            using var doc = JsonDocument.Parse(body);
            _accessToken = doc.RootElement.GetProperty("access_token").GetString();
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exp)
                ? exp.GetInt32()
                : 3600;
            _tokenExpiry = DateTimeOffset.UtcNow.AddSeconds(expiresIn);
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<string> GetSiteIdAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_siteId))
            return _siteId;

        if (!Uri.TryCreate(_siteUrl, UriKind.Absolute, out var uri))
            throw new InvalidOperationException($"SharePoint:SiteUrl is not a valid URL: {_siteUrl}");

        var hostname = uri.Host;
        var sitePath = uri.AbsolutePath.TrimEnd('/');
        if (string.IsNullOrEmpty(sitePath))
            sitePath = "/";

        var url = $"https://graph.microsoft.com/v1.0/sites/{hostname}:{sitePath}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            SharePointAuthError.TryClassify(body, out var code, out var expired);
            throw new SharePointAuthException(
                $"SharePointAuthFailure: Graph site access failed for {_siteUrl} library '{_libraryName}'. ErrorCode={code ?? response.StatusCode.ToString()}. {Truncate(body)}",
                code,
                expired);
        }

        using var doc = JsonDocument.Parse(body);
        _siteId = doc.RootElement.GetProperty("id").GetString()
            ?? throw new InvalidOperationException("Graph site response did not include id.");
        return _siteId;
    }

    private static string EncodeDrivePath(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join("/", parts.Select(Uri.EscapeDataString));
    }

    private static string Truncate(string value, int max = 1500)
        => value.Length <= max ? value : value[..max];
}
