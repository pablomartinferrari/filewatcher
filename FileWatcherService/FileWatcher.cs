using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Service that watches a directory for new files and uploads them to SharePoint
/// </summary>
public class FileWatcher : BackgroundService
{
    private readonly ILogger<FileWatcher> _logger;
    private readonly UploadCoordinator _coordinator;
    private readonly FileWatcherOptions _options;
    private FileSystemWatcher? _watcher;
    private readonly Dictionary<string, DateTime> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int retryCount, DateTime lastAttempt)> _retryAttempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _processGate = new(1, 1);

    public FileWatcher(
        ILogger<FileWatcher> logger,
        UploadCoordinator coordinator,
        IOptions<FileWatcherOptions> options)
    {
        _logger = logger;
        _coordinator = coordinator;
        _options = options.Value;

        if (string.IsNullOrWhiteSpace(_options.WatchPath))
            throw new ArgumentNullException("FileWatcher:WatchPath configuration is required");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!Directory.Exists(_options.WatchPath))
            {
                _logger.LogWarning("Watch directory does not exist: {WatchPath}. Creating it.", _options.WatchPath);
                Directory.CreateDirectory(_options.WatchPath);
            }

            InitializeFileWatcher();

            _logger.LogInformation(
                "File watcher started. instance={Instance} Monitoring: {WatchPath}, IncludeSubdirs: {IncludeSubdirs}",
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                _options.WatchPath, _options.IncludeSubdirectories);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await ProcessPendingFilesAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in file watcher execution");
            throw;
        }
        finally
        {
            _watcher?.Dispose();
        }
    }

    private void InitializeFileWatcher()
    {
        _watcher = new FileSystemWatcher(_options.WatchPath)
        {
            IncludeSubdirectories = _options.IncludeSubdirectories,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true
        };

        _watcher.Created += OnFileCreated;
        _watcher.Changed += OnFileChanged;
        _watcher.Error += OnWatcherError;
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        _logger.LogDebug("File created: {FilePath}", e.FullPath);
        AddOrUpdatePendingFile(e.FullPath);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (File.Exists(e.FullPath) && FileFilters.ShouldWatch(e.FullPath))
        {
            _logger.LogDebug("File changed: {FilePath}", e.FullPath);
            AddOrUpdatePendingFile(e.FullPath);
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        _logger.LogError(e.GetException(), "FileSystemWatcher error occurred. Catch-up reconciliation will recover missed files.");
    }

    private void AddOrUpdatePendingFile(string filePath)
    {
        if (!FileFilters.ShouldWatch(filePath))
            return;

        lock (_pendingFiles)
        {
            _pendingFiles[filePath] = DateTime.UtcNow;
        }
    }

    private async Task ProcessPendingFilesAsync(CancellationToken cancellationToken)
    {
        if (!await _processGate.WaitAsync(0, cancellationToken))
            return;

        try
        {
            var filesToProcess = new List<string>();

            lock (_pendingFiles)
            {
                lock (_retryAttempts)
                {
                    var cutoffTime = DateTime.UtcNow.AddMilliseconds(-_options.FileWriteDelayMs);
                    var now = DateTime.UtcNow;

                    foreach (var kvp in _pendingFiles)
                    {
                        if (!File.Exists(kvp.Key))
                            continue;

                        var isInitialDelayPassed = kvp.Value <= cutoffTime;
                        var isRetryDelayPassed = true;
                        if (_retryAttempts.TryGetValue(kvp.Key, out var retryInfo))
                        {
                            var (retryCount, lastAttempt) = retryInfo;
                            var backoffSeconds = Math.Min(Math.Pow(2, retryCount), 300);
                            var nextRetryTime = lastAttempt.AddSeconds(backoffSeconds);
                            isRetryDelayPassed = now >= nextRetryTime;
                        }

                        if (isInitialDelayPassed && isRetryDelayPassed)
                            filesToProcess.Add(kvp.Key);
                    }

                    foreach (var file in filesToProcess)
                        _pendingFiles.Remove(file);
                }
            }

            foreach (var filePath in filesToProcess)
            {
                try
                {
                    await _coordinator.ProcessFileAsync(filePath, cancellationToken);
                    lock (_retryAttempts)
                    {
                        _retryAttempts.Remove(filePath);
                    }
                }
                catch (IOException ex)
                {
                    HandleLockedFile(filePath, ex);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
            }
        }
        finally
        {
            _processGate.Release();
        }
    }

    private void HandleLockedFile(string filePath, IOException ex)
    {
        lock (_retryAttempts)
        {
            var (retryCount, _) = _retryAttempts.GetValueOrDefault(filePath, (0, DateTime.MinValue));
            retryCount++;
            _retryAttempts[filePath] = (retryCount, DateTime.UtcNow);

            if (retryCount >= _options.MaxRetryAttempts)
            {
                _logger.LogError(ex, "File still in use after {MaxRetries} attempts, giving up live retry (catch-up will try later): {FilePath}",
                    _options.MaxRetryAttempts, filePath);
                _retryAttempts.Remove(filePath);
                return;
            }

            var backoffSeconds = Math.Min(Math.Pow(2, retryCount), 300);
            _logger.LogWarning(ex, "File still in use, will retry in {BackoffSeconds}s (attempt {Attempt}/{Max}): {FilePath}",
                backoffSeconds, retryCount, _options.MaxRetryAttempts, filePath);
        }

        AddOrUpdatePendingFile(filePath);
    }
}
