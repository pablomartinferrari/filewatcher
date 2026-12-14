using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Uploads files with bounded concurrency, durable ledger updates, and App Insights metrics.
/// Shared by live FileSystemWatcher events and periodic catch-up.
/// </summary>
public sealed class UploadCoordinator
{
    private readonly ISharePointUploader _uploader;
    private readonly FileLedger _ledger;
    private readonly TelemetryState _telemetry;
    private readonly FileWatcherMetrics _metrics;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<UploadCoordinator> _logger;
    private readonly SemaphoreSlim _gate;
    private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    public UploadCoordinator(
        ISharePointUploader uploader,
        FileLedger ledger,
        TelemetryState telemetry,
        FileWatcherMetrics metrics,
        IOptions<FileWatcherOptions> options,
        ILogger<UploadCoordinator> logger)
    {
        _uploader = uploader;
        _ledger = ledger;
        _telemetry = telemetry;
        _metrics = metrics;
        _options = options.Value;
        _logger = logger;
        _gate = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentUploads));
    }

    public async Task ProcessFileAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!FileFilters.ShouldWatch(filePath))
            return;

        if (!_inFlight.TryAdd(filePath, 0))
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await ProcessFileCoreAsync(filePath, cancellationToken);
        }
        finally
        {
            _gate.Release();
            _inFlight.TryRemove(filePath, out _);
        }
    }

    public async Task ProcessManyAsync(IEnumerable<string> filePaths, CancellationToken cancellationToken)
    {
        var tasks = new List<Task>();
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tasks.Add(ProcessFileAsync(path, cancellationToken));
        }

        await Task.WhenAll(tasks);
    }

    private async Task ProcessFileCoreAsync(string filePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(filePath))
        {
            _logger.LogWarning("File no longer exists, skipping: {FilePath}", filePath);
            return;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not stat file: {FilePath}", filePath);
            return;
        }

        var lastWrite = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var sharePointPath = SharePointPathMapper.GetSharePointPath(
            _options.WatchPath, filePath, _options.SharePointFolderPath);
        _ledger.MarkSeen(filePath, info.Length, lastWrite, sharePointPath);

        if (_ledger.IsUploadedAndUnchanged(filePath, info.Length, lastWrite))
        {
            _logger.LogDebug("Already uploaded, skipping: {FilePath}", filePath);
            return;
        }

        if (!TryOpenForRead(filePath, out var lockError))
        {
            _ledger.MarkFailed(filePath, lockError ?? "File is locked or unreadable.");
            _logger.LogWarning("File is not ready for upload: {FilePath} ({Error})", filePath, lockError);
            return;
        }

        if (_options.SkipIfExistsInSharePoint)
        {
            try
            {
                if (await _uploader.RemoteFileExistsAsync(filePath, cancellationToken))
                {
                    _ledger.MarkSkippedRemoteExists(filePath, info.Length, lastWrite, sharePointPath);
                    _logger.LogInformation("File already exists in SharePoint, skipping upload: {FilePath} -> {SharePointPath}", filePath, sharePointPath);
                    _telemetry.BacklogCount = _ledger.CountBacklog();
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SharePoint exists check failed for {FilePath}; will attempt upload.", filePath);
            }
        }

        using var activity = FileWatcherMetrics.ActivitySource.StartActivity("filewatcher.upload", ActivityKind.Client);
        activity?.SetTag("file.path", filePath);
        activity?.SetTag("sharepoint.path", sharePointPath);

        _ledger.MarkInProgress(filePath);
        try
        {
            await _uploader.UploadAsync(filePath, cancellationToken);
            _ledger.MarkUploaded(filePath, info.Length, lastWrite, sharePointPath);
            _telemetry.RecordSuccess(filePath);
            _telemetry.BacklogCount = _ledger.CountBacklog();
            _metrics.RecordUploaded();
            activity?.SetStatus(ActivityStatusCode.Ok);
            _logger.LogInformation("Successfully processed file: {FilePath}", filePath);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            var (code, expired) = Classify(ex);
            _ledger.MarkFailed(filePath, ex.ToString(), code);
            _telemetry.RecordError(ex.Message, code);
            _telemetry.BacklogCount = _ledger.CountBacklog();
            _metrics.RecordFailure();

            if (expired || code is not null && SharePointAuthError.TryClassify(ex.Message, out _, out _))
            {
                _logger.LogError(
                    TelemetryEvents.AuthFailureId,
                    ex,
                    "{EventName} upload failed because Graph credentials are invalid. ErrorCode={ErrorCode} ExpiredSecret={ExpiredSecret} AADSTS={Aadsts} FilePath={FilePath}",
                    TelemetryEvents.SharePointAuthFailure,
                    code,
                    expired,
                    expired ? SharePointAuthError.ExpiredSecretCode : code,
                    filePath);
            }
            else
            {
                _logger.LogError(
                    TelemetryEvents.UploadFailureId,
                    ex,
                    "{EventName} Failed to process file: {FilePath} ErrorCode={ErrorCode}",
                    TelemetryEvents.UploadFailure,
                    filePath,
                    code);
            }
        }
    }

    private static (string? Code, bool Expired) Classify(Exception ex)
    {
        if (ex is SharePointAuthException auth)
            return (auth.ErrorCode, auth.IsExpiredSecret);

        SharePointAuthError.IsAuthFailure(ex, out var code, out var expired);
        return (code, expired);
    }

    private static bool TryOpenForRead(string filePath, out string? error)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}
