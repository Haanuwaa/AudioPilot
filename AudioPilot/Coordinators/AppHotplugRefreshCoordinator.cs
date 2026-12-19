using System.Diagnostics;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Coordinators;

/// <summary>Owns the delayed device-list refresh. Safety-sensitive endpoint checks stay immediate in the host.</summary>
internal sealed class AppHotplugRefreshCoordinator
{
    private readonly Dispatcher _dispatcher;
    private readonly Logger _logger;
    private readonly CancellationToken _shutdownToken;
    private readonly AppHotplugRefreshDependencies _pipeline;
    private CancellationTokenSource? _current;
    private int _pending;
    private int _suppressed;
    private int _coalesced;
    private int _applied;
    private readonly Lock _lifetime = new();
    private volatile bool _stopped;
    private int _running;
    private TaskCompletionSource? _drained;

    internal AppHotplugRefreshCoordinator(
        Dispatcher dispatcher,
        Logger logger,
        Func<bool> isShutdownRequested,
        Func<CancellationToken, Task> refreshDevices,
        Func<CancellationToken, Task> waitForMixer,
        Action processOverlay,
        Func<CancellationToken, Task> executeRoutines,
        TimeProvider timeProvider,
        CancellationToken shutdownToken)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _shutdownToken = shutdownToken;
        _pipeline = new(
            () => _stopped || isShutdownRequested(),
            () => Interlocked.Exchange(ref _pending, 0),
            extras => Interlocked.Add(ref _coalesced, extras),
            refreshDevices,
            token => AppHotplugRefreshHelper.WaitForSettlementAsync(waitForMixer, token),
            processOverlay,
            executeRoutines,
            () => Interlocked.Increment(ref _applied),
            () => Volatile.Read(ref _coalesced),
            () => Volatile.Read(ref _suppressed),
            AppConstants.Timing.HotplugDiagnosticsLogEveryNAppliedRefreshes,
            timeProvider);
    }

    internal Task RequestAsync(bool isWindowVisible)
    {
        if (_pipeline.IsShutdownRequested() || _shutdownToken.IsCancellationRequested) return Task.CompletedTask;

        long requested = Stopwatch.GetTimestamp();
        int delayMs = AppHotplugRefreshHelper.ResolveDebounceMs(
            Interlocked.Increment(ref _pending), RuntimeTuningConfig.HotplugRefreshDebounceMs, isWindowVisible);
        var owned = AppDebouncedBackgroundWorkCoordinator.BeginDebounce(ref _current, out bool replaced);
        if (replaced) Interlocked.Increment(ref _suppressed);
        if (_stopped)
        {
            Release(owned);
            return Task.CompletedTask;
        }

        // Debounce before posting to WPF. A newer request can still supersede a queued dispatcher callback.
        return AppDebouncedBackgroundWorkCoordinator.ExecuteDelayedAsync(
            owned, Release, delayMs,
            token => token.IsCancellationRequested || _pipeline.IsShutdownRequested()
                ? Task.CompletedTask
                : AppDispatcherHelper.InvokeAsync(_dispatcher, _logger,
                    () => RefreshAsync(delayMs, requested, token),
                    "Failed to schedule hotplug refresh", nameof(RequestAsync)),
            _shutdownToken, _pipeline.TimeProvider);
    }

    private async Task RefreshAsync(int delayMs, long requested, CancellationToken token)
    {
        // A replacement cancels the older pipeline but cannot interrupt an in-flight device read.
        // Track every admitted pipeline, even when it no longer owns the debounce source.
        lock (_lifetime)
        {
            if (_stopped || token.IsCancellationRequested) return;
            _running++;
        }
        try
        {
            await AppHotplugRefreshHelper.ExecuteAsync(delayMs, _pipeline, _logger, nameof(RequestAsync), token, requested);
        }
        finally
        {
            lock (_lifetime)
            {
                if (--_running == 0)
                {
                    _drained?.TrySetResult();
                    _drained = null;
                }
            }
        }
    }

    private void Release(CancellationTokenSource owned) =>
        AppDebouncedBackgroundWorkCoordinator.ReleaseOwned(ref _current, owned);

    internal void Stop()
    {
        lock (_lifetime) _stopped = true;
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref _current);
    }

    internal Task DrainAsync()
    {
        lock (_lifetime)
        {
            if (_running == 0) return Task.CompletedTask;
            return (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }
}
