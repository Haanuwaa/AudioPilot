namespace AudioPilot.Services.UI.MediaOverlay;

/// <summary>Coalesces metadata reads and allows one recovery probe for a stalled provider.</summary>
internal sealed class MediaOverlayMetadataReader<TSession, TMetadata>(
    Func<TSession, Task<TMetadata>> readMetadata,
    TimeSpan timeout,
    Func<long>? tickCount = null)
    where TSession : class
    where TMetadata : class
{
    private const int MaxPendingSessions = 32;
    private const long StalePendingEvictionMs = 60_000;
    private const long RecentPendingAwaitWindowMs = 500;

    private readonly record struct PendingRead(Task<TMetadata>? Active, long StartedTick64, Task<TMetadata>? Stalled);

    private readonly Lock _sync = new();
    private readonly Dictionary<TSession, PendingRead> _pending = [];

    internal async Task<TMetadata?> ReadAsync(TSession session, CancellationToken cancellationToken, bool awaitRecentPending = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<TMetadata> request;
        bool track = false;
        long now = tickCount?.Invoke() ?? Environment.TickCount64;
        lock (_sync)
        {
            // A player can stay open for hours without any other sessions appearing.
            // Recover on demand even below the cache limit, but never stack probes
            // if the original and its replacement are both still stuck.
            bool known = _pending.TryGetValue(session, out PendingRead existing);
            var active = existing.Active is { IsCompleted: false } ? existing.Active : null;
            long age = now - existing.StartedTick64;
            if (active != null && (age < StalePendingEvictionMs || existing.Stalled != null))
            {
                if (!awaitRecentPending || age > RecentPendingAwaitWindowMs) return null;
                request = active;
            }
            else
            {
                if (!known) PruneStalePendingLocked(now);
                request = readMetadata(session);
                track = !request.IsCompleted;
                var stalled = existing.Stalled ?? active;
                if (track || stalled != null) _pending[session] = new PendingRead(track ? request : null, now, stalled);
                else if (known) _pending.Remove(session);
            }
        }

        if (track) ObserveCompletion(session, request);
        return await request.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
    }

    private void ObserveCompletion(TSession session, Task<TMetadata> request) =>
        _ = request.ContinueWith(task =>
        {
            _ = task.Exception;
            lock (_sync)
            {
                if (!_pending.TryGetValue(session, out var current)) return;
                if (ReferenceEquals(current.Active, task)) current = current with { Active = null };
                if (ReferenceEquals(current.Stalled, task)) current = current with { Stalled = null };
                if (current.Active == null && current.Stalled == null) _pending.Remove(session);
                else _pending[session] = current;
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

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
            if (entry.Value.Active?.IsCompleted != false || (now - entry.Value.StartedTick64) >= StalePendingEvictionMs)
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
