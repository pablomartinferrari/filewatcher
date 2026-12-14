namespace FileWatcherService;

public sealed class FileLedgerEntry
{
    public string FilePath { get; set; } = string.Empty;
    public FileLedgerStatus Status { get; set; } = FileLedgerStatus.Pending;
    public DateTimeOffset FirstSeenUtc { get; set; }
    public DateTimeOffset LastAttemptUtc { get; set; }
    public DateTimeOffset? UploadedUtc { get; set; }
    public string? LastError { get; set; }
    public string? LastErrorCode { get; set; }
    public int AttemptCount { get; set; }
    public long FileSize { get; set; }
    public DateTimeOffset LastWriteUtc { get; set; }
    public string? SharePointPath { get; set; }
}
