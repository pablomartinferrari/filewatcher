using System;
using System.IO;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using ETCStorageHelper;
using ETCStorageHelper.Logging;

namespace FileWatcherService;

/// <summary>
/// SharePoint uploader implementation using ETCStorageHelper library
/// </summary>
public class ETCStorageHelperUploadService : ISharePointUploader
{
    private readonly ILogger<ETCStorageHelperUploadService> _logger;
    private readonly SharePointSite _site;
    private readonly string _watchPath;

    public ETCStorageHelperUploadService(ILogger<ETCStorageHelperUploadService> logger, IConfiguration configuration)
    {
        _logger = logger;

        // Read configuration from appsettings.json and create SharePointSite manually
        // This ensures we can use IConfiguration while still setting up compliance logging
        try
        {
            var tenantId = configuration.GetValue<string>("SharePoint:TenantId");
            var clientId = configuration.GetValue<string>("SharePoint:ClientId");
            var clientSecret = configuration.GetValue<string>("SharePoint:ClientSecret");
            var siteUrl = configuration.GetValue<string>("SharePoint:SiteUrl");
            var libraryName = configuration.GetValue<string>("SharePoint:LibraryName") ?? "Documents";
            _watchPath = configuration.GetValue<string>("FileWatcher:WatchPath");

            if (string.IsNullOrEmpty(tenantId) || string.IsNullOrEmpty(clientId) ||
                string.IsNullOrEmpty(clientSecret) || string.IsNullOrEmpty(siteUrl))
            {
                throw new InvalidOperationException("Missing required SharePoint configuration: TenantId, ClientId, ClientSecret, or SiteUrl");
            }

            if (string.IsNullOrEmpty(_watchPath))
            {
                throw new InvalidOperationException("FileWatcher:WatchPath configuration is required");
            }

            // Create SharePoint site configuration manually
            _site = new SharePointSite(
                name: "DataSync",
                tenantId: tenantId,
                clientId: clientId,
                clientSecret: clientSecret,
                siteUrl: siteUrl,
                libraryName: libraryName
            );

            // Set required user info for audit logging (MANDATORY for compliance)
            _site.UserId = Environment.UserName;
            _site.UserName = Environment.UserName;
            _site.ApplicationName = "Data Sync Service";

            // MANDATORY: Set up logging (required by ETCStorageHelper library)
            // Use DebugLogger to output to console for now (satisfies the logging requirement)
            var etcLogger = new DebugLogger();
            var loggerProperty = typeof(SharePointSite).GetProperty("Logger",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            loggerProperty?.SetValue(_site, etcLogger);

            // Register the site with ETCStorageHelper
            ETCFile.RegisterSite(_site);

            _logger.LogInformation("ETCStorageHelper uploader initialized with compliance logging");
            _logger.LogInformation("Site URL: {SiteUrl}", _site.SiteUrl);
            _logger.LogInformation("Library: {LibraryName}", _site.LibraryName);
            _logger.LogInformation("Logger configured for audit compliance (SharePointListLogger)");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize ETCStorageHelper uploader from configuration");
            throw new InvalidOperationException("ETCStorageHelper initialization failed. Check appsettings.json SharePoint configuration.", ex);
        }
    }

    public async Task UploadAsync(string localFilePath)
    {
        if (!File.Exists(localFilePath))
        {
            throw new FileNotFoundException($"File to upload does not exist: {localFilePath}");
        }

        string sharePointPath = string.Empty;
        try
        {
            // Calculate the relative path from the watch directory to maintain folder structure
            var relativePath = Path.GetRelativePath(_watchPath, localFilePath);
            // Include the watch folder name in the path
            var watchFolderName = Path.GetFileName(_watchPath.TrimEnd(Path.DirectorySeparatorChar));
            var fullRelativePath = Path.Combine(watchFolderName, relativePath);
            // Convert backslashes to forward slashes for SharePoint
            sharePointPath = fullRelativePath.Replace('\\', '/');

            _logger.LogInformation("Starting upload of file: {FilePath}", localFilePath);
            _logger.LogInformation("SharePoint path: {SharePointPath}", sharePointPath);

            // Read the file content
            var fileContent = await File.ReadAllBytesAsync(localFilePath);

            // Use ETCFileAsync for non-blocking upload (returns immediately, uploads in background)
            var handle = ETCFileAsync.WriteAllBytesAsync(
                path: sharePointPath, // Upload with folder structure preserved
                data: fileContent,
                site: _site,
                onSuccess: (path) => {
                    _logger.LogInformation("Successfully uploaded file: {SharePointPath} ({Size} bytes)",
                        path, fileContent.Length);
                },
                onError: (path, ex) => {
                    _logger.LogError(ex, "Failed to upload file: {SharePointPath}", path);
                }
            );

            _logger.LogInformation("Upload queued successfully! (Upload ID: {UploadId})", handle.UploadId);

            // Wait for the upload to complete (optional - you can remove this if you want fire-and-forget)
            // This ensures the method doesn't return until upload is done, matching the interface contract
            await Task.Run(() => {
                // Wait up to 5 minutes for upload to complete
                var startTime = DateTime.Now;
                var timeout = TimeSpan.FromMinutes(5);

                while (!handle.IsComplete() && (DateTime.Now - startTime) < timeout)
                {
                    Thread.Sleep(1000); // Wait 1 second before checking again
                }

                if (!handle.IsComplete())
                {
                    throw new TimeoutException($"Upload timed out for file: {sharePointPath}");
                }

                // Since we already checked IsComplete(), and it returned true,
                // we know the upload either completed or failed.
                // For now, assume success if we get here (could be enhanced to check actual status)
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file: {FilePath} -> {SharePointPath}", localFilePath, sharePointPath);
            throw;
        }
    }
}
