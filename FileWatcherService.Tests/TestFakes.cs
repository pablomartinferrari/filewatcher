using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FileWatcherService.Tests;

internal sealed class TestLogger<T> : ILogger<T>
{
    public List<(EventId Id, LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Entries.Add((eventId, logLevel, formatter(state, exception), exception));
    }

    public bool HasEvent(string name) =>
        Entries.Any(e => e.Id.Name == name || e.Message.Contains(name, StringComparison.Ordinal));
}

internal sealed class FakeWatchPathProbe : IWatchPathProbe
{
    public bool PathExists { get; set; }
    public int CreateDirectoryCalls { get; private set; }
    public Exception? CreateDirectoryException { get; set; }
    public Exception? ExistsException { get; set; }

    public bool Exists(string path)
    {
        if (ExistsException is not null)
            throw ExistsException;
        return PathExists;
    }

    public void CreateDirectory(string path)
    {
        CreateDirectoryCalls++;
        if (CreateDirectoryException is not null)
            throw CreateDirectoryException;
        PathExists = true;
    }
}

internal sealed class FakePathWatcher : IPathWatcher
{
    public bool EnableRaisingEvents { get; set; }
    public bool IncludeSubdirectories { get; set; }
    public NotifyFilters NotifyFilter { get; set; }
    public bool Disposed { get; private set; }

    public event FileSystemEventHandler? Created;
#pragma warning disable CS0067
    public event FileSystemEventHandler? Changed;
#pragma warning restore CS0067
    public event ErrorEventHandler? Error;

    public void Dispose() => Disposed = true;

    public void RaiseError(Exception exception) =>
        Error?.Invoke(this, new ErrorEventArgs(exception));

    public void RaiseCreated(string path) =>
        Created?.Invoke(this, new FileSystemEventArgs(WatcherChangeTypes.Created, Path.GetDirectoryName(path) ?? "", Path.GetFileName(path)));
}

internal sealed class FakePathWatcherFactory : IPathWatcherFactory
{
    public List<FakePathWatcher> Created { get; } = [];
    public Exception? CreateException { get; set; }

    public IPathWatcher Create(string path)
    {
        if (CreateException is not null)
            throw CreateException;
        var watcher = new FakePathWatcher();
        Created.Add(watcher);
        return watcher;
    }
}

internal sealed class FakeHostLifetime : IHostLifetime
{
    public int ExitCode { get; set; }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class FakeUploader : ISharePointUploader
{
    public List<string> Uploaded { get; } = [];
    public Exception? Exception { get; set; }
    public bool RemoteExists { get; set; }

    public Task UploadAsync(string localFilePath) => UploadAsync(localFilePath, CancellationToken.None);

    public Task UploadAsync(string localFilePath, CancellationToken cancellationToken)
    {
        if (Exception is not null)
            return Task.FromException(Exception);
        Uploaded.Add(localFilePath);
        return Task.CompletedTask;
    }

    public Task<bool> RemoteFileExistsAsync(string localFilePath, CancellationToken cancellationToken = default)
        => Task.FromResult(RemoteExists);
}

internal sealed class ThrowOnRootListing : IDirectoryListing
{
    private readonly string _root;
    private readonly Exception _exception;
    private readonly IDirectoryListing _inner = FileSystemDirectoryListing.Instance;

    public ThrowOnRootListing(string root, Exception exception)
    {
        _root = Path.GetFullPath(root);
        _exception = exception;
    }

    public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

    public IEnumerable<string> EnumerateFiles(string path)
    {
        if (IsRoot(path))
            throw _exception;
        return _inner.EnumerateFiles(path);
    }

    public IEnumerable<string> EnumerateDirectories(string path)
    {
        if (IsRoot(path))
            throw _exception;
        return _inner.EnumerateDirectories(path);
    }

    public FileAttributes GetAttributes(string path) => _inner.GetAttributes(path);

    private bool IsRoot(string path) =>
        string.Equals(Path.GetFullPath(path), _root, StringComparison.OrdinalIgnoreCase);
}
