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
    private readonly HashSet<string> _skippedFolders = new(StringComparer.OrdinalIgnoreCase);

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
            ReportSkippedFolders(discovered);
            using (_ledger.BeginBulkUpdate())
            {
                foreach (var file in discovered.Files)
                {
                    var spPath = SharePointPathMapper.GetSharePointPath(_options.WatchPath, file.FullPath);
                    _ledger.MarkSeen(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero), spPath);
                }
            }

            var needed = FolderReconciler.FindFilesNeedingUpload(
                discovered.Files,
                _ledger,
                DateTime.UtcNow,
                _options.MaxBackoffSeconds);

            var backlog = FolderReconciler.CountPendingBacklog(discovered.Files, _ledger);
            _telemetry.BacklogCount = backlog;
            _telemetry.HydrateFromLedger(_ledger);

            _logger.LogInformation(
                "Reconciliation scan found {Discovered} files, {Needed} needing upload, backlog={Backlog}, skippedFolders={SkippedCount}. Last success: {LastSuccess} ({LastFile})",
                discovered.Files.Count,
                needed.Count,
                backlog,
                discovered.SkippedFolders.Count,
                _ledger.LastSuccessfulUploadUtc,
                _ledger.LastSuccessfulFile);

            if (needed.Count == 0)
                return;

            await _coordinator.ProcessManyAsync(needed, cancellationToken);

            _telemetry.BacklogCount = FolderReconciler.CountPendingBacklog(
                FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories).Files,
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

    private void ReportSkippedFolders(DiscoveryResult discovery)
    {
        var instance = _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName;
        _telemetry.SkippedFolderCount = discovery.SkippedFolders.Count;

        var thisRun = new HashSet<string>(discovery.SkippedFolders, StringComparer.OrdinalIgnoreCase);
        var enumerated = new HashSet<string>(discovery.EnumeratedFolders, StringComparer.OrdinalIgnoreCase);

        foreach (var folder in discovery.SkippedFolders)
        {
            if (_skippedFolders.Add(folder))
            {
                _logger.LogWarning(
                    TelemetryEvents.SkippedFolderId,
                    "{EventName} instance={Instance} Skipping folder that the service account cannot read: {Folder}",
                    TelemetryEvents.SkippedFolder,
                    instance,
                    folder);
            }
        }

        var recovered = new List<string>();
        foreach (var previously in _skippedFolders)
        {
            if (thisRun.Contains(previously))
                continue;

            if (enumerated.Contains(previously))
            {
                _logger.LogInformation(
                    TelemetryEvents.SkippedFolderRecoveredId,
                    "{EventName} instance={Instance} Previously skipped folder is readable again: {Folder}",
                    TelemetryEvents.SkippedFolderRecovered,
                    instance,
                    previously);
                recovered.Add(previously);
            }
            else if (!Directory.Exists(previously))
            {
                recovered.Add(previously);
            }
        }

        foreach (var folder in recovered)
            _skippedFolders.Remove(folder);

        _logger.LogInformation(
            TelemetryEvents.ReconcileSkippedFoldersId,
            "{EventName} instance={Instance} skippedFolders={SkippedCount}",
            TelemetryEvents.ReconcileSkippedFolders,
            instance,
            discovery.SkippedFolders.Count);
    }
}
