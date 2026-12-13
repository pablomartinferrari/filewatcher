namespace FileWatcherService;

public enum FileLedgerStatus
{
    Pending = 0,
    InProgress = 1,
    Uploaded = 2,
    Failed = 3,
    SkippedRemoteExists = 4
}
