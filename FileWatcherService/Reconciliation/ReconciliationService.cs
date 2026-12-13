using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// On startup and on a timer, scans the watch folder against the ledger and uploads anything missing or failed.
/// </summary>
public sealed class ReconciliationService : BackgroundService
{
    private readonly UploadCoordinator _coordinator;
    private readonly FileLedger _ledger;
    private readonly TelemetryState _telemetry;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<ReconciliationService> _logger;

    public ReconciliationService(
        UploadCoordinator coordinator,
        FileLedger ledger,
        TelemetryState telemetry,
        IOptions<FileWatcherOptions> options,
        ILogger<ReconciliationService> logger)
    {
        _coordinator = coordinator;
        _ledger = ledger;
        _telemetry = telemetry;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.ReconcileIntervalMinutes));

        await ReconcileAsync(stoppingToken);

        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await ReconcileAsync(stoppingToken);
        }
    }

    internal async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!Directory.Exists(_options.WatchPath))
            {
                _logger.LogWarning("Watch directory does not exist during reconcile: {WatchPath}", _options.WatchPath);
                return;
            }

            var discovered = FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories);
            using (_ledger.BeginBulkUpdate())
            {
                foreach (var file in discovered)
                {
                    var spPath = SharePointPathMapper.GetSharePointPath(_options.WatchPath, file.FullPath);
                    _ledger.MarkSeen(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero), spPath);
                }
            }

            var needed = FolderReconciler.FindFilesNeedingUpload(
                discovered,
                _ledger,
                DateTime.UtcNow,
                _options.MaxBackoffSeconds);

            var backlog = FolderReconciler.CountPendingBacklog(discovered, _ledger);
            _telemetry.BacklogCount = backlog;
            _telemetry.HydrateFromLedger(_ledger);

            _logger.LogInformation(
                "Reconciliation scan found {Discovered} files, {Needed} needing upload, backlog={Backlog}. Last success: {LastSuccess} ({LastFile})",
                discovered.Count,
                needed.Count,
                backlog,
                _ledger.LastSuccessfulUploadUtc,
                _ledger.LastSuccessfulFile);

            if (needed.Count == 0)
                return;

            await _coordinator.ProcessManyAsync(needed, cancellationToken);

            _telemetry.BacklogCount = FolderReconciler.CountPendingBacklog(
                FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories),
                _ledger);

            _logger.LogInformation(
                "Reconciliation finished. Remaining backlog={Backlog}. Last success: {LastSuccess}",
                _telemetry.BacklogCount,
                _ledger.LastSuccessfulUploadUtc);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reconciliation run failed.");
        }
    }
}
