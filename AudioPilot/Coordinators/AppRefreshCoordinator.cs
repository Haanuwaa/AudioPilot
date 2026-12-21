namespace AudioPilot.Coordinators
{
    [Flags]
    internal enum RefreshOrigin
    {
        None = 0,
        Hotplug = 1,
        Cli = 2,
        Interactive = 4,
    }

    internal sealed class AppRefreshCoordinator
    {
        private TaskCompletionSource? _activeCycle;
        private int _pendingOrigins;

        public bool IsRefreshing => Volatile.Read(ref _activeCycle) != null;

        public Task CurrentCycle => Volatile.Read(ref _activeCycle)?.Task ?? Task.CompletedTask;

        public bool TryBeginRefreshCycle()
        {
            return !IsRefreshing && Interlocked.CompareExchange(ref _activeCycle,
                new(TaskCreationOptions.RunContinuationsAsynchronously), null) == null;
        }

        // Merge only requests for the next pass. Reusing the active pass's options can
        // repeat a dismissed prompt or downgrade a CLI refresh to a hidden hotplug read.
        public void MarkPendingRefresh(RefreshOrigin origin = RefreshOrigin.Hotplug) =>
            Interlocked.Or(ref _pendingOrigins, (int)origin);

        public bool TryConsumePendingRefresh(out RefreshOrigin origins)
        {
            origins = (RefreshOrigin)Interlocked.Exchange(ref _pendingOrigins, 0);
            return origins != RefreshOrigin.None;
        }

        public void EndRefreshCycle(bool succeeded = true)
        {
            Interlocked.Exchange(ref _pendingOrigins, 0);
            var cycle = Interlocked.Exchange(ref _activeCycle, null);
            if (succeeded) cycle?.TrySetResult();
            else cycle?.TrySetCanceled();
        }
    }
}
