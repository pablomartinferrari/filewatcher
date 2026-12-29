namespace FileWatcherService;

/// <summary>
/// Process-wide telemetry snapshot used by heartbeats and observable metrics.
/// </summary>
public sealed class TelemetryState
{
    private static readonly DateTimeOffset ProcessStartUtc = DateTimeOffset.UtcNow;
    private long _backlogCount;
    private long _skippedFolderCount;

    public DateTimeOffset? LastSuccessUtc { get; private set; }
    public string? LastSuccessFile { get; private set; }
    public DateTimeOffset? LastErrorUtc { get; private set; }
    public string? LastError { get; private set; }
    public string? LastErrorCode { get; private set; }
    public DateTimeOffset? LastHeartbeatUtc { get; set; }
    public DateTimeOffset? LastHealthCheckUtc { get; set; }
    public bool LastHealthCheckSucceeded { get; set; }
    public WatchPathStatus WatchPathStatus { get; set; }
    public bool ShareReachable { get; set; } = true;
    public bool ShareDegraded { get; set; }
    public string? WatchPathError { get; set; }
    public DateTimeOffset? LastReconcileUtc { get; set; }
    public string LastReconcileOutcome { get; set; } = "None";
    public int UnreachableFolderCount { get; set; }

    /// <summary>
    /// Graph health and watch-path health. A down share must not report healthOk=True.
    /// </summary>
    public bool OverallHealthOk => LastHealthCheckSucceeded && !ShareDegraded;

    public long BacklogCount
    {
        get => Interlocked.Read(ref _backlogCount);
        set => Interlocked.Exchange(ref _backlogCount, value);
    }

    public long SkippedFolderCount
    {
        get => Interlocked.Read(ref _skippedFolderCount);
        set => Interlocked.Exchange(ref _skippedFolderCount, value);
    }

    public double SecondsSinceLastSuccess
    {
        get
        {
            var last = LastSuccessUtc ?? ProcessStartUtc;
            return Math.Max(0, (DateTimeOffset.UtcNow - last).TotalSeconds);
        }
    }

    public void RecordSuccess(string filePath, DateTimeOffset? uploadedUtc = null)
    {
        LastSuccessUtc = uploadedUtc ?? DateTimeOffset.UtcNow;
        LastSuccessFile = filePath;
    }

    public void RecordError(string error, string? errorCode = null)
    {
        LastErrorUtc = DateTimeOffset.UtcNow;
        LastError = error;
        LastErrorCode = errorCode;
    }

    public void HydrateFromLedger(FileLedger ledger)
    {
        LastSuccessUtc = ledger.LastSuccessfulUploadUtc;
        LastSuccessFile = ledger.LastSuccessfulFile;
        BacklogCount = ledger.CountBacklog();
    }
}
