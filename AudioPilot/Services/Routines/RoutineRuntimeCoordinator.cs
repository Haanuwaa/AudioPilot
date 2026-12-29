using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal sealed record RoutineRuntimeCallbacks(
    Func<IReadOnlyList<AudioRoutine>> GetRoutines,
    Func<bool, IReadOnlyList<CycleDevice>> GetDevices,
    Action<AudioRoutine, string> ExecuteScheduled,
    Action<AudioRoutine, string> ExecuteNetwork,
    Func<AudioRoutine, int, CancellationToken, Task> ExecuteFocused,
    Func<AudioRoutine, int, Task> DeactivateFocused,
    Action<IReadOnlyList<ScheduledRoutineReminder>> NotifyUpcoming,
    Func<nint, bool> IgnoreFocusWindow,
    Action<int> ProcessStarted,
    Action<int> ProcessStopped,
    Action<SteamBigPictureSignal> SteamSignaled,
    Func<AudioRoutine, CancellationToken, Task> ExecuteSystemEvent,
    Action? AutomationResumed = null,
    Func<bool, bool, string?>? GetDefaultId = null,
    Func<Obs.ObsSnapshot>? ReadObs = null);

internal enum RoutineRuntimeWork
{
    RoutingRefresh,
    LaunchRouting,
    SteamSignal,
    SteamConfirmation,
    SteamMaintenance,
    PowerSource,
    DefaultDevice,
}

/// <summary>Owns routine monitoring, configuration snapshots, and cancellable background work.</summary>
internal sealed partial class RoutineRuntimeCoordinator : IAsyncDisposable
{
    private readonly Logger _logger;
    private readonly AudioDeviceService? _audio;
    private readonly RoutineRuntimeCallbacks _callbacks;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _shutdown;
    private readonly BackgroundWorkQueue _workQueue;
    private readonly ConcurrentDictionary<int, Task> _tasks = new();
    private ConcurrentDictionary<int, Task>? _monitorTasks;
    private int _monitorTaskId;
    private readonly Dictionary<RoutineRuntimeWork, CancellationTokenSource> _pendingWork = [];
    private readonly Lazy<ScheduleTriggerCoordinator> _scheduleTriggerCoordinator;
    private readonly Lazy<NetworkTriggerCoordinator> _networkTriggerCoordinator;
    private readonly Lazy<ApplicationTriggerCoordinator> _applicationTriggerCoordinator;
    private readonly Lazy<ISteamBigPictureSignalMonitor> _steamMonitor;
    private ISteamBigPictureSignalMonitor? _unmaterializedSteamMonitor;
    private RoutineSystemEventCoordinator? _systemEvents;
    private volatile bool _stopping;
    private bool _processMonitorStartPending;
    private readonly Lock _processMonitorTransitionLock = new();
    private readonly Lock _sessionMonitorTransitionLock = new();
    private bool _outputSessionMonitoring;
    private bool _inputSessionMonitoring;
    private int _routingSignals;
    private bool _routingRefreshOutputPending;
    private Task? _disposeTask;
    private ITimer? _pauseTimer;
    private long _pauseVersion;
    private long _pauseStarted;
    private TimeSpan? _pauseDuration;
    private long _automationGeneration;
    internal long AutomationGeneration => Interlocked.Read(ref _automationGeneration);
    internal bool AutomaticPaused => Lifetime.AutomaticPaused;

    internal void PauseAutomatic(TimeSpan? duration)
    {
        if (duration is { } value && (value <= TimeSpan.Zero || value > TimeSpan.FromMinutes(Constants.AppConstants.Routines.AutomaticPauseMaxMinutes))) throw new ArgumentOutOfRangeException(nameof(duration));
        lock (Sync)
        {
            if (_stopping) return;
            _pauseTimer?.Dispose();
            _pauseTimer = null;
            long version = ++_pauseVersion;
            _pauseStarted = _timeProvider.GetTimestamp();
            _pauseDuration = duration;
            Interlocked.Increment(ref _automationGeneration);
            Lifetime.SetAutomaticPaused(true);
            CancelWork(RoutineRuntimeWork.DefaultDevice);
            _defaults?.Reset();
            SignalRanges();
            SignalIntegrationActivity();
            Speech.SpeechAnalysis.StopAll();
            if (_activityRunning) SignalAudioActivity();
            ApplicationExits.Reset();
            Availability.ClearPending();
            if (_applicationTriggerCoordinator.IsValueCreated) _applicationTriggerCoordinator.Value.InvalidatePendingActivations();
            if (_networkTriggerCoordinator.IsValueCreated) _networkTriggerCoordinator.Value.InvalidatePendingChecks();
            if (_scheduleTriggerCoordinator.IsValueCreated) _scheduleTriggerCoordinator.Value.DiscardPastOccurrences();
            _systemEvents?.SetAutomaticPaused(true);
            if (duration.HasValue) _pauseTimer = _timeProvider.CreateTimer(_ => ResumeAutomatic(version), null, duration.Value, Timeout.InfiniteTimeSpan);
        }
    }

    internal void ResumeAutomatic(long? expectedVersion = null)
    {
        lock (Sync)
        {
            if (_stopping || !AutomaticPaused || (expectedVersion.HasValue && expectedVersion != _pauseVersion)) return;
            _pauseTimer?.Dispose();
            _pauseTimer = null;
            _pauseVersion++;
            _pauseDuration = null;
            if (_scheduleTriggerCoordinator.IsValueCreated) _scheduleTriggerCoordinator.Value.DiscardPastOccurrences();
            _systemEvents?.SetAutomaticPaused(false);
            Availability.ClearPending();
            if (_networkTriggerCoordinator.IsValueCreated) _networkTriggerCoordinator.Value.InvalidatePendingChecks();
            if (_powerRoutines.Length != 0) _lastSupply = RoutineStateReader.GetPowerSource();
            Lifetime.SetAutomaticPaused(false);
            QueueDefaultCheck(0);
            SignalRanges();
        }
        try { _callbacks.AutomationResumed?.Invoke(); }
        catch (Exception ex) { _logger.Warning("RoutineRuntimeCoordinator", "routine-automation-resume-notification-failed", nameof(ResumeAutomatic), ex); }
    }

    internal void ReevaluateAutomaticState()
    {
        if (_stopping || AutomaticPaused) return;
        SignalAudioActivity();
        SignalRanges();
        SignalIntegrationActivity();
        long generation = AutomationGeneration;
        if (_applicationTriggerCoordinator.IsValueCreated) _applicationTriggerCoordinator.Value.ReevaluateCurrent();
        if (_networkTriggerCoordinator.IsValueCreated)
            QueueWork(token => Task.Run(() => { if (!AutomaticPaused && generation == AutomationGeneration) _networkTriggerCoordinator.Value.ReevaluateCurrent(); }, token), "automation-network-reevaluation");
    }

    internal RoutineRuntimeCoordinator(
        ObservableCollection<AudioRoutine> routines,
        RoutineRuntimeCallbacks callbacks,
        Logger logger,
        AudioDeviceService? audio = null,
        IProcessLifecycleMonitor? processMonitor = null,
        IRoutineProcessSnapshotProvider? processSnapshots = null,
        ISteamBigPictureSignalMonitor? steamMonitor = null,
        TimeProvider? timeProvider = null,
        CancellationToken shutdownToken = default)
    {
        _logger = logger;
        _audio = audio;
        _callbacks = callbacks;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Lifetime = new(_timeProvider);
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        _workQueue = new(logger, () => _stopping);
        ProcessMonitor = processMonitor ?? ProcessLifecycleMonitorFactory.Create(logger);
        ProcessSnapshots = processSnapshots ?? new RoutineProcessSnapshotProvider(logger);
        Availability = new(logger, _timeProvider);
        Lifetime.AttachProcessMonitor(ProcessMonitor,
            id => { if (!_stopping) callbacks.ProcessStarted(id); }, id => { if (!_stopping) callbacks.ProcessStopped(id); });
        _unmaterializedSteamMonitor = steamMonitor;
        _steamMonitor = new(() =>
        {
            ISteamBigPictureSignalMonitor monitor = Interlocked.Exchange(ref _unmaterializedSteamMonitor, null) ?? new WinEventSteamBigPictureSignalMonitor();
            try { monitor.Signaled += OnSteamSignal; return monitor; }
            catch { monitor.Dispose(); throw; }
        });
        _scheduleTriggerCoordinator = new(() => new(routines, (routine, source) => { if (!_stopping && !AutomaticPaused) callbacks.ExecuteScheduled(routine, source); }, logger,
            nowProvider: () => _timeProvider.GetUtcNow().UtcDateTime,
            routineSnapshotProvider: callbacks.GetRoutines, notifyUpcomingRoutines: reminders => { if (!AutomaticPaused) callbacks.NotifyUpcoming(reminders); },
            reconcileRanges: SignalRanges));
        _networkTriggerCoordinator = new(() => new(routines, (routine, source) => { if (!_stopping && !AutomaticPaused) callbacks.ExecuteNetwork(routine, source); }, logger, routineSnapshotProvider: callbacks.GetRoutines));
        _applicationTriggerCoordinator = new(() => new(routines, (routine, id, token) => _stopping ? Task.CompletedTask : callbacks.ExecuteFocused(routine, id, token), logger,
            deactivateRoutine: (routine, id) => _stopping ? Task.CompletedTask : callbacks.DeactivateFocused(routine, id), routineSnapshotProvider: callbacks.GetRoutines,
            ignoreFocusWindow: callbacks.IgnoreFocusWindow, canActivate: () => !AutomaticPaused,
            isActive: Lifetime.IsApplicationTriggerActive));
    }

    private IReadOnlyList<AudioRoutine> _applicationRoutines = [];

    internal Lock Sync { get; } = new();
    internal RoutineLifetimeService Lifetime { get; }
    internal RoutineDeviceAvailabilityCoordinator Availability { get; }
    internal RoutineApplicationExitCoordinator ApplicationExits { get; } = new();
    internal IProcessLifecycleMonitor ProcessMonitor { get; }
    internal IRoutineProcessSnapshotProvider ProcessSnapshots { get; }
    internal IReadOnlyList<AudioRoutine> ApplicationRoutines
    {
        get => _applicationRoutines;
        set
        {
            _applicationRoutines = value;
            RefreshDerivedApplicationRoutineSnapshots();
            SignalIntegrationActivity();
        }
    }

    internal IReadOnlyList<AudioRoutine> AppLaunchRoutines { get; private set; } = [];
    private int _processTriggerCount;
    internal RoutineProcessSnapshotCaptureOptions StartedSnapshotCaptureOptions { get; private set; }
    internal IReadOnlyList<AudioRoutine> RoutingRoutines { get; private set; } = [];
    internal IReadOnlyList<AudioRoutine> SteamRoutines { get; set; } = [];
    internal bool MonitoringEnabled { get; set; }

    private void RefreshDerivedApplicationRoutineSnapshots()
    {
        List<AudioRoutine>? launchRoutines = null;
        _processTriggerCount = 0;
        RoutineProcessSnapshotCaptureOptions captureOptions = RoutineProcessSnapshotCaptureOptions.None;

        for (int i = 0; i < _applicationRoutines.Count; i++)
        {
            AudioRoutine routine = _applicationRoutines[i];
            if (routine.Speech != null || routine.ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive) continue;
            _processTriggerCount++;
            if (routine.ApplicationTriggerMode == ApplicationTriggerMode.AppLaunch)
            {
                launchRoutines ??= [];
                launchRoutines.Add(routine);
            }

            if (captureOptions == RoutineProcessSnapshotCaptureOptions.None &&
                RoutineTriggerPathHelper.LooksLikePackagedAppId(routine.TriggerAppPath))
            {
                captureOptions |= RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;
            }
        }

        if (captureOptions == RoutineProcessSnapshotCaptureOptions.None)
        {
            for (int i = 0; i < RoutingRoutines.Count; i++)
            {
                if (RoutineTriggerPathHelper.LooksLikePackagedAppId(RoutingRoutines[i].TargetAppPath))
                {
                    captureOptions |= RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;
                    break;
                }
            }
        }

        AppLaunchRoutines = launchRoutines ?? (IReadOnlyList<AudioRoutine>)[];
        StartedSnapshotCaptureOptions = captureOptions;
    }

    internal int DeferredWorkCount => _workQueue.DeferredOperationCount;
    internal Task[] SnapshotPendingTasks() => BackgroundTaskHelper.SnapshotPendingTasks(_tasks);

    internal bool HasUpdateBlockingWork
    {
        get
        {
            lock (Sync) return Lifetime.HasActiveAudioWork || !_tasks.IsEmpty || _workQueue.DeferredOperationCount != 0;
        }
    }

    internal DateTimeOffset? AutomaticResumeUtc
    {
        get
        {
            lock (Sync)
            {
                return GetAutomaticResumeUtcLocked();
            }
        }
    }

    private DateTimeOffset? GetAutomaticResumeUtcLocked() =>
        !_stopping && AutomaticPaused && _pauseDuration is { } duration
            ? _timeProvider.GetUtcNow() + TimeSpan.FromTicks(Math.Max(0, (duration - _timeProvider.GetElapsedTime(_pauseStarted)).Ticks))
            : null;

    internal RoutineWorkSnapshot CaptureWorkSnapshot()
    {
        lock (Sync)
        {
            DateTimeOffset? resume = GetAutomaticResumeUtcLocked();
            (int pendingOutput, int pendingInput) = Lifetime.PendingLeaseCounts;
            return new(MonitoringEnabled, _stopping, _tasks.Values.Count(static task => !task.IsCompleted),
                _workQueue.DeferredOperationCount, [.. _pendingWork.Keys.Order().Select(static kind => kind.ToString())], AutomaticPaused,
                AutomaticResumeUtc: resume,
                OutputSessionMonitoring: _outputSessionMonitoring,
                InputSessionMonitoring: _inputSessionMonitoring,
                ActiveAppAudioRuleSessions: Lifetime.ActiveAppAudioRuleSessionCount,
                PendingOutputLeases: pendingOutput,
                PendingInputLeases: pendingInput);
        }
    }

    internal ISteamBigPictureSignalMonitor SteamMonitor
    {
        get
        {
            lock (Sync)
            {
                ObjectDisposedException.ThrowIf(_stopping && !_steamMonitor.IsValueCreated, this);
                return _steamMonitor.Value;
            }
        }
    }

    internal RoutineSystemEventCoordinator SystemEvents
    {
        get
        {
            lock (Sync)
            {
                ObjectDisposedException.ThrowIf(_stopping, this);
                if (_systemEvents == null)
                {
                    _systemEvents = new(_callbacks.GetRoutines, _callbacks.GetDevices, _callbacks.ExecuteSystemEvent, _logger, _shutdown.Token,
                        audio: _audio, timeProvider: _timeProvider, recovered: ReconcileAfterRecovery,
                        powerSuspended: SetDefaultChecksSuspended);
                    _systemEvents.SetAutomaticPaused(AutomaticPaused);
                }
                return _systemEvents;
            }
        }
    }


    internal void EnableMonitoring()
    {
        lock (Sync)
        {
            if (_stopping || MonitoringEnabled) return;
            MonitoringEnabled = true;
            QueueDefaultCheck(0);
        }
    }

    internal IReadOnlyList<RoutineLifetimeService.Deactivation> ApplyConfiguration()
    {
        lock (Sync) { if (_stopping) return []; }
        IReadOnlyList<AudioRoutine> configured = _callbacks.GetRoutines();
        Availability.Observe(configured, _callbacks.GetDevices, evaluateTransitions: false);
        AudioRoutine[] expanded = [.. configured.Where(static routine => routine.Enabled)
            .SelectMany(static routine => routine.ExpandAutomaticTriggers())];
        lock (Sync)
        {
            if (_stopping) return [];
            RoutingRoutines = [.. configured.Where(static routine => routine.Enabled && routine.RouteToApplication
                && !routine.Conditions.RequiresRepair)];
            ApplicationRoutines = [.. expanded.Where(static routine => routine.HasApplicationTrigger &&
                (routine.ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive ||
                 routine.Speech?.Source == SpeechSource.Microphone || RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(routine.TriggerAppPath)))];
            _obsRoutines = [.. expanded.Where(static r => r.TriggerKind == RoutineTriggerKind.ObsStudio && r.HasExecutionTarget)];
            SignalIntegrationActivity();
            _deviceTargets = [.. expanded.Where(static r => r.TriggerKind == RoutineTriggerKind.DeviceActivity && r.HasExecutionTarget)
                .Select(static r => new RoutineActivityMonitor.Target(r))];
            _rangeTargets = [.. expanded.Where(static r => r.TriggerKind == RoutineTriggerKind.Scheduled && r.IsStatefulTrigger && r.HasExecutionTarget)
                .Select(static r => new RoutineActivityMonitor.Target(r))];
            _powerRoutines = [.. expanded.Where(static r => r.TriggerKind == RoutineTriggerKind.PowerSource && r.HasExecutionTarget)];
            ConfigureDefaults(expanded);
            SignalRanges();
            SignalAudioActivity();
            ApplicationExits.Configure(ApplicationRoutines);
            SteamRoutines = [.. expanded.Where(static routine => routine.TriggerKind == RoutineTriggerKind.SteamBigPicture && routine.HasExecutionTarget)];
            return Lifetime.Synchronize(ApplicationRoutines, SteamRoutines, expanded, RoutingRoutines);
        }
    }

    internal void UpdateAutomaticTriggers()
    {
        ScheduleTriggerCoordinator? schedule;
        NetworkTriggerCoordinator? network;
        ApplicationTriggerCoordinator? focus;
        var (scheduled, networkTriggered, focused) = DetectAutomaticMonitors(_callbacks.GetRoutines());
        lock (Sync)
        {
            if (_stopping) return;
            schedule = scheduled || _scheduleTriggerCoordinator.IsValueCreated ? _scheduleTriggerCoordinator.Value : null;
            network = networkTriggered || _networkTriggerCoordinator.IsValueCreated ? _networkTriggerCoordinator.Value : null;
            focus = focused || _applicationTriggerCoordinator.IsValueCreated ? _applicationTriggerCoordinator.Value : null;
        }
        if (scheduled) schedule!.Start(); else schedule?.Stop();
        if (networkTriggered) network!.Start(); else network?.Stop();
        focus?.RefreshRoutines();
        if (focused) focus!.Start(); else focus?.Stop();
    }

    internal static (bool Schedule, bool Network, bool Focus) DetectAutomaticMonitors(IReadOnlyList<AudioRoutine> routines)
    {
        bool schedule = false, network = false, focus = false;
        foreach (AudioRoutine routine in routines)
        {
            if (!routine.Enabled) continue;
            foreach (RoutineTrigger trigger in routine.EnumerateValidAutomaticTriggers())
            {
                schedule |= trigger.Kind == RoutineTriggerKind.Scheduled;
                network |= trigger.Kind == RoutineTriggerKind.Network;
                focus |= trigger.Kind == RoutineTriggerKind.Application && trigger.ApplicationMode == ApplicationTriggerMode.ProcessFocus;
                if (schedule && network && focus) return (true, true, true);
            }
        }
        return (schedule, network, focus);
    }

    internal void UpdateProcessMonitoring()
    {
        EnsureAudioActivityMonitoring();
        EnsureIntegrationMonitoring();
        EnsureEnvironmentMonitoring();
        lock (_processMonitorTransitionLock)
        {
            bool running = ProcessMonitor.IsRunning;
            RoutineAppStartMonitorDecision decision;
            lock (Sync)
            {
                decision = AppRoutineAppStartCoordinator.ResolveMonitorDecision(MonitoringEnabled, _stopping,
                    _processTriggerCount, Lifetime.LeaseCount,
                    Lifetime.ProcessTrackedSessionCount > 0 || Lifetime.LaunchCaptureOptions != null,
                    running || _processMonitorStartPending);
                if (decision.Action == RoutineAppStartMonitorAction.Start) _processMonitorStartPending = true;
            }
            if (decision.Action == RoutineAppStartMonitorAction.Stop) { ProcessMonitor.Stop(); return; }
            if (decision.Action != RoutineAppStartMonitorAction.Start) return;
            ProcessLifecycleMonitorStartResult result = ProcessMonitor.Start();
            bool keep;
            lock (Sync)
            {
                _processMonitorStartPending = false;
                keep = !_stopping && MonitoringEnabled && (_processTriggerCount > 0 || Lifetime.LeaseCount > 0 ||
                    Lifetime.ProcessTrackedSessionCount > 0 || Lifetime.LaunchCaptureOptions != null);
            }
            if (!keep) { ProcessMonitor.Stop(); return; }
            if (result.Success) _logger.Info("RoutineRuntimeCoordinator", "routine-application-trigger-monitor-active");
            else _logger.Warning("RoutineRuntimeCoordinator", () => $"routine-application-trigger-monitor-start-failed | reason={result.FailureReason ?? result.Status} appStartRoutinesAvailable=false");
        }
    }

    internal void UpdateRoutingSessionMonitoring()
    {
        if (_audio == null) return;
        lock (_sessionMonitorTransitionLock)
        {
            bool acquireOutput;
            bool releaseOutput;
            bool acquireInput;
            bool releaseInput;
            lock (Sync)
            {
                (int output, int input) = Lifetime.PendingLeaseCounts;
                (bool waitingOutput, bool waitingInput) = Lifetime.PendingLaunchDirections();
                bool desiredOutput = !_stopping && (output > 0 || waitingOutput || Lifetime.HasActiveAppAudioRuleSessions ||
                    (MonitoringEnabled && (_speechPlaybackRequested || Array.Exists(_deviceTargets, static t => t.Routine.RuntimeTrigger.Activity?.Playback == true)
                        || ApplicationRoutines.Any(static r =>
                        r.Speech == null && IsActivityTrigger(r) && r.ApplicationTriggerMode == ApplicationTriggerMode.PlaybackActive))));
                bool desiredInput = !_stopping && (input > 0 || waitingInput ||
                    (MonitoringEnabled && (_speechCaptureRequested || Array.Exists(_deviceTargets, static t => t.Routine.RuntimeTrigger.Activity?.Playback == false)
                        || ApplicationRoutines.Any(static r =>
                        IsActivityTrigger(r) && r.ApplicationTriggerMode == ApplicationTriggerMode.CaptureActive))));
                acquireOutput = desiredOutput && !_outputSessionMonitoring;
                releaseOutput = !desiredOutput && _outputSessionMonitoring;
                acquireInput = desiredInput && !_inputSessionMonitoring;
                releaseInput = !desiredInput && _inputSessionMonitoring;
                _outputSessionMonitoring = desiredOutput;
                _inputSessionMonitoring = desiredInput;
            }
            if (acquireOutput) _audio.AcquireSessionMonitoring(AudioMixerMode.Output); else if (releaseOutput) _audio.ReleaseSessionMonitoring(AudioMixerMode.Output);
            if (acquireInput) _audio.AcquireSessionMonitoring(AudioMixerMode.Input); else if (releaseInput) _audio.ReleaseSessionMonitoring(AudioMixerMode.Input);
        }
    }

    internal bool QueueWork(Func<CancellationToken, Task> work, string name,
        string? coalescingKey = null, Action? onDiscarded = null)
    {
        lock (Sync) return _workQueue.TryQueue(_tasks, _shutdown, work, name, coalescingKey, onDiscarded);
    }

    // Called under Sync. Long-lived observers must drain on shutdown without
    // consuming a work queue slot or keeping an otherwise idle app busy for updates.
    private bool QueueMonitor(Func<CancellationToken, Task> work, string name) =>
        BackgroundTaskHelper.TryQueue(_monitorTasks ??= new(concurrencyLevel: 1, capacity: 2),
            ref _monitorTaskId, _shutdown, () => _stopping, work,
            ex => _logger.Error("RoutineRuntimeCoordinator", () => $"monitor-failed | operation={name} error={ex.GetType().Name}", name, ex));

    internal bool HasPendingWork(RoutineRuntimeWork kind) { lock (Sync) return _pendingWork.ContainsKey(kind); }

    internal bool QueueDebounced(RoutineRuntimeWork kind, int delayMs, Func<CancellationToken, Task> work, string name, bool replace = true)
    {
        CancellationTokenSource source;
        lock (Sync)
        {
            if (_stopping || (!replace && _pendingWork.ContainsKey(kind))) return false;
            CancelWork(kind);
            source = new();
            _pendingWork.Add(kind, source);
            Task Execute(CancellationToken token) => AppDebouncedBackgroundWorkCoordinator.ExecuteDelayedAsync(source,
                owned => ReleaseWork(kind, owned), delayMs, work, token, _timeProvider);
            if (kind != RoutineRuntimeWork.SteamMaintenance)
                return QueueWork(Execute, name, coalescingKey: kind.ToString(), onDiscarded: () => ReleaseWork(kind, source));
            if (QueueMonitor(Execute, name)) return true;
            ReleaseWork(kind, source);
            return false;
        }
    }

    internal void QueueRoutingRefresh(Func<string, int, CancellationToken, Task> refresh) =>
        QueueRoutingRefresh(triggerMode: null, (operationId, signals, _, token) => refresh(operationId, signals, token));

    internal void QueueRoutingRefresh(AudioMixerMode? triggerMode, Func<string, int, bool, CancellationToken, Task> refresh)
    {
        lock (Sync)
        {
            if (_stopping) return;
            if (triggerMode == AudioMixerMode.Input)
            {
                if (Lifetime.PendingLeaseCounts.Input == 0) return;
            }
            else if (Lifetime.LeaseCount == 0 && !Lifetime.HasActiveAppAudioRuleSessions)
            {
                return;
            }

            if (triggerMode is null or AudioMixerMode.Output)
            {
                _routingRefreshOutputPending = true;
            }

            _routingSignals++;
            QueueDebounced(RoutineRuntimeWork.RoutingRefresh, RuntimeTuningConfig.MixerSessionRefreshDebounceMs,
                async token =>
                {
                    bool runOutputRules;
                    int signals;
                    lock (Sync)
                    {
                        token.ThrowIfCancellationRequested();
                        runOutputRules = _routingRefreshOutputPending;
                        signals = _routingSignals;
                        _routingSignals = 0;
                    }
                    await refresh($"app-start-lease-refresh:{Guid.NewGuid():N}", signals, runOutputRules, token);
                    // An input event can replace an in-flight output pass. Keep its output
                    // demand until the current pass finishes, even if a cancelled callback returns normally.
                    if (runOutputRules)
                    {
                        lock (Sync)
                            if (!token.IsCancellationRequested) _routingRefreshOutputPending = false;
                    }
                }, nameof(QueueRoutingRefresh));
        }
    }

    internal void CancelWork(RoutineRuntimeWork kind)
    {
        lock (Sync)
        {
            if (!_pendingWork.Remove(kind, out CancellationTokenSource? source)) return;
            try { source.Cancel(); }
            finally { source.Dispose(); }
        }
    }

    private void ReleaseWork(RoutineRuntimeWork kind, CancellationTokenSource source)
    {
        lock (Sync)
        {
            if (_pendingWork.TryGetValue(kind, out CancellationTokenSource? current) && ReferenceEquals(source, current)) _pendingWork.Remove(kind);
            source.Dispose();
        }
    }

    internal void BeginShutdown()
    {
        lock (Sync)
        {
            if (_stopping) return;
            _stopping = true;
            Speech.SpeechAnalysis.StopAll();
            _pauseTimer?.Dispose();
            _pauseTimer = null;
            MonitoringEnabled = false;
            _defaults = null;
            Lifetime.Stop();
            _workQueue.ClearDeferredOperations();
            _shutdown.Cancel();
            foreach (RoutineRuntimeWork kind in _pendingWork.Keys.ToArray()) CancelWork(kind);
            _systemEvents?.Dispose();
            if (_steamMonitor.IsValueCreated) _steamMonitor.Value.Signaled -= OnSteamSignal;
        }
        StopTriggers();
    }

    internal void StopTriggers()
    {
        StopPowerMonitoring();
        ApplicationExits.Reset();
        if (_scheduleTriggerCoordinator.IsValueCreated) _scheduleTriggerCoordinator.Value.Dispose();
        if (_networkTriggerCoordinator.IsValueCreated) _networkTriggerCoordinator.Value.Dispose();
        if (_applicationTriggerCoordinator.IsValueCreated) _applicationTriggerCoordinator.Value.Dispose();
    }

    internal async Task DrainWorkAsync()
    {
        Task[] tasks;
        lock (Sync)
        {
            tasks = SnapshotPendingTasks();
            if (_stopping && _monitorTasks != null) tasks = [.. tasks, .. _monitorTasks.Values];
            if (_systemEvents != null) tasks = [.. tasks, _systemEvents.DrainAsync()];
        }
        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
    }

    public ValueTask DisposeAsync()
    {
        lock (Sync) return new(_disposeTask ??= Task.Run(DisposeCoreAsync));
    }

    private async Task DisposeCoreAsync()
    {
        BeginShutdown();
        await DrainWorkAsync().ConfigureAwait(false);
        await Lifetime.DrainAsync().ConfigureAwait(false);
        UpdateRoutingSessionMonitoring();
        await Task.Factory.StartNew(() =>
        {
            try { ProcessMonitor.Dispose(); }
            finally
            {
                if (_steamMonitor.IsValueCreated)
                {
                    _steamMonitor.Value.Signaled -= OnSteamSignal;
                    _steamMonitor.Value.Dispose();
                }
                else Interlocked.Exchange(ref _unmaterializedSteamMonitor, null)?.Dispose();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).ConfigureAwait(false);
        _shutdown.Dispose();
    }

    private void OnSteamSignal(SteamBigPictureSignal signal) { if (!_stopping) _callbacks.SteamSignaled(signal); }
}
