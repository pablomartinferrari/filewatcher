using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Creates and re-creates the directory watcher. An unreachable share is retried, never fatal.
/// </summary>
public sealed class WatchPathSupervisor : IDisposable
{
    private readonly IWatchPathProbe _probe;
    private readonly IPathWatcherFactory _factory;
    private readonly WatchPathHealth _health;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<WatchPathSupervisor> _logger;
    private readonly object _sync = new();
    private IPathWatcher? _watcher;
    private bool _needsRecreate;
    private DateTimeOffset _nextAttemptUtc = DateTimeOffset.MinValue;
    private TimeSpan _backoff;
    private int _createDirectoryCalls;

    public WatchPathSupervisor(
        IWatchPathProbe probe,
        IPathWatcherFactory factory,
        WatchPathHealth health,
        IOptions<FileWatcherOptions> options,
        ILogger<WatchPathSupervisor> logger)
    {
        _probe = probe;
        _factory = factory;
        _health = health;
        _options = options.Value;
        _logger = logger;
        _backoff = TimeSpan.FromSeconds(Math.Max(1, _options.ShareRetryInitialSeconds));
    }

    public event FileSystemEventHandler? FileCreated;
    public event FileSystemEventHandler? FileChanged;

    public bool WatcherIsRunning
    {
        get { lock (_sync) return _watcher is not null && !_needsRecreate; }
    }

    internal int CreateDirectoryCalls => _createDirectoryCalls;

    internal void ForceRetryNow()
    {
        lock (_sync)
        {
            _nextAttemptUtc = DateTimeOffset.MinValue;
        }
    }

    public bool TryEnsureWatcher()
    {
        lock (_sync)
        {
            if (_watcher is not null && !_needsRecreate)
                return true;
            if (DateTimeOffset.UtcNow < _nextAttemptUtc)
                return false;
        }

        try
        {
            if (!EnsureWatchPathExists())
            {
                DisposeWatcher();
                _health.MarkUnreachable(_options.WatchPath, error: "Watch directory does not exist.");
                ScheduleRetry();
                return false;
            }

            var watcher = _factory.Create(_options.WatchPath);
            watcher.IncludeSubdirectories = _options.IncludeSubdirectories;
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            watcher.Created += OnFileCreated;
            watcher.Changed += OnFileChanged;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;

            lock (_sync)
            {
                DisposeWatcherCore();
                _watcher = watcher;
                _needsRecreate = false;
                _backoff = TimeSpan.FromSeconds(Math.Max(1, _options.ShareRetryInitialSeconds));
                _nextAttemptUtc = DateTimeOffset.MinValue;
            }

            _logger.LogInformation(
                "File watcher started. instance={Instance} Monitoring: {WatchPath}, IncludeSubdirs: {IncludeSubdirs}",
                _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
                _options.WatchPath,
                _options.IncludeSubdirectories);
            _health.MarkHealthy(_options.WatchPath, "FileSystemWatcher running.");
            return true;
        }
        catch (Exception ex) when (
            NetworkPathError.IsShareUnreachable(ex)
            || ex is IOException
            || ex is UnauthorizedAccessException)
        {
            DisposeWatcher();
            _health.MarkUnreachable(_options.WatchPath, ex);
            ScheduleRetry();
            return false;
        }
    }

    public void DisposeWatcher()
    {
        lock (_sync)
        {
            DisposeWatcherCore();
            _needsRecreate = true;
        }
    }

    public void Dispose() => DisposeWatcher();

    internal void HandleWatcherError(Exception exception)
    {
        _logger.LogError(
            TelemetryEvents.WatcherErrorId,
            exception,
            "{EventName} instance={Instance} FileSystemWatcher error. The watcher will be re-created.",
            TelemetryEvents.WatcherError,
            _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName);

        lock (_sync)
        {
            _needsRecreate = true;
            _nextAttemptUtc = DateTimeOffset.UtcNow;
        }

        if (NetworkPathError.IsShareUnreachable(exception))
            _health.MarkUnreachable(_options.WatchPath, exception);
        else
            _health.MarkWatcherError(_options.WatchPath, exception);
    }

    private bool EnsureWatchPathExists()
    {
        if (_probe.Exists(_options.WatchPath))
            return true;

        if (!WatchPath.ShouldCreateIfMissing(_options.WatchPath))
        {
            _logger.LogWarning(
                "Watch directory does not exist: {WatchPath}. Remote UNC/DFS roots are not created; retrying.",
                _options.WatchPath);
            return false;
        }

        _logger.LogWarning("Watch directory does not exist: {WatchPath}. Creating it.", _options.WatchPath);
        Interlocked.Increment(ref _createDirectoryCalls);
        _probe.CreateDirectory(_options.WatchPath);
        return _probe.Exists(_options.WatchPath);
    }

    private void ScheduleRetry()
    {
        var initial = Math.Max(1, _options.ShareRetryInitialSeconds);
        var max = Math.Max(initial, _options.ShareRetryMaxSeconds);
        if (_backoff <= TimeSpan.Zero)
            _backoff = TimeSpan.FromSeconds(initial);

        double delaySeconds;
        lock (_sync)
        {
            delaySeconds = _backoff.TotalSeconds;
            _nextAttemptUtc = DateTimeOffset.UtcNow + _backoff;
            _backoff = TimeSpan.FromSeconds(Math.Min(_backoff.TotalSeconds * 2, max));
        }

        _logger.LogWarning(
            "Watch path not ready: {WatchPath}. Retrying in {RetrySeconds}s.",
            _options.WatchPath,
            delaySeconds);
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e) => FileCreated?.Invoke(sender, e);

    private void OnFileChanged(object sender, FileSystemEventArgs e) => FileChanged?.Invoke(sender, e);

    private void OnWatcherError(object sender, ErrorEventArgs e) =>
        HandleWatcherError(e.GetException());

    private void DisposeWatcherCore()
    {
        if (_watcher is null)
            return;

        try
        {
            _watcher.Created -= OnFileCreated;
            _watcher.Changed -= OnFileChanged;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Disposing FileSystemWatcher failed.");
        }

        _watcher = null;
    }
}
