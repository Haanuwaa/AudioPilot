using AudioPilot.Logging;
using Microsoft.Win32;

namespace AudioPilot.Services.UI;

/// <summary>One cancellable dispatcher probe, sampled off the UI thread. No window or native audio ownership.</summary>
internal sealed class UiResponsivenessMonitor(
    Func<CancellationToken, Task> postHeartbeat,
    Func<bool> isSuppressed,
    Action<TimeSpan, CancellationToken> offerRecovery,
    Logger logger,
    TimeProvider? timeProvider = null,
    Func<Action<PowerModes>, IDisposable>? subscribePowerChanges = null,
    Func<Action, CancellationToken, Task>? queueRecovery = null,
    Func<bool>? isIdle = null) : IAsyncDisposable
{
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan StallThreshold = TimeSpan.FromSeconds(20);
    internal static readonly TimeSpan LaunchRetryDelay = TimeSpan.FromSeconds(10);
    internal const int MaximumLaunchAttempts = 3;
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly Func<Action, CancellationToken, Task> _queueRecovery = queueRecovery ?? Task.Run;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lifetime = new();
    private Task? _worker;
    private TaskCompletionSource? _stopped;
    private TaskCompletionSource? _idleWake;
    private long _powerRevision;
    private int _suspended;
    private int _hasDirectPowerSubscription;

    internal void Start()
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_stopped != null, this);
            _worker ??= Task.Run(RunAsync);
        }
    }

    internal void NotifyUiActivity()
    {
        TaskCompletionSource? wake;
        lock (_lifetime)
        {
            wake = _idleWake;
            _idleWake = null;
        }
        wake?.TrySetResult();
    }

    internal void NotifyPowerModeChanged(PowerModes mode)
    {
        if (mode is not (PowerModes.Suspend or PowerModes.Resume)) return;
        Volatile.Write(ref _suspended, mode == PowerModes.Suspend ? 1 : 0);
        Interlocked.Increment(ref _powerRevision);
    }

    internal void NotifyFallbackPowerModeChanged(PowerModes mode)
    {
        // Ignore Dispatcher-queued fallback notifications while direct native callbacks are active,
        // preventing a delayed Suspend queued before sleep from overwriting the direct Resume.
        if (Volatile.Read(ref _hasDirectPowerSubscription) != 0) return;
        NotifyPowerModeChanged(mode);
    }

    private async Task RunAsync()
    {
        IDisposable? powerSubscription = null;
        CancellationTokenSource? probeLifetime = null;
        Task? probe = null;
        CancellationTokenSource? launchLifetime = null;
        Task? launch = null;
        long generation = 0, launchGeneration = 0;
        bool reported = false, offered = false;
        int attempts = 0;
        long probeStarted = 0, failedAt = 0;
        long previousSample = _clock.GetTimestamp();
        long powerRevision = Volatile.Read(ref _powerRevision);
        try
        {
            _stop.Token.ThrowIfCancellationRequested();
            try
            {
                powerSubscription = subscribePowerChanges?.Invoke(NotifyPowerModeChanged);
                if (powerSubscription != null) Volatile.Write(ref _hasDirectPowerSubscription, 1);
            }
            catch (Exception error) { logger.Warning("UiResponsiveness", "ui-power-notifications-unavailable | fallback=window-and-sampling", nameof(RunAsync), error); }
            while (!_stop.IsCancellationRequested)
            {
                if (isIdle?.Invoke() == true)
                {
                    await ResetProbeAsync().ConfigureAwait(false);
                    await WaitForUiActivityAsync().ConfigureAwait(false);
                    previousSample = _clock.GetTimestamp();
                    powerRevision = Volatile.Read(ref _powerRevision);
                    continue;
                }

                await Task.Delay(SampleInterval, _clock, _stop.Token).ConfigureAwait(false);
                long now = _clock.GetTimestamp();
                long currentPowerRevision = Volatile.Read(ref _powerRevision);
                bool interrupted = _clock.GetElapsedTime(previousSample, now) > SampleInterval * 5
                    || currentPowerRevision != powerRevision;
                previousSample = now;
                powerRevision = currentPowerRevision;
                if (isIdle?.Invoke() == true)
                {
                    await ResetProbeAsync().ConfigureAwait(false);
                    continue;
                }
                if (isSuppressed() || Volatile.Read(ref _suspended) != 0 || interrupted)
                {
                    await ResetProbeAsync().ConfigureAwait(false);
                    continue;
                }
                if (probe?.IsCompleted == true)
                {
                    try
                    {
                        await probe.ConfigureAwait(false);
                        if (reported)
                            logger.Info("UiResponsiveness", () => $"ui-stall-recovered | elapsedMs={_clock.GetElapsedTime(probeStarted, now).TotalMilliseconds:F0}");
                    }
                    catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        logger.Debug("UiResponsiveness", () => $"ui-heartbeat-failed | error={error.GetType().Name}");
                    }
                    await ResetProbeAsync().ConfigureAwait(false);
                }
                if (launch?.IsCompleted == true)
                {
                    try
                    {
                        await launch.ConfigureAwait(false);
                        if (launchGeneration == generation) offered = true;
                    }
                    catch (OperationCanceledException)
                    {
                        if (launchGeneration == generation) await ResetProbeAsync().ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        if (!launchLifetime!.IsCancellationRequested && launchGeneration == generation)
                        {
                            failedAt = now;
                            logger.Warning("UiResponsiveness", () => $"ui-stall-recovery-launch-failed | attempt={attempts}", nameof(RunAsync), error);
                        }
                    }
                    launchLifetime!.Dispose();
                    launchLifetime = null;
                    launch = null;
                }
                if (probe == null)
                {
                    probeLifetime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    probeStarted = now;
                    probe = postHeartbeat(probeLifetime.Token);
                }
                else if (_clock.GetElapsedTime(probeStarted, now) >= StallThreshold)
                {
                    TimeSpan duration = _clock.GetElapsedTime(probeStarted, now);
                    if (!reported)
                    {
                        reported = true;
                        logger.Warning("UiResponsiveness", () => $"ui-stall-detected | elapsedMs={duration.TotalMilliseconds:F0} recovery=independent-process");
                    }
                    if (launch == null && !offered && attempts < MaximumLaunchAttempts
                        && (attempts == 0 || _clock.GetElapsedTime(failedAt, now) >= LaunchRetryDelay))
                    {
                        attempts++;
                        launchGeneration = generation;
                        launchLifetime = CancellationTokenSource.CreateLinkedTokenSource(probeLifetime!.Token);
                        CancellationToken token = launchLifetime.Token;
                        long expectedPowerRevision = powerRevision;
                        // Process.Start can block in Windows/antivirus. The sampling worker never joins that call.
                        launch = _queueRecovery(() =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (Volatile.Read(ref _suspended) != 0 || Volatile.Read(ref _powerRevision) != expectedPowerRevision || isSuppressed())
                                throw new OperationCanceledException(token);
                            offerRecovery(duration, token);
                        }, token);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception error) { logger.Warning("UiResponsiveness", "ui-stall-monitor-failed", nameof(RunAsync), error); }
        finally
        {
            await ResetProbeAsync().ConfigureAwait(false);
            if (launch != null)
            {
                // Observe late failure and keep its token source alive until the uncancellable native call returns.
                _ = launch.ContinueWith(static (task, state) =>
                {
                    _ = task.Exception;
                    ((CancellationTokenSource)state!).Dispose();
                }, launchLifetime!, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            Volatile.Write(ref _hasDirectPowerSubscription, 0);
            try { powerSubscription?.Dispose(); }
            catch (Exception error) { logger.Warning("UiResponsiveness", "ui-power-notifications-stop-failed", nameof(RunAsync), error); }
        }

        async Task WaitForUiActivityAsync()
        {
            TaskCompletionSource wake;
            lock (_lifetime)
            {
                _stop.Token.ThrowIfCancellationRequested();
                if (isIdle?.Invoke() != true) return;
                wake = _idleWake ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            await wake.Task.WaitAsync(_stop.Token).ConfigureAwait(false);
            _stop.Token.ThrowIfCancellationRequested();
        }

        async Task ResetProbeAsync()
        {
            generation++;
            reported = offered = false;
            attempts = 0;
            failedAt = 0;
            launchLifetime?.Cancel();
            if (probeLifetime == null) return;
            probeLifetime.Cancel();
            // Abort queued work without waiting on a blocked dispatcher.
            try { if (probe != null) await probe.WaitAsync(probeLifetime.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (probeLifetime.IsCancellationRequested) { }
            catch (Exception error) { logger.Debug("UiResponsiveness", () => $"ui-heartbeat-ended | error={error.GetType().Name}"); }
            if (probe is { IsCompletedSuccessfully: false }) _ = probe.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            probeLifetime.Dispose();
            probeLifetime = null;
            probe = null;
        }
    }

    public ValueTask DisposeAsync()
    {
        TaskCompletionSource? completion = null;
        Task stopped;
        lock (_lifetime)
        {
            if (_stopped == null) completion = _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
            stopped = _stopped.Task;
        }
        if (completion != null) _ = StopAsync(completion);
        return new(stopped);
    }

    private async Task StopAsync(TaskCompletionSource completion)
    {
        Exception? failure = null;
        try
        {
            try { _stop.Cancel(); }
            catch (Exception error) { failure = error; }
            NotifyUiActivity();
            if (_worker != null) await _worker.ConfigureAwait(false);
        }
        catch (Exception error) { failure ??= error; }
        finally { _stop.Dispose(); }
        if (failure == null) completion.TrySetResult();
        else completion.TrySetException(failure);
    }
}
