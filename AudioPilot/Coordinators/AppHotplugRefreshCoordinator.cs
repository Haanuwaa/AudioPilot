using System.Diagnostics;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Coordinators;

/// <summary>Owns the delayed device-list refresh. Safety-sensitive endpoint checks stay immediate in the host.</summary>
internal sealed class AppHotplugRefreshCoordinator
{
    // USB and display audio can disappear during suspend and return in waves after wake.
    internal static readonly TimeSpan WakeSettlement = TimeSpan.FromSeconds(2);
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
    private volatile bool _suspended;
    private bool _awaitingRoutines;
    private long _lastRequest;
    private long? _resumedAt;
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
        CancellationToken shutdownToken,
        Func<bool>? hasInventoryFilters = null)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _shutdownToken = shutdownToken;
        _pipeline = new(
            () => _stopped || _suspended || isShutdownRequested(),
            () => Interlocked.Exchange(ref _pending, 0),
            extras => Interlocked.Add(ref _coalesced, extras),
            refreshDevices,
            token => AppHotplugRefreshHelper.WaitForSettlementAsync(waitForMixer, token),
            processOverlay,
            async token =>
            {
                // A dual-mode device can briefly expose its USB endpoints while switching
                // to Bluetooth. Keep the fast UI refresh, but give inventory filters the
                // normal debounce interval, including time already spent refreshing.
                if (hasInventoryFilters?.Invoke() == true)
                {
                    var remaining = TimeSpan.FromMilliseconds(RuntimeTuningConfig.HotplugRefreshDebounceMs)
                        - timeProvider.GetElapsedTime(Volatile.Read(ref _lastRequest));
                    if (remaining > TimeSpan.Zero)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), timeProvider, token);
                        if (isShutdownRequested()) return;
                    }
                }
                lock (_lifetime)
                {
                    if (_suspended || _stopped || token.IsCancellationRequested) return;
                    _awaitingRoutines = false;
                }
                await executeRoutines(token);
            },
            () => Interlocked.Increment(ref _applied),
            () => Volatile.Read(ref _coalesced),
            () => Volatile.Read(ref _suppressed),
            AppConstants.Timing.HotplugDiagnosticsLogEveryNAppliedRefreshes,
            timeProvider);
    }

    internal void Suspend()
    {
        CancellationTokenSource? previous;
        lock (_lifetime)
        {
            _suspended = true;
            previous = Interlocked.Exchange(ref _current, null);
            // A device read consumes the batch count before it awaits the mixer. Keep one
            // signal if sleep interrupted that read, but never replay an admitted action.
            if (previous != null && _awaitingRoutines) Interlocked.CompareExchange(ref _pending, 1, 0);
            _awaitingRoutines = false;
        }
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref previous);
    }

    internal Task ResumeAsync(bool isWindowVisible, bool pendingConfirmation = false) =>
        ScheduleAsync(isWindowVisible, resume: true, pendingConfirmation);

    internal Task RequestAsync(bool isWindowVisible) => ScheduleAsync(isWindowVisible, resume: false);

    private Task ScheduleAsync(bool isWindowVisible, bool resume, bool pendingConfirmation = false)
    {
        if (_shutdownToken.IsCancellationRequested) return Task.CompletedTask;

        long requested = Stopwatch.GetTimestamp();
        int delayMs;
        CancellationTokenSource owned;
        CancellationTokenSource? previous;
        lock (_lifetime)
        {
            if (_stopped) return Task.CompletedTask;
            if (resume)
            {
                _suspended = false;
                _resumedAt = _pipeline.TimeProvider!.GetTimestamp();
                // Wake by itself is not a device notification.
                if (!pendingConfirmation && Volatile.Read(ref _pending) == 0) return Task.CompletedTask;
            }
            else
            {
                Interlocked.Increment(ref _pending);
                if (_suspended) return Task.CompletedTask;
            }
            if (_pipeline.IsShutdownRequested()) return Task.CompletedTask;
            Volatile.Write(ref _lastRequest, _pipeline.TimeProvider!.GetTimestamp());
            delayMs = AppHotplugRefreshHelper.ResolveDebounceMs(
                Volatile.Read(ref _pending), RuntimeTuningConfig.HotplugRefreshDebounceMs, isWindowVisible);
            if (_resumedAt is long wake)
            {
                TimeSpan remaining = WakeSettlement - _pipeline.TimeProvider!.GetElapsedTime(wake);
                if (remaining <= TimeSpan.Zero) _resumedAt = null;
                else delayMs = Math.Max(delayMs, (int)Math.Ceiling(remaining.TotalMilliseconds));
            }
            owned = new();
            previous = Interlocked.Exchange(ref _current, owned);
        }
        if (previous != null) Interlocked.Increment(ref _suppressed);
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref previous);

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
            if (_stopped || _suspended || token.IsCancellationRequested) return;
            _awaitingRoutines = true;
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
