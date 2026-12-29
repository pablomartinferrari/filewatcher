using Microsoft.Extensions.Logging;

namespace FileWatcherService;

/// <summary>
/// Well-known log event names. Keep these stable — Azure alert KQL queries match on them.
/// </summary>
public static class TelemetryEvents
{
    public const string Heartbeat = "FileWatcherHeartbeat";
    public const string SharePointAuthFailure = "SharePointAuthFailure";
    public const string SharePointSecretExpiring = "SharePointSecretExpiring";
    public const string UploadFailure = "FileWatcherUploadFailure";
    public const string HealthCheckOk = "SharePointHealthCheckOk";
    public const string SkippedFolder = "FileWatcherSkippedFolder";
    public const string SkippedFolderRecovered = "FileWatcherSkippedFolderRecovered";
    public const string ReconcileSkippedFolders = "FileWatcherReconcileSkippedFolders";
    public const string ReconcileSummary = "FileWatcherReconcileSummary";
    public const string ShareUnreachable = "FileWatcherShareUnreachable";
    public const string ShareRecovered = "FileWatcherShareRecovered";
    public const string PartialScan = "FileWatcherPartialScan";
    public const string WatcherError = "FileWatcherWatcherError";
    public const string FatalExit = "FileWatcherFatalExit";

    public static readonly EventId HeartbeatId = new(1000, Heartbeat);
    public static readonly EventId AuthFailureId = new(2001, SharePointAuthFailure);
    public static readonly EventId SecretExpiringId = new(2002, SharePointSecretExpiring);
    public static readonly EventId UploadFailureId = new(3001, UploadFailure);
    public static readonly EventId HealthCheckOkId = new(2000, HealthCheckOk);
    public static readonly EventId SkippedFolderId = new(4001, SkippedFolder);
    public static readonly EventId SkippedFolderRecoveredId = new(4002, SkippedFolderRecovered);
    public static readonly EventId ReconcileSkippedFoldersId = new(4000, ReconcileSkippedFolders);
    public static readonly EventId ReconcileSummaryId = new(4003, ReconcileSummary);
    public static readonly EventId ShareUnreachableId = new(5001, ShareUnreachable);
    public static readonly EventId ShareRecoveredId = new(5002, ShareRecovered);
    public static readonly EventId PartialScanId = new(5003, PartialScan);
    public static readonly EventId WatcherErrorId = new(5004, WatcherError);
    public static readonly EventId FatalExitId = new(5005, FatalExit);
}
