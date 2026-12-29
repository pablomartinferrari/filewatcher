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
    private readonly WatchPathHealth _health;
    private readonly CatchUpSignal _catchUp;
    private readonly IDirectoryListing _listing;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<ReconciliationService> _logger;
    private readonly HashSet<string> _skippedFolders = new(StringComparer.OrdinalIgnoreCase);

    public ReconciliationService(
        UploadCoordinator coordinator,
        FileLedger ledger,
        TelemetryState telemetry,
        WatchPathHealth health,
        CatchUpSignal catchUp,
        IDirectoryListing listing,
        IOptions<FileWatcherOptions> options,
        ILogger<ReconciliationService> logger)
    {
        _coordinator = coordinator;
        _ledger = ledger;
        _telemetry = telemetry;
        _health = health;
        _catchUp = catchUp;
        _listing = listing;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.ReconcileIntervalMinutes));

        await ReconcileAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var delay = Task.Delay(interval, waitCts.Token);
            var catchUp = _catchUp.WaitAsync(waitCts.Token);
            var completed = await Task.WhenAny(delay, catchUp);
            waitCts.Cancel();
            try
            {
                await completed;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // The other waiter was cancelled; continue.
            }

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
        var unreachableCount = 0;
        var backlog = 0;
        var outcome = "Failed";

        try
        {
            var discovered = FolderReconciler.Discover(
                _options.WatchPath,
                _options.IncludeSubdirectories,
                _listing);
            discoveredCount = discovered.Files.Count;
            skippedCount = discovered.SkippedFolders.Count;
            enumeratedCount = discovered.EnumeratedFolders.Count;
            unreachableCount = discovered.UnreachableFolders.Count;
            _telemetry.LastReconcileUtc = DateTimeOffset.UtcNow;
            _telemetry.UnreachableFolderCount = unreachableCount;

            if (discovered.RootUnreachable)
            {
                outcome = "Unreachable";
                _telemetry.LastReconcileOutcome = outcome;
                _health.MarkUnreachable(
                    _options.WatchPath,
                    error: "Watch path could not be enumerated.");
                LogReconcileSummary(instance, discoveredCount, queuedCount, backlog, skippedCount, enumeratedCount, unreachableCount, outcome);
                return;
            }

            ReportSkippedFolders(discovered);

            if (discovered.IsPartial)
            {
                outcome = "Partial";
                _health.MarkPartial(
                    _options.WatchPath,
                    unreachableCount,
                    discoveredCount,
                    enumeratedCount,
                    skippedCount);
            }
            else
            {
                outcome = discoveredCount == 0 ? "Empty" : "Ok";
                _health.MarkHealthy(_options.WatchPath, "Reconcile completed.");
            }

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
            _telemetry.LastReconcileOutcome = outcome;

            if (discoveredCount == 0 && outcome == "Empty")
            {
                _logger.LogWarning(
                    "{EventName} instance={Instance} outcome={Outcome} discovered={Discovered} queued={Queued} enumeratedFolders={Enumerated} skippedFolders={Skipped} unreachableFolders={Unreachable} watchPath={WatchPath}. Empty discovery — check share permissions, DFS/reparse subfolders, and whether the service account can list the UNC path.",
                    TelemetryEvents.ReconcileSummary,
                    instance,
                    outcome,
                    discoveredCount,
                    queuedCount,
                    enumeratedCount,
                    skippedCount,
                    unreachableCount,
                    _options.WatchPath);
            }
            else if (outcome == "Partial")
            {
                _logger.LogWarning(
                    "Reconciliation scan was partial: {Discovered} files, {Needed} needing upload, backlog={Backlog}, skippedFolders={SkippedCount}, unreachableFolders={Unreachable}. Last success: {LastSuccess} ({LastFile})",
                    discoveredCount,
                    queuedCount,
                    backlog,
                    skippedCount,
                    unreachableCount,
                    _ledger.LastSuccessfulUploadUtc,
                    _ledger.LastSuccessfulFile);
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
                    FolderReconciler.Discover(_options.WatchPath, _options.IncludeSubdirectories, _listing).Files,
                    _ledger);
                backlog = (int)_telemetry.BacklogCount;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (NetworkPathError.IsShareUnreachable(ex))
        {
            outcome = "Unreachable";
            _telemetry.LastReconcileUtc = DateTimeOffset.UtcNow;
            _telemetry.LastReconcileOutcome = outcome;
            _health.MarkUnreachable(_options.WatchPath, ex);
            _logger.LogError(ex, "Reconciliation run could not reach the watch path.");
        }
        catch (Exception ex)
        {
            outcome = "Failed";
            _telemetry.LastReconcileUtc = DateTimeOffset.UtcNow;
            _telemetry.LastReconcileOutcome = outcome;
            _logger.LogError(ex, "Reconciliation run failed.");
        }

        LogReconcileSummary(instance, discoveredCount, queuedCount, backlog, skippedCount, enumeratedCount, unreachableCount, outcome);
    }

    private void LogReconcileSummary(
        string instance,
        int discoveredCount,
        int queuedCount,
        int backlog,
        int skippedCount,
        int enumeratedCount,
        int unreachableCount,
        string outcome)
    {
        // Keep FileWatcherReconcileSummary on every run (Warning so Event Log shows it).
        // Partial/Unreachable/Empty/Failed also emit dedicated share events.
        _logger.Log(
            LogLevel.Warning,
            TelemetryEvents.ReconcileSummaryId,
            "{EventName} instance={Instance} outcome={Outcome} discovered={Discovered} queued={Queued} backlog={Backlog} skippedFolders={Skipped} enumeratedFolders={Enumerated} unreachableFolders={Unreachable} watchPath={WatchPath}",
            TelemetryEvents.ReconcileSummary,
            instance,
            outcome,
            discoveredCount,
            queuedCount,
            backlog,
            skippedCount,
            enumeratedCount,
            unreachableCount,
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
