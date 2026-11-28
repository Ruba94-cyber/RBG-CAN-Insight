namespace RbgCanInsight.Analysis;

/// <summary>
/// Tracks cancellable background work until it has actually completed. Cancelling a task never
/// drops its ownership; callers can drain every task before releasing data those tasks may read.
/// </summary>
public sealed class CancellableTaskRegistry : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<Task, CancellationTokenSource> _active = new();
    private bool _disposed;

    public Task<T> Run<T>(Func<CancellationToken, T> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            var task = Task.Run(() => operation(token), token);
            _active.Add(task, cancellation);
            _ = task.ContinueWith(_ => Remove(task), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    public void Cancel(Task? task)
    {
        if (task is null) return;
        CancellationTokenSource? cancellation;
        lock (_gate) _active.TryGetValue(task, out cancellation);
        CancelSafely(cancellation);
    }

    public void CancelAll()
    {
        CancellationTokenSource[] sources;
        lock (_gate) sources = _active.Values.ToArray();
        foreach (var cancellation in sources) CancelSafely(cancellation);
    }

    public async Task CancelAndDrainAsync()
    {
        Task[] tasks;
        CancellationTokenSource[] sources;
        lock (_gate)
        {
            tasks = _active.Keys.ToArray();
            sources = _active.Values.ToArray();
        }

        foreach (var cancellation in sources) CancelSafely(cancellation);
        if (tasks.Length == 0) return;
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    public void CancelAndDrain()
    {
        Task[] tasks;
        CancellationTokenSource[] sources;
        lock (_gate)
        {
            tasks = _active.Keys.ToArray();
            sources = _active.Values.ToArray();
        }

        foreach (var cancellation in sources) CancelSafely(cancellation);
        if (tasks.Length == 0) return;
        try { Task.WhenAll(tasks).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception) { }
    }

    private void Remove(Task task)
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (!_active.Remove(task, out cancellation)) return;
        }
        cancellation.Dispose();
    }

    private static void CancelSafely(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        CancelAndDrain();
    }
}
