// Alternative SharePoint Uploader for .NET 10
// Since ETCStorageHelper has .NET Framework dependencies,
// this shows a direct REST API approach for .NET 10 compatibility

using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace SharePointUploader
{
    /// <summary>
    /// Direct SharePoint REST API uploader for .NET 10
    /// Bypasses ETCStorageHelper compatibility issues
    /// </summary>
    public class Uploader
    {
        private readonly HttpClient _httpClient;
        private readonly string _siteUrl;
        private readonly string _libraryName;
        private readonly string _clientId;
        private readonly string _clientSecret;
        private readonly string _tenantId;
        private string? _accessToken;
        private DateTime _tokenExpiry = DateTime.MinValue;

        public Uploader()
        {
            _httpClient = new HttpClient();

            // Read configuration from environment variables or config
            // In production, these would come from secure config
            _tenantId = Environment.GetEnvironmentVariable("SHAREPOINT_TENANT_ID") ?? "your-tenant-id";
            _clientId = Environment.GetEnvironmentVariable("SHAREPOINT_CLIENT_ID") ?? "your-client-id";
            _clientSecret = Environment.GetEnvironmentVariable("SHAREPOINT_CLIENT_SECRET") ?? "your-client-secret";
            _siteUrl = Environment.GetEnvironmentVariable("SHAREPOINT_SITE_URL") ?? "https://yourtenant.sharepoint.com/sites/yoursite";
            _libraryName = Environment.GetEnvironmentVariable("SHAREPOINT_LIBRARY") ?? "Documents";
        }

        /// <summary>
        /// Ensures we have a valid access token
        /// </summary>
        private async Task EnsureAccessTokenAsync()
        {
            if (_accessToken != null && DateTime.Now < _tokenExpiry.AddMinutes(-5))
                return;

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
            var tokenResponse = System.Text.Json.JsonDocument.Parse(result).RootElement;

            _accessToken = tokenResponse.GetProperty("access_token").GetString();
            var expiresIn = tokenResponse.GetProperty("expires_in").GetInt32();
            _tokenExpiry = DateTime.Now.AddSeconds(expiresIn);

            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }

        /// <summary>
        /// Uploads a file to SharePoint using REST API
        /// </summary>
        /// <param name="localFilePath">Full path to the local file to upload</param>
        public async Task UploadAsync(string localFilePath)
        {
            if (!File.Exists(localFilePath))
            {
                throw new FileNotFoundException($"File not found: {localFilePath}");
            }

            await EnsureAccessTokenAsync();

            var fileName = Path.GetFileName(localFilePath);
            var fileContent = await File.ReadAllBytesAsync(localFilePath);

            Console.WriteLine($"Uploading {fileName} to SharePoint...");

            // SharePoint REST API endpoint for file upload
            var uploadUrl = $"{_siteUrl}/_api/web/lists/getbytitle('{_libraryName}')/RootFolder/Files/add(url='{fileName}',overwrite=true)";

            using var content = new ByteArrayContent(fileContent);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            var response = await _httpClient.PostAsync(uploadUrl, content);
            response.EnsureSuccessStatusCode();

            Console.WriteLine($"Successfully uploaded {fileName} ({fileContent.Length} bytes)");
        }
    }
}