namespace FileWatcherService;

public interface IPathWatcher : IDisposable
{
    bool EnableRaisingEvents { get; set; }
    bool IncludeSubdirectories { get; set; }
    NotifyFilters NotifyFilter { get; set; }

    event FileSystemEventHandler? Created;
    event FileSystemEventHandler? Changed;
    event ErrorEventHandler? Error;
}

public interface IPathWatcherFactory
{
    IPathWatcher Create(string path);
}

public sealed class FileSystemPathWatcherFactory : IPathWatcherFactory
{
    public IPathWatcher Create(string path) => new FileSystemPathWatcher(path);
}

internal sealed class FileSystemPathWatcher : IPathWatcher
{
    private readonly FileSystemWatcher _inner;

    public FileSystemPathWatcher(string path)
    {
        _inner = new FileSystemWatcher(path);
        _inner.Created += (_, e) => Created?.Invoke(this, e);
        _inner.Changed += (_, e) => Changed?.Invoke(this, e);
        _inner.Error += (_, e) => Error?.Invoke(this, e);
    }

    public bool EnableRaisingEvents
    {
        get => _inner.EnableRaisingEvents;
        set => _inner.EnableRaisingEvents = value;
    }

    public bool IncludeSubdirectories
    {
        get => _inner.IncludeSubdirectories;
        set => _inner.IncludeSubdirectories = value;
    }

    public NotifyFilters NotifyFilter
    {
        get => _inner.NotifyFilter;
        set => _inner.NotifyFilter = value;
    }

    public event FileSystemEventHandler? Created;
    public event FileSystemEventHandler? Changed;
    public event ErrorEventHandler? Error;

    public void Dispose()
    {
        try
        {
            _inner.EnableRaisingEvents = false;
        }
        catch (Exception)
        {
            // Watcher may already be disconnected from a dropped share.
        }

        _inner.Dispose();
    }
}
