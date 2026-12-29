namespace FileWatcherService;

/// <summary>
/// Configuration for the file watcher, ledger, catch-up, and heartbeat.
/// Existing keys keep their previous defaults so current appsettings.json files remain valid.
/// </summary>
public sealed class FileWatcherOptions
{
    public const string SectionName = "FileWatcher";

    public string WatchPath { get; set; } = @"C:\temp";
    public bool IncludeSubdirectories { get; set; } = true;
    public int FileWriteDelayMs { get; set; } = 5000;

    /// <summary>
    /// Distinguishes this copy in App Insights (cloud_RoleInstance / instance dimension).
    /// Empty uses the Windows service name when available, otherwise "default".
    /// </summary>
    public string? InstanceName { get; set; }

    /// <summary>
    /// JSON ledger path. Empty uses %ProgramData%\FileWatcherService\&lt;instance&gt;\ledger.json.
    /// Each running copy on the same server must use its own ledger file.
    /// </summary>
    public string? LedgerPath { get; set; }

    public int ReconcileIntervalMinutes { get; set; } = 15;
    public int MaxConcurrentUploads { get; set; } = 2;
    public int MaxRetryAttempts { get; set; } = 10;
    public bool SkipIfExistsInSharePoint { get; set; }
    public int HealthCheckIntervalMinutes { get; set; } = 5;
    public int HeartbeatIntervalSeconds { get; set; } = 60;
    public int UploadTimeoutMinutes { get; set; } = 5;
    public int MaxBackoffSeconds { get; set; } = 900;

    /// <summary>
    /// First delay before retrying an unreachable watch path. Doubles up to ShareRetryMaxSeconds.
    /// </summary>
    public int ShareRetryInitialSeconds { get; set; } = 5;

    /// <summary>
    /// Cap on watch-path retry backoff (seconds).
    /// </summary>
    public int ShareRetryMaxSeconds { get; set; } = 60;

    /// <summary>
    /// Optional library-relative folder prefix from SharePoint:FolderPath
    /// (or ETCStorage.Commercial.FolderPath). Empty keeps watch-folder-name-only paths.
    /// </summary>
    public string? SharePointFolderPath { get; set; }
}
