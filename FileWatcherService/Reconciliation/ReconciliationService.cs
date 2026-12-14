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
        var instance = _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName;
        var discoveredCount = 0;
        var queuedCount = 0;
        var skippedCount = 0;
        var enumeratedCount = 0;
        var backlog = 0;

        try
        {
            if (!Directory.Exists(_options.WatchPath))
            {
                _logger.LogWarning(
                    "Watch directory does not exist during reconcile: {WatchPath}. Still attempting enumeration (UNC Directory.Exists can be wrong).",
                    _options.WatchPath);
            }

            var discovered = FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories);
            discoveredCount = discovered.Files.Count;
            skippedCount = discovered.SkippedFolders.Count;
            enumeratedCount = discovered.EnumeratedFolders.Count;
            ReportSkippedFolders(discovered);

            using (_ledger.BeginBulkUpdate())
            {
                foreach (var file in discovered.Files)
                {
                    var spPath = SharePointPathMapper.GetSharePointPath(
                        _options.WatchPath, file.FullPath, _options.SharePointFolderPath);
                    _ledger.MarkSeen(file.FullPath, file.Size, new DateTimeOffset(file.LastWriteUtc, TimeSpan.Zero), spPath);
                }
            }

            var needed = FolderReconciler.FindFilesNeedingUpload(
                discovered.Files,
                _ledger,
                DateTime.UtcNow,
                _options.MaxBackoffSeconds);
            queuedCount = needed.Count;

            backlog = FolderReconciler.CountPendingBacklog(discovered.Files, _ledger);
            _telemetry.BacklogCount = backlog;
            _telemetry.HydrateFromLedger(_ledger);

            if (discoveredCount == 0)
            {
                _logger.LogWarning(
                    "{EventName} instance={Instance} discovered={Discovered} queued={Queued} enumeratedFolders={Enumerated} skippedFolders={Skipped} watchPath={WatchPath}. Empty discovery — check share permissions, DFS/reparse subfolders, and whether the service account can list the UNC path.",
                    TelemetryEvents.ReconcileSummary,
                    instance,
                    discoveredCount,
                    queuedCount,
                    enumeratedCount,
                    skippedCount,
                    _options.WatchPath);
            }
            else
            {
                _logger.LogInformation(
                    "Reconciliation scan found {Discovered} files, {Needed} needing upload, backlog={Backlog}, skippedFolders={SkippedCount}. Last success: {LastSuccess} ({LastFile})",
                    discoveredCount,
                    queuedCount,
                    backlog,
                    skippedCount,
                    _ledger.LastSuccessfulUploadUtc,
                    _ledger.LastSuccessfulFile);
            }

            if (needed.Count > 0)
            {
                await _coordinator.ProcessManyAsync(needed, cancellationToken);
                _telemetry.BacklogCount = FolderReconciler.CountPendingBacklog(
                    FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories).Files,
                    _ledger);
                backlog = (int)_telemetry.BacklogCount;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reconciliation run failed.");
        }

        _logger.LogWarning(
            TelemetryEvents.ReconcileSummaryId,
            "{EventName} instance={Instance} discovered={Discovered} queued={Queued} backlog={Backlog} skippedFolders={Skipped} enumeratedFolders={Enumerated} watchPath={WatchPath}",
            TelemetryEvents.ReconcileSummary,
            instance,
            discoveredCount,
            queuedCount,
            backlog,
            skippedCount,
            enumeratedCount,
            _options.WatchPath);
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
