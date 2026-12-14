using ETCStorageHelper;
using ETCStorageHelper.Logging;
using Microsoft.Extensions.Logging;

namespace FileWatcherService;

/// <summary>
/// SharePoint uploader implementation using ETCStorageHelper library (Microsoft Graph, app-only).
/// </summary>
public class ETCStorageHelperUploadService : ISharePointUploader
{
    private readonly ILogger<ETCStorageHelperUploadService> _logger;
    private readonly GraphSharePointClient _graph;
    private readonly SharePointSite _site;
    private readonly string _watchPath;
    private readonly string? _folderPath;
    private readonly TimeSpan _uploadTimeout;

    public ETCStorageHelperUploadService(
        ILogger<ETCStorageHelperUploadService> logger,
        IConfiguration configuration,
        GraphSharePointClient graph)
    {
        _logger = logger;
        _graph = graph;

        try
        {
            var tenantId = SharePointSettings.Get(configuration, "TenantId");
            var clientId = SharePointSettings.Get(configuration, "ClientId");
            var clientSecret = SharePointSettings.Get(configuration, "ClientSecret");
            var siteUrl = SharePointSettings.Get(configuration, "SiteUrl");
            var libraryName = SharePointSettings.Get(configuration, "LibraryName") ?? "Documents";
            _watchPath = configuration.GetValue<string>("FileWatcher:WatchPath")
                ?? throw new InvalidOperationException("FileWatcher:WatchPath configuration is required");
            _folderPath = SharePointSettings.Get(configuration, "FolderPath");
            _uploadTimeout = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("FileWatcher:UploadTimeoutMinutes", 5)));

            if (string.IsNullOrEmpty(tenantId) || string.IsNullOrEmpty(clientId) ||
                string.IsNullOrEmpty(clientSecret) || string.IsNullOrEmpty(siteUrl))
            {
                throw new InvalidOperationException("Missing required SharePoint configuration: TenantId, ClientId, ClientSecret, or SiteUrl");
            }

            _site = new SharePointSite(
                name: "DataSync",
                tenantId: tenantId,
                clientId: clientId,
                clientSecret: clientSecret,
                siteUrl: siteUrl,
                libraryName: libraryName
            );

            _site.UserId = Environment.UserName;
            _site.UserName = Environment.UserName;
            _site.ApplicationName = "Data Sync Service";

            var etcLogger = new DebugLogger();
            var loggerProperty = typeof(SharePointSite).GetProperty("Logger",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            loggerProperty?.SetValue(_site, etcLogger);

            ETCFile.RegisterSite(_site);

            _logger.LogInformation("ETCStorageHelper uploader initialized with compliance logging");
            _logger.LogInformation("Site URL: {SiteUrl}", _site.SiteUrl);
            _logger.LogInformation("Library: {LibraryName}", _site.LibraryName);
            _logger.LogInformation("FolderPath prefix: {FolderPath}", _folderPath ?? "(none)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize ETCStorageHelper uploader from configuration");
            throw new InvalidOperationException("ETCStorageHelper initialization failed. Check appsettings.json SharePoint configuration.", ex);
        }
    }

    public Task UploadAsync(string localFilePath) => UploadAsync(localFilePath, CancellationToken.None);

    public async Task UploadAsync(string localFilePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException($"File to upload does not exist: {localFilePath}");
        }

        var sharePointPath = SharePointPathMapper.GetSharePointPath(_watchPath, localFilePath, _folderPath);
        try
        {
            _logger.LogInformation("Starting upload of file: {FilePath}", localFilePath);
            _logger.LogInformation("SharePoint path: {SharePointPath}", sharePointPath);

            var fileContent = await File.ReadAllBytesAsync(localFilePath, cancellationToken);

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception? uploadError = null;

            var handle = ETCFileAsync.WriteAllBytesAsync(
                path: sharePointPath,
                data: fileContent,
                site: _site,
                onSuccess: path =>
                {
                    _logger.LogInformation("Successfully uploaded file: {SharePointPath} ({Size} bytes)",
                        path, fileContent.Length);
                    completion.TrySetResult();
                },
                onError: (path, ex) =>
                {
                    uploadError = ex;
                    _logger.LogError(ex, "Failed to upload file: {SharePointPath}", path);
                    if (ex is not null)
                        completion.TrySetException(WrapAuth(ex));
                    else
                        completion.TrySetException(new InvalidOperationException($"Upload failed for {path}"));
                }
            );

            _logger.LogInformation("Upload queued successfully! (Upload ID: {UploadId})", handle.UploadId);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_uploadTimeout);
            using (timeoutCts.Token.Register(() =>
                   completion.TrySetException(new TimeoutException($"Upload timed out for file: {sharePointPath}"))))
            {
                await completion.Task.ConfigureAwait(false);
            }

            if (uploadError is not null)
                throw WrapAuth(uploadError);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file: {FilePath} -> {SharePointPath}", localFilePath, sharePointPath);
            throw;
        }
    }

    public async Task<bool> RemoteFileExistsAsync(string localFilePath, CancellationToken cancellationToken = default)
    {
        var sharePointPath = SharePointPathMapper.GetSharePointPath(_watchPath, localFilePath, _folderPath);
        try
        {
            return await ETCFileAsync.ExistsAsync(sharePointPath, _site);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ETCStorageHelper exists check failed for {SharePointPath}; falling back to Graph.", sharePointPath);
            return await _graph.FileExistsAsync(sharePointPath, cancellationToken);
        }
    }

    private static Exception WrapAuth(Exception ex)
    {
        if (ex is SharePointAuthException)
            return ex;

        if (SharePointAuthError.IsAuthFailure(ex, out var code, out var expired))
        {
            var message = expired
                ? $"SharePointAuthFailure: expired client secret ({SharePointAuthError.ExpiredSecretCode}). Rotate the Azure AD app registration client secret and update SharePoint:ClientSecret. {ex.Message}"
                : $"SharePointAuthFailure: Graph authentication failed. ErrorCode={code}. {ex.Message}";
            return new SharePointAuthException(message, code, expired, ex);
        }

        return ex;
    }
}
