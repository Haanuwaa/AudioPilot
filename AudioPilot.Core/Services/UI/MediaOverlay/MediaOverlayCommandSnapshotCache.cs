using Windows.Media.Control;

namespace AudioPilot.Services.UI.MediaOverlay
{
    /// <summary>
    /// Shares captures within a media command. Entries are published before their factories run, and a failed
    /// completion evicts only its own entry so synchronous failures and superseded requests cannot poison the cache.
    /// </summary>
    internal sealed class MediaOverlayCommandSnapshotCache
    {
        private readonly Lock _lock = new();
        private readonly Func<CancellationToken, Task<GlobalSystemMediaTransportControlsSessionManager>> _managerFactory;
        private readonly Dictionary<long, CacheEntry<GlobalSystemMediaTransportControlsSessionManager>> _managerByCommandSequence = [];
        private readonly Dictionary<long, CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>>> _snapshotsByCommandSequence = [];

        public MediaOverlayCommandSnapshotCache()
            : this(static cancellationToken =>
                MediaKeyHelper.GetSharedSessionManagerAsync(cancellationToken))
        {
        }

        internal MediaOverlayCommandSnapshotCache(
            Func<CancellationToken, Task<GlobalSystemMediaTransportControlsSessionManager>> managerFactory)
        {
            _managerFactory = managerFactory ?? throw new ArgumentNullException(nameof(managerFactory));
        }

        internal int ManagerEntryCountForTests
        {
            get
            {
                lock (_lock)
                {
                    return _managerByCommandSequence.Count;
                }
            }
        }

        internal int SnapshotEntryCountForTests
        {
            get
            {
                lock (_lock)
                {
                    return _snapshotsByCommandSequence.Count;
                }
            }
        }

        public bool TryGetReadyManager(
            long commandSequence,
            out GlobalSystemMediaTransportControlsSessionManager? manager)
        {
            lock (_lock)
            {
                if (_managerByCommandSequence.TryGetValue(commandSequence, out CacheEntry<GlobalSystemMediaTransportControlsSessionManager>? existing)
                    && existing.Completion.Task.IsCompletedSuccessfully)
                {
                    manager = existing.Completion.Task.Result;
                    return true;
                }
            }

            manager = null;
            return false;
        }

        public Task<GlobalSystemMediaTransportControlsSessionManager> GetManagerAsync(
            long commandSequence,
            CancellationToken cancellationToken)
        {
            return GetOrCreateAsync(_managerByCommandSequence, commandSequence,
                () => _managerFactory(cancellationToken).WaitAsync(cancellationToken), clearSnapshotsOnFailure: true);
        }

        public Task<IReadOnlyList<MediaOverlaySessionSnapshot>> GetSessionSnapshotsAsync(
            long commandSequence,
            Func<Task<IReadOnlyList<MediaOverlaySessionSnapshot>>> factory)
        {
            return GetOrCreateAsync(_snapshotsByCommandSequence, commandSequence, factory);
        }

        public Task<IReadOnlyList<MediaOverlaySessionSnapshot>> GetSessionSnapshotsWithSessionsAsync(
            long commandSequence,
            Func<Task<(IReadOnlyList<MediaOverlaySessionSnapshot> Snapshots, IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, MediaOverlaySessionSnapshot> BySession)>> factory)
        {
            CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>> entry;
            lock (_lock)
            {
                if (_snapshotsByCommandSequence.TryGetValue(commandSequence, out CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>>? existing))
                {
                    return existing.Completion.Task;
                }

                entry = new CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>>();
                _snapshotsByCommandSequence[commandSequence] = entry;
            }

            _ = RunSessionSnapshotFactoryAsync(commandSequence, entry, factory);
            return entry.Completion.Task;
        }

        public bool TryGetMaterializedSnapshot(
            long commandSequence,
            GlobalSystemMediaTransportControlsSession session,
            out MediaOverlaySessionSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(session);

            lock (_lock)
            {
                if (_snapshotsByCommandSequence.TryGetValue(commandSequence, out CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>>? existing)
                    && existing.Completion.Task.IsCompletedSuccessfully
                    && existing.SnapshotsBySession is { } snapshotsBySession
                    && snapshotsBySession.TryGetValue(session, out snapshot))
                {
                    return true;
                }
            }

            snapshot = MediaOverlaySessionSnapshot.Empty;
            return false;
        }

        public void InvalidateSnapshots(long commandSequence)
        {
            lock (_lock)
            {
                _snapshotsByCommandSequence.Remove(commandSequence);
            }
        }

        public void Clear(long commandSequence)
        {
            lock (_lock)
            {
                _managerByCommandSequence.Remove(commandSequence);
                _snapshotsByCommandSequence.Remove(commandSequence);
            }
        }

        private Task<T> GetOrCreateAsync<T>(
            Dictionary<long, CacheEntry<T>> cache,
            long commandSequence,
            Func<Task<T>> factory,
            bool clearSnapshotsOnFailure = false)
        {
            CacheEntry<T> entry;
            lock (_lock)
            {
                if (cache.TryGetValue(commandSequence, out CacheEntry<T>? existing))
                {
                    return existing.Completion.Task;
                }

                entry = new CacheEntry<T>();
                cache[commandSequence] = entry;
            }

            _ = RunFactoryAsync(cache, commandSequence, entry, factory, clearSnapshotsOnFailure);
            return entry.Completion.Task;
        }

        private async Task RunFactoryAsync<T>(
            Dictionary<long, CacheEntry<T>> cache,
            long commandSequence,
            CacheEntry<T> entry,
            Func<Task<T>> factory,
            bool clearSnapshotsOnFailure)
        {
            try
            {
                T result = await factory().ConfigureAwait(false);
                entry.Completion.TrySetResult(result);
            }
            catch (OperationCanceledException ex)
            {
                EvictEntry(cache, commandSequence, entry, clearSnapshotsOnFailure);
                entry.Completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                EvictEntry(cache, commandSequence, entry, clearSnapshotsOnFailure);
                entry.Completion.TrySetException(ex);
            }
        }

        private void EvictEntry<T>(
            Dictionary<long, CacheEntry<T>> cache,
            long commandSequence,
            CacheEntry<T> entry,
            bool clearSnapshotsOnFailure)
        {
            lock (_lock)
            {
                if (cache.TryGetValue(commandSequence, out CacheEntry<T>? current) && ReferenceEquals(current, entry))
                {
                    cache.Remove(commandSequence);
                    if (clearSnapshotsOnFailure)
                    {
                        _snapshotsByCommandSequence.Remove(commandSequence);
                    }
                }
            }
        }

        private async Task RunSessionSnapshotFactoryAsync(
            long commandSequence,
            CacheEntry<IReadOnlyList<MediaOverlaySessionSnapshot>> entry,
            Func<Task<(IReadOnlyList<MediaOverlaySessionSnapshot> Snapshots, IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, MediaOverlaySessionSnapshot> BySession)>> factory)
        {
            try
            {
                (IReadOnlyList<MediaOverlaySessionSnapshot> snapshots, IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, MediaOverlaySessionSnapshot> bySession) =
                    await factory().ConfigureAwait(false);
                entry.SnapshotsBySession = bySession;
                entry.Completion.TrySetResult(snapshots);
            }
            catch (OperationCanceledException ex)
            {
                EvictEntry(_snapshotsByCommandSequence, commandSequence, entry, clearSnapshotsOnFailure: false);
                entry.Completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                EvictEntry(_snapshotsByCommandSequence, commandSequence, entry, clearSnapshotsOnFailure: false);
                entry.Completion.TrySetException(ex);
            }
        }

        private sealed class CacheEntry<T>
        {
            public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public IReadOnlyDictionary<GlobalSystemMediaTransportControlsSession, MediaOverlaySessionSnapshot>? SnapshotsBySession { get; set; }
        }
    }
}
