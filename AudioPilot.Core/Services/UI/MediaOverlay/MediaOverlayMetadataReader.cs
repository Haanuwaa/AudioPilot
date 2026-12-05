namespace AudioPilot.Services.UI.MediaOverlay;

/// <summary>Bounds metadata waits and keeps at most one unfinished read per session. Late results are discarded.</summary>
internal sealed class MediaOverlayMetadataReader<TSession, TMetadata>(
    Func<TSession, Task<TMetadata>> readMetadata,
    TimeSpan timeout)
    where TSession : class
    where TMetadata : class
{
    private readonly Lock _sync = new();
    private readonly Dictionary<TSession, Task<TMetadata>> _pending = [];

    internal async Task<TMetadata?> ReadAsync(TSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<TMetadata> request;
        lock (_sync)
        {
            if (_pending.TryGetValue(session, out Task<TMetadata>? existing) && !existing.IsCompleted)
                return null;
            request = readMetadata(session);
            _pending[session] = request;
        }
        _ = request.ContinueWith(task =>
        {
            _ = task.Exception;
            lock (_sync)
            {
                if (_pending.TryGetValue(session, out Task<TMetadata>? current) && ReferenceEquals(current, task))
                    _pending.Remove(session);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await request.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
    }
}
