using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace FileWatcherService;

/// <summary>
/// Service that watches a directory for new files and uploads them to SharePoint
/// </summary>
public class FileWatcher : BackgroundService
{
    private readonly ILogger<FileWatcher> _logger;
    private readonly ISharePointUploader _sharePointUploader;
    private readonly string _watchPath;
    private readonly bool _includeSubdirectories;
    private readonly int _fileWriteDelayMs;
    private FileSystemWatcher? _watcher;
    private readonly object _watcherLock = new();
    private readonly Dictionary<string, DateTime> _pendingFiles = new();
    private readonly Dictionary<string, (int retryCount, DateTime lastAttempt)> _retryAttempts = new();
    private readonly Timer _processingTimer;
    private volatile bool _isStopping;

    public FileWatcher(
        ILogger<FileWatcher> logger,
        ISharePointUploader sharePointUploader,
        IConfiguration configuration)
    {
        _logger = logger;
        _sharePointUploader = sharePointUploader;

        var fileWatcherConfig = configuration.GetSection("FileWatcher");
        _watchPath = fileWatcherConfig.GetValue<string>("WatchPath") ?? throw new ArgumentNullException("FileWatcher:WatchPath configuration is required");
        _includeSubdirectories = fileWatcherConfig.GetValue<bool>("IncludeSubdirectories");
        _fileWriteDelayMs = fileWatcherConfig.GetValue<int>("FileWriteDelayMs");

        // Timer to process files that have finished being written
        _processingTimer = new Timer(ProcessPendingFiles, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(1000));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        const int maxInitRetries = 10;
        const int initRetryDelayMs = 5000;

        try
        {
            for (int attempt = 1; attempt <= maxInitRetries; attempt++)
            {
                try
                {
                    if (!Directory.Exists(_watchPath))
                    {
                        _logger.LogWarning("Watch directory does not exist: {WatchPath}. Creating it.", _watchPath);
                        Directory.CreateDirectory(_watchPath);
                    }

                    InitializeFileWatcher();

                    _logger.LogInformation("File watcher started. Monitoring: {WatchPath}, IncludeSubdirs: {IncludeSubdirs}",
                        _watchPath, _includeSubdirectories);
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Initialization attempt {Attempt}/{Max} failed for watch path {WatchPath}",
                        attempt, maxInitRetries, _watchPath);
                    if (attempt == maxInitRetries)
                    {
                        _logger.LogError(ex, "All initialization attempts failed. Service will exit.");
                        throw;
                    }
                    _logger.LogInformation("Retrying in {DelayMs}ms...", initRetryDelayMs);
                    await Task.Delay(initRetryDelayMs, stoppingToken);
                }
            }

            // Keep the service running
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(1000, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("File watcher is stopping");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in file watcher execution");
            throw;
        }
        finally
        {
            _isStopping = true;
            lock (_watcherLock)
            {
                _watcher?.Dispose();
                _watcher = null;
            }
            await _processingTimer.DisposeAsync();
        }
    }

    private void InitializeFileWatcher()
    {
        lock (_watcherLock)
        {
            InitializeFileWatcherCore();
        }
    }

    private void InitializeFileWatcherCore()
    {
        _watcher = new FileSystemWatcher(_watchPath)
        {
            IncludeSubdirectories = _includeSubdirectories,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true
        };

        _watcher.Created += OnFileCreated;
        _watcher.Changed += OnFileChanged;
        _watcher.Error += OnWatcherError;
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        try
        {
            _logger.LogDebug("File created: {FilePath}", e.FullPath);
            AddOrUpdatePendingFile(e.FullPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling file created event for {FilePath}", e.FullPath);
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        try
        {
            // Only process if it's a file (not directory) and not a temporary file
            if (File.Exists(e.FullPath) && !IsTemporaryFile(e.FullPath))
            {
                _logger.LogDebug("File changed: {FilePath}", e.FullPath);
                AddOrUpdatePendingFile(e.FullPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling file changed event for {FilePath}", e.FullPath);
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogError(e.GetException(), "FileSystemWatcher error occurred - watcher may stop raising events (e.g. buffer overflow). Re-initializing...");
        if (!_isStopping)
        {
            try
            {
                lock (_watcherLock)
                {
                    if (_isStopping) return;
                    _watcher?.Dispose();
                    _watcher = null;
                    InitializeFileWatcherCore();
                }
                _logger.LogInformation("FileSystemWatcher re-initialized successfully after error");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to re-initialize FileSystemWatcher after error. Will retry on next error.");
            }
        }
    }

    private void AddOrUpdatePendingFile(string filePath)
    {
        lock (_pendingFiles)
        {
            _pendingFiles[filePath] = DateTime.UtcNow;
        }
    }

    private void ProcessPendingFiles(object? state)
    {
        try
        {
            ProcessPendingFilesCore();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in ProcessPendingFiles - will continue on next timer tick");
        }
    }

    private void ProcessPendingFilesCore()
    {
        var filesToProcess = new List<string>();

        lock (_pendingFiles)
        {
            lock (_retryAttempts)
            {
                var cutoffTime = DateTime.UtcNow.AddMilliseconds(-_fileWriteDelayMs);
                var now = DateTime.UtcNow;

                foreach (var kvp in _pendingFiles)
                {
                    if (!File.Exists(kvp.Key))
                        continue;

                    // Check if file is ready for processing
                    var isInitialDelayPassed = kvp.Value <= cutoffTime;

                    // Check retry delay for files that have failed before
                    var isRetryDelayPassed = true;
                    if (_retryAttempts.TryGetValue(kvp.Key, out var retryInfo))
                    {
                        var (retryCount, lastAttempt) = retryInfo;
                        // Exponential backoff: wait 2^retryCount seconds, max 5 minutes
                        var backoffSeconds = Math.Min(Math.Pow(2, retryCount), 300);
                        var nextRetryTime = lastAttempt.AddSeconds(backoffSeconds);
                        isRetryDelayPassed = now >= nextRetryTime;
                    }

                    if (isInitialDelayPassed && isRetryDelayPassed)
                    {
                        filesToProcess.Add(kvp.Key);
                    }
                }

                // Remove processed files from pending list
                foreach (var file in filesToProcess)
                {
                    _pendingFiles.Remove(file);
                }
            }
        }

        // Process files outside the lock
        foreach (var filePath in filesToProcess)
        {
            Task.Run(() => ProcessFileAsync(filePath));
        }
    }

    private async Task ProcessFileAsync(string filePath)
    {
        const int maxRetryAttempts = 10;

        try
        {
            // Double-check the file exists and is not locked
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("File no longer exists, skipping: {FilePath}", filePath);
                lock (_retryAttempts)
                {
                    _retryAttempts.Remove(filePath);
                }
                return;
            }

            // Try to open the file to ensure it's not locked
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // File is accessible, proceed with upload
            }

            _logger.LogInformation("Processing completed file: {FilePath}", filePath);

            // Run the upload on a background thread since it's synchronous
            await Task.Run(() => _sharePointUploader.UploadAsync(filePath));

            _logger.LogInformation("Successfully processed file: {FilePath}", filePath);

            // Clear retry attempts on success
            lock (_retryAttempts)
            {
                _retryAttempts.Remove(filePath);
            }
        }
        catch (IOException ex)
        {
            // File might still be in use, add it back to pending with retry tracking
            lock (_retryAttempts)
            {
                var (retryCount, lastAttempt) = _retryAttempts.GetValueOrDefault(filePath, (0, DateTime.MinValue));
                retryCount++;
                _retryAttempts[filePath] = (retryCount, DateTime.UtcNow);

                if (retryCount >= maxRetryAttempts)
                {
                    _logger.LogError(ex, "File still in use after {MaxRetries} attempts, giving up: {FilePath}",
                        maxRetryAttempts, filePath);
                    _retryAttempts.Remove(filePath);
                    return;
                }

                var backoffSeconds = Math.Min(Math.Pow(2, retryCount), 300);
                _logger.LogWarning(ex, "File still in use, will retry in {BackoffSeconds}s (attempt {Attempt}/{Max}): {FilePath}",
                    backoffSeconds, retryCount, maxRetryAttempts, filePath);
            }

            AddOrUpdatePendingFile(filePath);
        }
        catch (Exception ex)
        {
            // Retry transient errors (network, HTTP, timeout) - same logic as IOException
            var isTransient = ex is HttpRequestException or TaskCanceledException or TimeoutException
                || ex.InnerException is System.Net.Sockets.SocketException;

            if (isTransient)
            {
                lock (_retryAttempts)
                {
                    var (retryCount, lastAttempt) = _retryAttempts.GetValueOrDefault(filePath, (0, DateTime.MinValue));
                    retryCount++;
                    _retryAttempts[filePath] = (retryCount, DateTime.UtcNow);

                    if (retryCount >= maxRetryAttempts)
                    {
                        _logger.LogError(ex, "Upload failed after {MaxRetries} attempts, giving up: {FilePath}",
                            maxRetryAttempts, filePath);
                        _retryAttempts.Remove(filePath);
                        return;
                    }

                    var backoffSeconds = Math.Min(Math.Pow(2, retryCount), 300);
                    _logger.LogWarning(ex, "Transient upload failure, will retry in {BackoffSeconds}s (attempt {Attempt}/{Max}): {FilePath}",
                        backoffSeconds, retryCount, maxRetryAttempts, filePath);
                }
                AddOrUpdatePendingFile(filePath);
            }
            else
            {
                _logger.LogError(ex, "Failed to process file (permanent error, not retrying): {FilePath}", filePath);
                lock (_retryAttempts)
                {
                    _retryAttempts.Remove(filePath);
                }
            }
        }
    }

    private static bool IsTemporaryFile(string filePath)
    {
        var fileName = Path.GetFileName(filePath).ToLowerInvariant();

        // Office temporary files
        if (fileName.StartsWith("~$") || fileName.Contains("~$"))
            return true;

        // Windows system and cache files
        var systemFiles = new[]
        {
            "thumb.db",           // Windows thumbnail cache
            "thumbs.db",          // Alternative thumbnail cache
            "desktop.ini",        // Desktop settings
            ".ds_store",          // macOS directory settings
            "folder.jpg",         // Windows folder image
            "folder.gif",         // Windows folder image
            "albumartsmall.jpg",  // Windows media folder art
            "albumart.jpg",       // Windows media folder art
            "autorun.inf",        // Auto-run configuration
            ".trashes",           // macOS trash
            ".fseventsd",         // macOS file system events
            ".documentrevisions-v100", // macOS document revisions
            ".temporaryitems",    // macOS temporary items
            ".apdisk",           // macOS disk image temporary
            ".appledouble",      // macOS resource fork
            ".lsoverride",       // macOS launch services override
            "icon?",             // macOS custom icons
            ".volumeicon.icns",  // macOS volume icons
            ".appledb",          // macOS database
            ".applesingle",      // macOS single fork
            ".metadata_never_index", // macOS metadata
            ".ql_disablethumbnails", // macOS Quick Look
            ".ql_disablecache"   // macOS Quick Look cache
        };

        if (systemFiles.Contains(fileName))
            return true;

        // Files with temporary extensions
        var tempExtensions = new[]
        {
            ".tmp",
            ".temp",
            ".bak",
            ".backup",
            ".old",
            ".orig",
            ".swp",
            ".swo",
            ".lock",
            ".lck",
            ".part",
            ".partial",
            ".crdownload",
            ".download",
            ".tmpdownload"
        };

        var extension = Path.GetExtension(fileName);
        return tempExtensions.Contains(extension.ToLowerInvariant());
    }
}
