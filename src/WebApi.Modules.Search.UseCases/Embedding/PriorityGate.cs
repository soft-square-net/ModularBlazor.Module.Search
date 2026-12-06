namespace soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

/// <summary>
/// One call to the model at a time, and an interactive caller always before a background one. (The GPU itself is shared
/// with other modules' models in other processes: this gate keeps Search's own calls in line, and the embedder's pauses
/// and backoff keep them from crowding the others.)
/// </summary>
public sealed class PriorityGate
{
    private readonly object _lock = new();
    private readonly LinkedList<TaskCompletionSource> _interactive = new();
    private readonly LinkedList<TaskCompletionSource> _background = new();
    private bool _held;

    public int Waiting
    {
        get
        {
            lock (_lock) return _interactive.Count + _background.Count;
        }
    }

    public Task<IDisposable> EnterAsync(bool interactive, CancellationToken ct)
    {
        TaskCompletionSource waiter;
        lock (_lock)
        {
            if (!_held)
            {
                _held = true;
                return Task.FromResult<IDisposable>(new Releaser(this));
            }
            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            (interactive ? _interactive : _background).AddLast(waiter);
        }
        return WaitAsync(waiter, interactive, ct);
    }

    private async Task<IDisposable> WaitAsync(TaskCompletionSource waiter, bool interactive, CancellationToken ct)
    {
        await using var registration = ct.Register(() =>
        {
            lock (_lock) (interactive ? _interactive : _background).Remove(waiter);
            waiter.TrySetCanceled(ct);
        });
        await waiter.Task;
        return new Releaser(this);
    }

    private void Release()
    {
        lock (_lock)
        {
            while (true)
            {
                var queue = _interactive.Count > 0 ? _interactive : _background.Count > 0 ? _background : null;
                if (queue is null)
                {
                    _held = false;
                    return;
                }
                var next = queue.First!.Value;
                queue.RemoveFirst();
                if (next.TrySetResult()) return; // handed over; a waiter that was cancelled meanwhile is skipped
            }
        }
    }

    private sealed class Releaser(PriorityGate gate) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release();
        }
    }
}
