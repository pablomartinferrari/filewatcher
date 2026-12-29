namespace FileWatcherService;

public enum WatchPathStatus
{
    Unknown = 0,
    Healthy = 1,
    Unreachable = 2,
    Partial = 3,
    WatcherError = 4
}
