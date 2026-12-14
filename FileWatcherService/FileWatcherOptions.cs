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
    /// JSON ledger path. Empty uses %ProgramData%\FileWatcherService\ledger.json.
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
}
