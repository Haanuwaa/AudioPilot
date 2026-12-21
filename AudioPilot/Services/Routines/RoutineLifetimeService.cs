using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>Owns stateful activations and serializes their audio changes with restoration.</summary>
internal sealed partial class RoutineLifetimeService(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private sealed record Activation(AudioRoutine Routine, int ProcessId, CancellationTokenSource Cancellation, bool IsManual)
    {
        internal bool Started { get; set; }
        internal bool Delaying { get; set; } = !IsManual && Routine.TriggerDelaySeconds > 0;
    }

    internal readonly record struct ActivationEnd(IReadOnlyList<Deactivation> Sessions, RoutineAppOutputLease? Lease);

    internal readonly record struct Deactivation(RoutineStatefulSession Session, long LatestSequence, long Revision);

    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _audioGate = new(1, 1);
    private readonly Dictionary<string, RoutineStatefulSession> _sessions = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, Activation> _activations = [with(StringComparer.OrdinalIgnoreCase)];
    private Dictionary<string, string>? _configuredRoutines;
    private string? _restoringId;

    // The audio gate serializes releases. Keep per-utterance transitions out of exported diagnostics.
    internal Dictionary<string, RoutineActivity> CaptureActivity()
    {
        var activity = new Dictionary<string, RoutineActivity>(StringComparer.OrdinalIgnoreCase);
        void Add(string id, RoutineActivity state) => activity[id] = activity.GetValueOrDefault(id) | state;
        lock (_sync)
        {
            foreach (var session in _sessions.Values)
                if (session.ActiveTrigger?.Speech == null)
                    Add(session.RoutineId, session.RestorePreviousAudioOnDeactivate ? RoutineActivity.Temporary : RoutineActivity.Active);
            foreach (var activation in _activations.Values)
                if (activation.IsManual || activation.Routine.Speech == null)
                    Add(activation.Routine.Id, activation.Delaying ? RoutineActivity.Delay : activation.Started ? RoutineActivity.Running : RoutineActivity.Queued);
            foreach (var lease in _leases.Values)
                if (RoutineApplicationRouting.IsRoutineAppOutputLeaseOutputPending(lease) ||
                    RoutineApplicationRouting.IsRoutineAppOutputLeaseInputPending(lease) ||
                    RoutineApplicationRouting.IsRoutineAppOutputLeaseAppAudioPending(lease))
                    Add(lease.RoutineId, RoutineActivity.Waiting);
            if (_restoringId != null) Add(_restoringId, RoutineActivity.Restoring);
        }
        return activity;
    }

    private long _sequence;
    private long _revision;
    private bool _stopping;
    private bool _automaticPaused;

    internal bool HasPublishableSession(string routineId)
    {
        lock (_sync)
        {
            foreach (var session in _sessions.Values)
                if (session.ActiveTrigger?.Speech == null && string.Equals(session.RoutineId, routineId, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    internal bool AutomaticPaused { get { lock (_sync) return _automaticPaused; } }
    internal bool HasActiveAudioWork
    {
        get
        {
            // Deactivation removes the session before it finishes restoring the audio.
            lock (_sync) return _activations.Count != 0 || _sessions.Count != 0 || _leases.Count != 0 || _audioGate.CurrentCount == 0;
        }
    }

    internal void SetAutomaticPaused(bool paused)
    {
        List<CancellationTokenSource>? toCancel = null;
        lock (_sync)
        {
            _automaticPaused = paused;
            if (paused)
            {
                foreach (Activation activation in _activations.Values)
                {
                    if (!activation.IsManual && !activation.Started)
                    {
                        toCancel ??= [];
                        toCancel.Add(activation.Cancellation);
                    }
                }
            }
        }

        CancelActivationsOutsideLock(toCancel);
    }
    private IProcessLifecycleMonitor? _processMonitor;
    private Action<int>? _onStarted;
    private Action<int>? _onStopped;

    internal IReadOnlyList<RoutineStatefulSession> Sessions
    {
        get { lock (_sync) return [.. _sessions.Values]; }
    }

    // Speech and website activity follow their source monitors, not process exits.
    internal int ProcessTrackedSessionCount
    {
        get
        {
            lock (_sync)
            {
                int count = 0;
                foreach (var session in _sessions.Values)
                    if (session.TriggerKind == RoutineTriggerKind.Application && session.ActiveTrigger?.Speech == null &&
                        session.ActiveTrigger?.ApplicationMode != ApplicationTriggerMode.WebsiteActive) count++;
                return count;
            }
        }
    }

    internal bool HasActiveAppAudioRuleSessions
    {
        get
        {
            lock (_sync)
            {
                foreach (var session in _sessions.Values)
                    if (session.AppAudioRules.Count > 0) return true;
                return false;
            }
        }
    }

    internal int ActiveAppAudioRuleSessionCount
    {
        get
        {
            lock (_sync)
            {
                HashSet<(string RoutineId, long ActivationSequence)>? activations = null;
                foreach (RoutineStatefulSession session in _sessions.Values)
                {
                    if (session.ActiveTrigger?.Speech == null && session.AppAudioRules.Count > 0)
                    {
                        activations ??= [];
                        activations.Add((session.RoutineId.ToUpperInvariant(), session.ActivationSequence));
                    }
                }

                return activations?.Count ?? 0;
            }
        }
    }

    internal bool IsApplicationTriggerActive(AudioRoutine routine, int processId)
    {
        string key = AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(routine, processId);
        lock (_sync) return _sessions.ContainsKey(key);
    }

    internal bool IsSessionActive(string sessionKey, long activationSequence)
    {
        lock (_sync)
        {
            return _sessions.TryGetValue(sessionKey, out RoutineStatefulSession? current)
                && current.ActivationSequence == activationSequence;
        }
    }

    internal bool HasActiveActivation(string routineId, long activationSequence)
    {
        lock (_sync)
        {
            foreach (RoutineStatefulSession session in _sessions.Values)
            {
                if (session.ActivationSequence == activationSequence
                    && string.Equals(session.RoutineId, routineId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal Dictionary<string, RoutineStatefulSession> SessionsForTests => _sessions;

    internal RoutineStatefulSession Register(AudioRoutine routine, int? processId, RoutineAudioRestoreSnapshot? snapshot, RoutineProcessSnapshot? processIdentity = null, RoutineAppOutputLease? routingLease = null, CancellationToken cancellationToken = default) =>
        Register(routine, processId, snapshot, processIdentity, routingLease, appliedAppAudioRuleSessionKeys: null, launchRoutes: null, cancellationToken);

    internal RoutineStatefulSession Register(AudioRoutine routine, int? processId, RoutineAudioRestoreSnapshot? snapshot, RoutineProcessSnapshot? processIdentity, RoutineAppOutputLease? routingLease, IReadOnlyCollection<string>? appliedAppAudioRuleSessionKeys, IReadOnlyList<RoutineLaunchRoute>? launchRoutes = null, CancellationToken cancellationToken = default)
    {
        RoutineAudioRestoration? displaced = null;
        RoutineStatefulSession session;
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_stopping) throw new OperationCanceledException("Routine lifetimes are stopping.", cancellationToken);
            long sequence = ++_sequence;
            if (routingLease != null && IsLeaseCurrent(routingLease))
            {
                _leases[routingLease.LeaseKey].AutomaticActivationSequence = sequence;
                routingLease = _leases[routingLease.LeaseKey].Clone();
            }
            session = AppRoutineStatefulCoordinator.CreateSession(routine, processId, sequence, snapshot, processIdentity, routingLease, appliedAppAudioRuleSessionKeys);
            session.AppAudioRuleTracker.LaunchRoutes = launchRoutes;
            if (_sessions.TryGetValue(session.SessionKey, out var previous)) displaced = previous.RestoreSnapshot?.AudioRestoration;
            _sessions[session.SessionKey] = session;
            if (displaced != null && _sessions.Values.Any(other => ReferenceEquals(other.RestoreSnapshot?.AudioRestoration, displaced))) displaced = null;
            _revision++;
        }
        displaced?.Dispose();
        return session;
    }

    /// <summary>Joins an existing OR activation without applying audio again or replacing its original restoration state.</summary>
    internal bool TryJoinActiveRoutine(AudioRoutine routine, int? processId, RoutineProcessSnapshot? identity, bool trackLifetime, bool extendApplicationRouting, CancellationToken cancellationToken, Func<bool>? isEligible = null)
    {
        string actions = AppRoutineStatefulCoordinator.CreateRoutineActionFingerprint(routine);
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_sessions.Values.Any(session => string.Equals(session.RoutineId, routine.Id, StringComparison.OrdinalIgnoreCase) && session.ActionFingerprint == actions)) return false;
        }
        if (isEligible?.Invoke() == false) return false;
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RoutineStatefulSession? active = _sessions.Values.FirstOrDefault(session =>
                string.Equals(session.RoutineId, routine.Id, StringComparison.OrdinalIgnoreCase) && session.ActionFingerprint == actions);
            if (active == null) return false;
            if (trackLifetime && routine.IsStatefulTrigger)
            {
                string key = AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(routine, processId);
                if (!_sessions.TryGetValue(key, out RoutineStatefulSession? existing) ||
                    (existing.ProcessIdentity is { } previousIdentity && identity is { } currentIdentity && !IsSameProcess(previousIdentity, currentIdentity)))
                {
                    RoutineAppOutputLease? routingLease = active.RoutingLease;
                    if (extendApplicationRouting && routine.RouteToApplication && processId is > 0 &&
                        string.Equals(Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath),
                            Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TriggerAppPath), StringComparison.OrdinalIgnoreCase))
                    {
                        routingLease = RegisterLease(routine, processId.Value, false, false, false, identity,
                            captureAppAudioRestore: routine.RestorePreviousAudioOnDeactivate && routine.IsStatefulTrigger,
                            cancellationToken: cancellationToken)?.Lease;
                        if (routingLease != null)
                        {
                            _leases[routingLease.LeaseKey].AutomaticActivationSequence = active.ActivationSequence;
                            routingLease = _leases[routingLease.LeaseKey].Clone();
                        }
                    }
                    _sessions[key] = AppRoutineStatefulCoordinator.CreateSession(routine, processId, active.ActivationSequence,
                        active.RestoreSnapshot, identity, routingLease, appAudioRuleTracker: active.AppAudioRuleTracker);
                }
            }
            return true;
        }
    }

    internal async Task<T> RunActivationAsync<T>(AudioRoutine routine, int processId, Func<CancellationToken, Task<T>> execute, bool isManual = false, CancellationToken cancellationToken = default)
    {
        AudioRoutine snapshot = routine.Clone();
        string key = AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(snapshot, processId) + (isManual ? "|manual" : string.Empty);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var activation = new Activation(snapshot, processId, cancellation, isManual);
        CancellationTokenSource? previousCancellation = null;
        lock (_sync)
        {
            if (_stopping || (!activation.IsManual && !IsCurrentActivation(activation)))
                throw new OperationCanceledException("The routine activation is no longer current.", cancellationToken);
            if (_activations.TryGetValue(key, out Activation? previous))
                previousCancellation = previous.Cancellation;
            _activations[key] = activation;
        }
        CancelOutsideLock(previousCancellation);

        bool acquired = false;
        try
        {
            if (!isManual && snapshot.TriggerDelaySeconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(snapshot.TriggerDelaySeconds), _timeProvider, cancellation.Token);
                lock (_sync) activation.Delaying = false;
            }
            await _audioGate.WaitAsync(cancellation.Token);
            acquired = true;
            cancellation.Token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (_stopping || (!activation.IsManual && !IsCurrentActivation(activation)))
                    throw new OperationCanceledException("The routine activation is no longer current.", cancellation.Token);
                activation.Started = true;
            }
            return await execute(cancellation.Token);
        }
        finally
        {
            if (acquired)
                _audioGate.Release();
            lock (_sync)
            {
                if (_activations.TryGetValue(key, out Activation? current) && ReferenceEquals(current, activation))
                    _activations.Remove(key);
            }
        }
    }

    internal ActivationEnd CancelActivation(AudioRoutine routine, int processId)
    {
        string key = AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(routine, processId);
        CancellationTokenSource? toCancel = null;
        ActivationEnd result;
        lock (_sync)
        {
            _claims.Remove(RoutineApplicationRouting.CreateRoutineAppOutputLeaseKey(routine.RuntimeTriggerKey, processId));
            if (_activations.TryGetValue(key, out Activation? activation))
                toCancel = activation.Cancellation;
            result = new(CaptureDeactivations(session => string.Equals(session.SessionKey, key, StringComparison.OrdinalIgnoreCase)),
                FindLease(RoutineApplicationRouting.CreateRoutineAppOutputLeaseKey(routine.Id, processId)));
        }
        CancelOutsideLock(toCancel);
        return result;
    }

    internal void AttachProcessMonitor(IProcessLifecycleMonitor monitor, Action<int> started, Action<int> stopped)
    {
        lock (_sync)
        {
            if (_stopping) return;
            if (_processMonitor != null)
            {
                _processMonitor.ProcessStarted -= _onStarted;
                _processMonitor.ProcessStopped -= _onStopped;
            }
            _processMonitor = monitor;
            _onStarted = started;
            _onStopped = processId => { CancelProcess(processId); stopped(processId); };
            monitor.ProcessStarted += _onStarted;
            monitor.ProcessStopped += _onStopped;
        }
    }

    internal void CancelTrigger(RoutineTriggerKind kind)
    {
        List<CancellationTokenSource>? toCancel = null;
        lock (_sync)
        {
            foreach (Activation activation in _activations.Values)
            {
                if (!activation.IsManual && activation.Routine.TriggerKind == kind)
                {
                    toCancel ??= [];
                    toCancel.Add(activation.Cancellation);
                }
            }
        }
        CancelActivationsOutsideLock(toCancel);
    }

    internal void CancelProcess(int processId)
    {
        List<CancellationTokenSource>? toCancel = null;
        lock (_sync)
        {
            foreach (Activation activation in _activations.Values)
            {
                if (activation.Routine.TriggerKind == RoutineTriggerKind.Application && activation.ProcessId == processId)
                {
                    toCancel ??= [];
                    toCancel.Add(activation.Cancellation);
                }
            }
        }
        CancelActivationsOutsideLock(toCancel);
    }

    private bool IsCurrentActivation(Activation activation) => (activation.IsManual || activation.Started || !_automaticPaused) &&
        ((activation.IsManual && !activation.Routine.IsStatefulTrigger) || _configuredRoutines == null ||
        (_configuredRoutines.TryGetValue(activation.Routine.RuntimeTriggerKey, out string? fingerprint) &&
            fingerprint == AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(activation.Routine)));

    internal IReadOnlyList<Deactivation> Synchronize(IReadOnlyList<AudioRoutine> applications, IReadOnlyList<AudioRoutine> steam,
        IReadOnlyList<AudioRoutine>? automatic = null, IReadOnlyList<AudioRoutine>? routing = null)
    {
        List<CancellationTokenSource>? toCancel = null;
        IReadOnlyList<Deactivation> deactivations;
        lock (_sync)
        {
            _configuredRoutines = (automatic as IEnumerable<AudioRoutine> ?? applications.Concat(steam)).Where(static routine => routine.Enabled)
                .GroupBy(static routine => routine.RuntimeTriggerKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static group => group.Key, static group => AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(group.Last()), StringComparer.OrdinalIgnoreCase);
            SynchronizeClaims(applications);
            foreach (Activation activation in _activations.Values)
            {
                if (!IsCurrentActivation(activation))
                {
                    toCancel ??= [];
                    toCancel.Add(activation.Cancellation);
                }
            }
            HashSet<string> keys = new(AppRoutineStatefulCoordinator.GetInvalidRoutineStatefulSessionKeys(_sessions, applications, steam, _configuredRoutines), StringComparer.OrdinalIgnoreCase);
            if (routing != null)
            {
                RetireRoutingForDeactivations(keys);
                SynchronizeLeases(routing);
            }
            deactivations = CaptureDeactivations(session => keys.Contains(session.SessionKey));
        }
        CancelActivationsOutsideLock(toCancel);
        return deactivations;
    }

    internal IReadOnlyList<Deactivation> CaptureEnded(IReadOnlyList<RoutineProcessSnapshot> snapshots)
    {
        lock (_sync)
        {
            HashSet<string> keys = [.. AppRoutineStatefulCoordinator.GetEndedAppStartSessionKeys(_sessions, snapshots)];
            return CaptureDeactivations(session => keys.Contains(session.SessionKey));
        }
    }

    internal IReadOnlyList<Deactivation> CaptureDeactivations(Func<RoutineStatefulSession, bool> predicate)
    {
        lock (_sync)
        {
            long latest = AppRoutineStatefulCoordinator.GetLatestActivationSequence(_sessions.Values);
            return [.. _sessions.Values.Where(predicate).OrderByDescending(static session => session.ActivationSequence)
                .Select(session => new Deactivation(session, latest, _revision))];
        }
    }

    internal async Task<bool> TryResumeDuckingAsync(AudioRoutine routine, int processId, Func<bool> active, CancellationToken token)
    {
        // Only a pure volume reduction may retain its activation through a short pause.
        // Other actions, conditions and activation delays need the full execution path.
        if (!routine.IsTemporaryDuckOnly || routine.HasConditions || routine.HasTriggerDelay ||
            routine.AppAudioRules?.Exists(static rule => rule is { Duck: true } &&
                (rule.ReturnFadeMilliseconds ?? rule.FadeMilliseconds) > 0) != true) return false;
        string key = AppRoutineStatefulCoordinator.CreateRoutineStatefulSessionKey(routine, processId);
        await _audioGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RoutineAudioRestoration? restoration;
            lock (_sync)
            {
                if (_stopping || _automaticPaused || !_sessions.TryGetValue(key, out var session) ||
                    session.ActiveTrigger is not { } trigger || (trigger.Speech == null && trigger.PlaybackSignal == null) ||
                    !session.RestorePreviousAudioOnDeactivate ||
                    _sessions.Values.Any(other => !ReferenceEquals(session, other) &&
                        string.Equals(session.RoutineId, other.RoutineId, StringComparison.OrdinalIgnoreCase)))
                    return false;
                restoration = session.RestoreSnapshot?.AudioRestoration;
            }
            return restoration != null && await Task.Run(() => restoration.TryResumeDucking(active), token).ConfigureAwait(false);
        }
        finally { _audioGate.Release(); }
    }

    internal Task DeactivateAsync(Deactivation deactivation, Func<RoutineStatefulSession, bool, Task> apply) =>
        DeactivateAsync(deactivation, (session, shouldRestoreSystem, _) => apply(session, shouldRestoreSystem));

    internal async Task DeactivateAsync(Deactivation deactivation, Func<RoutineStatefulSession, bool, bool, Task> apply)
    {
        await _audioGate.WaitAsync();
        try
        {
            // Keep the audio gate until native cleanup and the caller's teardown both finish. Decide ownership
            // inside the background work so a queued deactivation cannot use an earlier session snapshot.
            (bool ShouldRestoreSystem, bool ShouldRestoreOwned)? outcome = await Task.Run<(bool, bool)?>(() =>
            {
                bool restoreOwned;
                bool restoreSystem;
                RoutineAudioRestoration? muteRestoration;
                lock (_sync)
                {
                    RoutineStatefulSession expected = deactivation.Session;
                    if (!_sessions.TryGetValue(expected.SessionKey, out RoutineStatefulSession? current) || !ReferenceEquals(current, expected))
                    {
                        if (!_sessions.Values.Any(session => OwnsSameActivation(session, expected)))
                            _retiredRoutingLeases.RemoveAll(lease => IsOwnedByActivation(lease, expected));
                        return null;
                    }
                    bool isLastForRoutine = !_sessions.Values.Any(other => !ReferenceEquals(other, expected) && string.Equals(other.RoutineId, expected.RoutineId, StringComparison.OrdinalIgnoreCase));
                    restoreOwned = isLastForRoutine && expected.RestorePreviousAudioOnDeactivate;
                    restoreSystem = restoreOwned && expected.ActivationSequence == deactivation.LatestSequence &&
                        deactivation.Revision == _revision;
                    _sessions.Remove(expected.SessionKey);
                    if (restoreOwned && expected.ActiveTrigger?.Speech == null) _restoringId = expected.RoutineId;
                    muteRestoration = expected.RestoreSnapshot?.AudioRestoration;
                    if (muteRestoration != null && _sessions.Values.Any(other => ReferenceEquals(other.RestoreSnapshot?.AudioRestoration, muteRestoration)))
                        muteRestoration = null;
                }
                muteRestoration?.Complete(restoreOwned);
                return (restoreSystem, restoreOwned);
            });
            if (outcome is { } value)
                await apply(deactivation.Session, value.ShouldRestoreSystem, value.ShouldRestoreOwned);
        }
        finally
        {
            lock (_sync) _restoringId = null;
            _audioGate.Release();
        }
    }

    internal static bool IsSameProcess(RoutineProcessSnapshot expected, RoutineProcessSnapshot current)
    {
        return expected.ProcessId == current.ProcessId &&
            string.Equals(expected.ExecutablePath, current.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
            (!expected.StartTimeUtcTicks.HasValue || !current.StartTimeUtcTicks.HasValue || expected.StartTimeUtcTicks == current.StartTimeUtcTicks);
    }

    internal static bool IsKnownDifferentProcess(RoutineProcessSnapshot expected, RoutineProcessSnapshot current) =>
        current.IdentityUnavailable
            ? expected.StartTimeUtcTicks is long expectedStart && current.StartTimeUtcTicks is long currentStart && expectedStart != currentStart
            : !IsSameProcess(expected, current);

    internal async Task DrainAsync()
    {
        await _audioGate.WaitAsync();
        _audioGate.Release();
    }

    internal async Task<bool> ApplyRoutingAsync(Func<bool> isCurrent, Func<Task<bool>> apply, CancellationToken cancellationToken = default)
    {
        await _audioGate.WaitAsync(cancellationToken);
        try
        {
            lock (_sync)
                if (_stopping) return false;
            return isCurrent() && await apply();
        }
        finally { _audioGate.Release(); }
    }

    internal void Stop()
    {
        List<CancellationTokenSource>? toCancel = null;
        lock (_sync)
        {
            _stopping = true;
            _claims.Clear();
            if (_processMonitor != null)
            {
                _processMonitor.ProcessStarted -= _onStarted;
                _processMonitor.ProcessStopped -= _onStopped;
                _processMonitor = null;
                _onStarted = null;
                _onStopped = null;
            }
            foreach (Activation activation in _activations.Values)
            {
                toCancel ??= [];
                toCancel.Add(activation.Cancellation);
            }
        }
        CancelActivationsOutsideLock(toCancel);
    }

    private static void CancelActivationsOutsideLock(List<CancellationTokenSource>? cancellations)
    {
        if (cancellations == null)
        {
            return;
        }

        foreach (CancellationTokenSource cancellation in cancellations)
        {
            CancelOutsideLock(cancellation);
        }
    }

    private static void CancelOutsideLock(CancellationTokenSource? cancellation)
    {
        if (cancellation == null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }
    }
}

[Flags]
internal enum RoutineActivity
{
    None = 0,
    Active = 1,
    Temporary = 2,
    Delay = 4,
    Running = 8,
    Queued = 16,
    Waiting = 32,
    Restoring = 64,
    Conflict = 128,
    LastSkipped = 256,
    LastFailed = 512,
    ShortcutWarning = 1024,
    BlockedSkip = 2048,
}
