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
    private readonly WatchPathSupervisor _supervisor;
    private readonly FatalProcessExit _fatal;
    private readonly IHostLifetime? _lifetime;
    private readonly Dictionary<string, DateTime> _pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int retryCount, DateTime lastAttempt)> _retryAttempts = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _processGate = new(1, 1);

    public FileWatcher(
        ILogger<FileWatcher> logger,
        UploadCoordinator coordinator,
        IOptions<FileWatcherOptions> options,
        WatchPathSupervisor supervisor,
        FatalProcessExit fatal,
        IHostLifetime? lifetime = null)
    {
        _logger = logger;
        _coordinator = coordinator;
        _options = options.Value;
        _supervisor = supervisor;
        _fatal = fatal;
        _lifetime = lifetime;

        if (string.IsNullOrWhiteSpace(_options.WatchPath))
            throw new ArgumentNullException("FileWatcher:WatchPath configuration is required");

        _supervisor.FileCreated += OnFileCreated;
        _supervisor.FileChanged += OnFileChanged;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                _supervisor.TryEnsureWatcher();
                await ProcessPendingFilesAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(
                TelemetryEvents.FatalExitId,
                ex,
                "{EventName} instance={Instance} File watcher failed fatally and will exit so Windows service recovery can restart it.",
                TelemetryEvents.FatalExit,
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName);
            _fatal.MarkFailed(_lifetime);
            throw;
        }
        finally
        {
            _supervisor.FileCreated -= OnFileCreated;
            _supervisor.FileChanged -= OnFileChanged;
            _supervisor.DisposeWatcher();
        }
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        _logger.LogDebug("File created: {FilePath}", e.FullPath);
        AddOrUpdatePendingFile(e.FullPath);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (TryFileExists(e.FullPath) && FileFilters.ShouldWatch(e.FullPath))
        {
            _logger.LogDebug("File changed: {FilePath}", e.FullPath);
            AddOrUpdatePendingFile(e.FullPath);
        }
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
                        if (!TryFileExists(kvp.Key))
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
                catch (IOException ex) when (NetworkPathError.IsShareUnreachable(ex))
                {
                    _logger.LogWarning(ex, "Share unreachable while processing {FilePath}; will retry after backoff.", filePath);
                    HandleLockedFile(filePath, ex);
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

    private static bool TryFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
