using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Share/watch-path health that heartbeats and alerts can see. Transitions emit telemetry events.
/// </summary>
public sealed class WatchPathHealth
{
    private readonly TelemetryState _telemetry;
    private readonly CatchUpSignal _catchUp;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<WatchPathHealth> _logger;
    private readonly object _sync = new();
    private WatchPathStatus _status = WatchPathStatus.Unknown;
    private string? _lastError;

    public WatchPathHealth(
        TelemetryState telemetry,
        CatchUpSignal catchUp,
        IOptions<FileWatcherOptions> options,
        ILogger<WatchPathHealth> logger)
    {
        _telemetry = telemetry;
        _catchUp = catchUp;
        _options = options.Value;
        _logger = logger;
    }

    public WatchPathStatus Status
    {
        get { lock (_sync) return _status; }
    }

    public string? LastError
    {
        get { lock (_sync) return _lastError; }
    }

    public bool IsDegraded => Status is WatchPathStatus.Unreachable
        or WatchPathStatus.Partial
        or WatchPathStatus.WatcherError;

    public void MarkUnreachable(string watchPath, Exception? exception = null, string? error = null)
    {
        var message = error ?? exception?.Message ?? "Watch path is unreachable.";
        var previous = SetStatus(WatchPathStatus.Unreachable, reachable: false, degraded: true, message);
        if (previous == WatchPathStatus.Unreachable)
            return;

        _logger.LogError(
            TelemetryEvents.ShareUnreachableId,
            exception,
            "{EventName} instance={Instance} watchPath={WatchPath} error={Error}",
            TelemetryEvents.ShareUnreachable,
            InstanceName,
            watchPath,
            message);
    }

    public void MarkPartial(string watchPath, int unreachableFolderCount, int discovered, int enumerated, int skippedAccessDenied)
    {
        var message = $"{unreachableFolderCount} folder(s) unreachable during reconcile.";
        SetStatus(WatchPathStatus.Partial, reachable: true, degraded: true, message);

        _logger.LogWarning(
            TelemetryEvents.PartialScanId,
            "{EventName} instance={Instance} watchPath={WatchPath} unreachableFolders={Unreachable} discovered={Discovered} enumeratedFolders={Enumerated} skippedFolders={Skipped}",
            TelemetryEvents.PartialScan,
            InstanceName,
            watchPath,
            unreachableFolderCount,
            discovered,
            enumerated,
            skippedAccessDenied);
    }

    public void MarkWatcherError(string watchPath, Exception? exception = null)
    {
        var message = exception?.Message ?? "FileSystemWatcher error.";
        var previous = SetStatus(WatchPathStatus.WatcherError, reachable: true, degraded: true, message);
        if (previous == WatchPathStatus.WatcherError)
            return;

        _logger.LogError(
            TelemetryEvents.WatcherErrorId,
            exception,
            "{EventName} instance={Instance} watchPath={WatchPath} error={Error}",
            TelemetryEvents.WatcherError,
            InstanceName,
            watchPath,
            message);
    }

    public void MarkHealthy(string watchPath, string? reason = null)
    {
        WatchPathStatus previous;
        lock (_sync)
        {
            previous = _status;
        }

        SetStatus(WatchPathStatus.Healthy, reachable: true, degraded: false, error: null);

        if (previous is WatchPathStatus.Unreachable or WatchPathStatus.Partial or WatchPathStatus.WatcherError)
        {
            _logger.LogWarning(
                TelemetryEvents.ShareRecoveredId,
                "{EventName} instance={Instance} watchPath={WatchPath} previousStatus={Previous} reason={Reason}",
                TelemetryEvents.ShareRecovered,
                InstanceName,
                watchPath,
                previous,
                reason ?? "Watch path is reachable again.");
            _catchUp.Request();
        }
    }

    private WatchPathStatus SetStatus(WatchPathStatus status, bool reachable, bool degraded, string? error)
    {
        lock (_sync)
        {
            var previous = _status;
            _status = status;
            _lastError = error;
            _telemetry.WatchPathStatus = status;
            _telemetry.ShareReachable = reachable;
            _telemetry.ShareDegraded = degraded;
            _telemetry.WatchPathError = error;
            return previous;
        }
    }

    private string InstanceName =>
        _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName;
}
