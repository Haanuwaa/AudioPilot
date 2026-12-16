namespace AudioPilot.Services.UI.MediaOverlay;

/// <summary>Bounds metadata waits and keeps at most one unfinished read per session. Late results are discarded.</summary>
internal sealed class MediaOverlayMetadataReader<TSession, TMetadata>(
    Func<TSession, Task<TMetadata>> readMetadata,
    TimeSpan timeout)
    where TSession : class
    where TMetadata : class
{
    private const int MaxPendingSessions = 32;
    private const long StalePendingEvictionMs = 60_000;
    private const long RecentPendingAwaitWindowMs = 500;

    private readonly record struct PendingRead(Task<TMetadata> Task, long StartedTick64);

    private readonly Lock _sync = new();
    private readonly Dictionary<TSession, PendingRead> _pending = [];

    internal async Task<TMetadata?> ReadAsync(TSession session, CancellationToken cancellationToken, bool awaitRecentPending = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<TMetadata> request;
        bool reusedPending = false;
        long now = Environment.TickCount64;
        lock (_sync)
        {
            if (_pending.TryGetValue(session, out PendingRead existing) && !existing.Task.IsCompleted)
            {
                if (awaitRecentPending && (now - existing.StartedTick64) <= RecentPendingAwaitWindowMs)
                {
                    request = existing.Task;
                    reusedPending = true;
                }
                else
                {
                    return null;
                }
            }
            else
            {
                PruneStalePendingLocked(now);
                request = readMetadata(session);
                _pending[session] = new PendingRead(request, now);
            }
        }

        if (!reusedPending)
        {
            _ = request.ContinueWith(task =>
            {
                _ = task.Exception;
                lock (_sync)
                {
                    if (_pending.TryGetValue(session, out PendingRead current) && ReferenceEquals(current.Task, task))
                        _pending.Remove(session);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        return await request.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    private void PruneStalePendingLocked(long now)
    {
        if (_pending.Count < MaxPendingSessions)
        {
            return;
        }

        TSession? oldestSession = null;
        long oldestTick = long.MaxValue;
        List<TSession>? stale = null;
        foreach (KeyValuePair<TSession, PendingRead> entry in _pending)
        {
            if (entry.Value.Task.IsCompleted || (now - entry.Value.StartedTick64) >= StalePendingEvictionMs)
            {
                stale ??= [];
                stale.Add(entry.Key);
            }
            else if (entry.Value.StartedTick64 < oldestTick)
            {
                oldestTick = entry.Value.StartedTick64;
                oldestSession = entry.Key;
            }
        }

        if (stale != null)
        {
            foreach (TSession key in stale) _pending.Remove(key);
        }

        if (_pending.Count >= MaxPendingSessions && oldestSession != null)
        {
            _pending.Remove(oldestSession);
        }
    }
}
