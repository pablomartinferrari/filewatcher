namespace FileWatcherService;

/// <summary>
/// Wakes the reconcile loop when the watch path comes back or the watcher is re-created.
/// </summary>
public sealed class CatchUpSignal
{
    private readonly object _sync = new();
    private TaskCompletionSource _pending = NewSource();

    public void Request()
    {
        lock (_sync)
        {
            _pending.TrySetResult();
        }
    }

    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        Task task;
        lock (_sync)
        {
            task = _pending.Task;
        }

        await task.WaitAsync(cancellationToken).ConfigureAwait(false);

        lock (_sync)
        {
            if (_pending.Task.IsCompleted)
                _pending = NewSource();
        }
    }

    private static TaskCompletionSource NewSource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
