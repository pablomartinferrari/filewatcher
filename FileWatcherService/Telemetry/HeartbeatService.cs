using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FileWatcherService;

/// <summary>
/// Emits a FileWatcherHeartbeat log every minute so Azure can alert when heartbeats stop.
/// </summary>
public sealed class HeartbeatService : BackgroundService
{
    private readonly TelemetryState _telemetry;
    private readonly FileLedger _ledger;
    private readonly FileWatcherOptions _options;
    private readonly ILogger<HeartbeatService> _logger;

    public HeartbeatService(
        TelemetryState telemetry,
        FileLedger ledger,
        IOptions<FileWatcherOptions> options,
        ILogger<HeartbeatService> logger)
    {
        _telemetry = telemetry;
        _ledger = ledger;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(15, _options.HeartbeatIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            Emit();
            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal void Emit()
    {
        _telemetry.LastHeartbeatUtc = DateTimeOffset.UtcNow;
        _telemetry.BacklogCount = _ledger.CountBacklog();

        var lastSuccess = _telemetry.LastSuccessUtc ?? _ledger.LastSuccessfulUploadUtc;
        var lastSuccessFile = _telemetry.LastSuccessFile ?? _ledger.LastSuccessfulFile;

        _logger.LogInformation(
            TelemetryEvents.HeartbeatId,
            "{EventName} instance={Instance} backlog={Backlog} lastSuccessUtc={LastSuccessUtc} lastSuccessFile={LastSuccessFile} secondsSinceLastSuccess={SecondsSinceLastSuccess} lastError={LastError} lastErrorUtc={LastErrorUtc} lastErrorCode={LastErrorCode} healthOk={HealthOk} shareReachable={ShareReachable} shareStatus={ShareStatus} shareDegraded={ShareDegraded} lastReconcileOutcome={LastReconcileOutcome} lastReconcileUtc={LastReconcileUtc}",
            TelemetryEvents.Heartbeat,
            _options.InstanceName ?? InstanceNameResolver.DefaultInstanceName,
            _telemetry.BacklogCount,
            lastSuccess,
            lastSuccessFile,
            (int)_telemetry.SecondsSinceLastSuccess,
            _telemetry.LastError,
            _telemetry.LastErrorUtc,
            _telemetry.LastErrorCode,
            _telemetry.OverallHealthOk,
            _telemetry.ShareReachable,
            _telemetry.WatchPathStatus,
            _telemetry.ShareDegraded,
            _telemetry.LastReconcileOutcome,
            _telemetry.LastReconcileUtc);
    }
}
