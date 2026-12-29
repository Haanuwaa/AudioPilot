using AudioPilot.Coordinators;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineRuntimeCoordinator
{
    private volatile RoutineDefaultObserver? _defaults;
    private volatile bool _defaultChecksSuspended;

    private void SetDefaultChecksSuspended(bool suspended)
    {
        lock (Sync)
        {
            if (_stopping) return;
            _defaultChecksSuspended = suspended;
            CancelWork(RoutineRuntimeWork.DefaultDevice);
            _defaults?.PowerChanged(suspended);
        }
    }

    internal void RefreshDefaultRoles()
    {
        if (_audio == null || _defaults == null) return;
        lock (Sync)
        {
            if (_defaults is { } observer && observer.RolesChanged(_audio.PlaybackDetectionRole, _audio.RecordingDetectionRole))
                ConfigureDefaults(observer.Routines);
        }
    }

    // Called under Sync. A change in the user's detection role needs a new
    // baseline just like changing the trigger's selected device.
    private void ConfigureDefaults(AudioRoutine[] routines)
    {
        if (_audio == null && _callbacks.GetDefaultId == null) return;
        var next = RoutineDefaultObserver.Create(routines, _timeProvider,
            playback => playback ? _audio?.PlaybackDetectionRole ?? Role.Multimedia : _audio?.RecordingDetectionRole ?? Role.Console);
        if (_defaults?.SameConfiguration(next) ?? next == null) return;
        _defaults = next;
        CancelWork(RoutineRuntimeWork.DefaultDevice);
        QueueDefaultCheck(0);
    }

    internal void SignalDefaultChange(DataFlow flow, Role role)
    {
        if (_defaults?.Watches(flow == DataFlow.Render, role) == true) QueueDefaultCheck();
    }

    private void QueueDefaultCheck(int delayMs = 450)
    {
        lock (Sync)
        {
            if (_stopping || _defaultChecksSuspended || !MonitoringEnabled || AutomaticPaused || _defaults is not { } observer) return;
            delayMs = Math.Max(delayMs, observer.WakeDelayMilliseconds);
            QueueDebounced(RoutineRuntimeWork.DefaultDevice, delayMs, async token =>
            {
                var readings = await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                    () => observer.Read(ReadDefaultId, ReadInventory), token);
                AudioRoutine[] dispatch;
                lock (Sync)
                {
                    token.ThrowIfCancellationRequested();
                    if (_stopping || _defaultChecksSuspended || AutomaticPaused || _defaults != observer) return;
                    dispatch = observer.Observe(readings);
                }
                foreach (var routine in dispatch)
                {
                    if (_stopping || _defaultChecksSuspended || AutomaticPaused || _defaults != observer) break;
                    _callbacks.ExecuteScheduled(routine, "device-default");
                }
            }, "routine-default-device");
        }
    }

    private string? ReadDefaultId(bool playback, bool communications)
    {
        try
        {
            if (_callbacks.GetDefaultId != null) return _callbacks.GetDefaultId(playback, communications);
            return RoutineReadOperations.ReadDefaultDevice(_audio!, playback, communications)?.Id;
        }
        catch (Exception ex)
        {
            _logger.Warning("RoutineDefault", $"default-read-failed | error={ex.GetType().Name}");
            return null;
        }
    }

    private IReadOnlyList<CycleDevice> ReadInventory(bool playback)
    {
        try { return _callbacks.GetDevices(playback); }
        catch (Exception ex)
        {
            _logger.Warning("RoutineDefault", $"device-read-failed | error={ex.GetType().Name}");
            return new AudioDeviceInventory([], false);
        }
    }

    internal async Task<bool> RecheckDefaultAsync(AudioRoutine source, CancellationToken token)
    {
        var observer = _defaults;
        if (observer == null || _defaultChecksSuspended || AutomaticPaused || _stopping) return false;
        var current = await ComThreadingHelper.RunOnCoreAudioThreadAsync(
            () => observer.Read(ReadDefaultId, ReadInventory, source), token);
        lock (Sync)
            return !_stopping && !AutomaticPaused && _defaults == observer && observer.IsCurrent(source, current);
    }

    internal void OnRoleRestored(bool playback, Role role, string id)
    {
        lock (Sync) _defaults?.MarkWrite(playback, role, id);
    }

    internal RoutineExecutionOperations TrackDefaultWrites(RoutineExecutionOperations operations)
    {
        if (_defaults == null) return operations;
        return operations with { SwitchRolesAsync = SwitchAsync };

        async ValueTask<RoutineRoleSwitchResult> SwitchAsync(RoutineDeviceSwitchRequest request)
        {
            var observer = _defaults;
            if (observer == null) return await operations.SwitchRolesAsync(request);
            var roles = request.Roles;
            lock (Sync)
                foreach (Role role in roles) observer.MarkWrite(request.Playback, role, request.Target.Id, pending: true);
            bool changed = false;
            try
            {
                var result = await operations.SwitchRolesAsync(request);
                changed = result.Success && result.Changed;
                return result;
            }
            finally
            {
                lock (Sync)
                    foreach (Role role in roles) observer.FinishWrite(request.Playback, role, request.Target.Id, changed);
            }
        }
    }
}

/// <summary>One event-driven observer for the configured endpoint roles. Only Read runs outside the runtime lock.</summary>
internal sealed class RoutineDefaultObserver
{
    internal readonly record struct Reading(string? Id, bool? Selected);
    private sealed class Rule(AudioRoutine routine, Role role)
    {
        internal AudioRoutine Routine { get; } = routine;
        internal Role Role { get; } = role;
        internal string Fingerprint { get; } = AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine);
        internal bool Playback => Routine.TriggerDevice!.Playback;
        internal bool Communications => Routine.DeviceTransition is DeviceAvailabilityTransition.BecomesCommunicationsDefault
            or DeviceAvailabilityTransition.StopsBeingCommunicationsDefault;
        internal bool Expected => Routine.DeviceTransition is DeviceAvailabilityTransition.BecomesDefault
            or DeviceAvailabilityTransition.BecomesCommunicationsDefault;
        internal bool? Selected;
        internal AudioRoutine? Pending;
        internal string? WriteId;
        internal long? Completed;
    }

    private readonly Rule[] _rules;
    private readonly TimeProvider _clock;
    private long? _wakeStarted;

    // A temporary Windows fallback can outlast the normal role debounce. Compare
    // against the pre-sleep role only after the device recovery window has elapsed.
    internal void PowerChanged(bool suspended)
    {
        _wakeStarted = suspended ? null : _clock.GetTimestamp();
        foreach (var rule in _rules) rule.Pending = null;
    }

    internal int WakeDelayMilliseconds
    {
        get
        {
            if (_wakeStarted is not long start) return 0;
            var remaining = RoutineDeviceAvailabilityCoordinator.WakeConfirmationLimit - _clock.GetElapsedTime(start);
            return remaining > TimeSpan.Zero ? (int)Math.Ceiling(remaining.TotalMilliseconds) : 0;
        }
    }

    private RoutineDefaultObserver(Rule[] rules, TimeProvider clock) => (_rules, _clock) = (rules, clock);

    internal static RoutineDefaultObserver? Create(AudioRoutine[] routines, TimeProvider clock, Func<bool, Role> primary)
    {
        List<Rule>? rules = null;
        foreach (var routine in routines)
        {
            if (routine.TriggerKind != RoutineTriggerKind.DeviceAvailability || !routine.Enabled || !routine.HasExecutionTarget
                || routine.TriggerDevice is not { IsValid: true } device) continue;
            Role? role = routine.DeviceTransition switch
            {
                DeviceAvailabilityTransition.BecomesDefault or DeviceAvailabilityTransition.StopsBeingDefault => primary(device.Playback),
                DeviceAvailabilityTransition.BecomesCommunicationsDefault or DeviceAvailabilityTransition.StopsBeingCommunicationsDefault => Role.Communications,
                _ => null,
            };
            if (role.HasValue) (rules ??= []).Add(new(routine, role.Value));
        }
        return rules == null ? null : new([.. rules], clock);
    }

    internal bool SameConfiguration(RoutineDefaultObserver? other)
    {
        if (other == null || _rules.Length != other._rules.Length) return false;
        for (int i = 0; i < _rules.Length; i++)
            if (_rules[i].Role != other._rules[i].Role || _rules[i].Routine.RuntimeTriggerKey != other._rules[i].Routine.RuntimeTriggerKey ||
                _rules[i].Routine.Name != other._rules[i].Routine.Name ||
                _rules[i].Routine.PlaySoundAfterApplying != other._rules[i].Routine.PlaySoundAfterApplying ||
                _rules[i].Fingerprint != other._rules[i].Fingerprint) return false;
        return true;
    }

    internal bool Watches(bool playback, Role role)
    {
        foreach (var rule in _rules)
            if (rule.Playback == playback && rule.Role == role) return true;
        return false;
    }

    internal AudioRoutine[] Routines => [.. _rules.Select(static rule => rule.Routine)];

    internal bool RolesChanged(Role output, Role input)
    {
        foreach (var rule in _rules)
            if (!rule.Communications && rule.Role != (rule.Playback ? output : input)) return true;
        return false;
    }

    internal void Reset()
    {
        _wakeStarted = null;
        foreach (var rule in _rules)
        {
            rule.Selected = null;
            rule.Pending = null;
            rule.WriteId = null;
        }
    }

    // Consume only writes to this exact endpoint and role. A manual change
    // to another endpoint during a switch must still trigger normally.
    internal void MarkWrite(bool playback, Role role, string id, bool pending = false)
    {
        foreach (var rule in _rules)
        {
            if (rule.Playback != playback || rule.Role != role) continue;
            rule.WriteId = id;
            rule.Completed = pending ? null : _clock.GetTimestamp();
        }
    }

    internal void FinishWrite(bool playback, Role role, string id, bool changed)
    {
        foreach (var rule in _rules)
        {
            if (rule.Playback != playback || rule.Role != role || rule.WriteId != id || rule.Completed.HasValue) continue;
            if (changed) rule.Completed = _clock.GetTimestamp();
            else rule.WriteId = null;
        }
    }

    internal Reading[] Read(Func<bool, bool, string?> readDefault, Func<bool, IReadOnlyList<CycleDevice>> devices,
        AudioRoutine? recheck = null)
    {
        var readings = new Reading[_rules.Length];
        Dictionary<(bool Playback, Role Role), string?> defaults = [];
        IReadOnlyList<CycleDevice>? output = null, input = null;
        for (int i = 0; i < _rules.Length; i++)
        {
            var rule = _rules[i];
            // Several role changes can share one occurrence. Read the routine's roles
            // here, then check membership against Pending under the runtime lock.
            if (recheck != null && !string.Equals(rule.Routine.Id, recheck.Id, StringComparison.OrdinalIgnoreCase)) continue;
            var key = (rule.Playback, rule.Role);
            if (!defaults.TryGetValue(key, out string? id))
                defaults[key] = id = readDefault(rule.Playback, rule.Communications);
            if (string.IsNullOrWhiteSpace(id)) continue;
            var device = rule.Routine.TriggerDevice!;
            bool selected = string.Equals(id, device.Id, StringComparison.OrdinalIgnoreCase);
            if (!selected && !string.IsNullOrEmpty(device.StableId))
            {
                var inventory = rule.Playback ? output ??= devices(true) : input ??= devices(false);
                var (match, ambiguous) = device.Resolve(inventory);
                if (ambiguous || match == null && inventory is AudioDeviceInventory { IsComplete: false }) continue;
                selected = string.Equals(id, match?.Id, StringComparison.OrdinalIgnoreCase);
            }
            readings[i] = new(id, selected);
        }
        return readings;
    }

    internal AudioRoutine[] Observe(Reading[] readings)
    {
        // The delayed first read must not turn a matching routine write into an
        // external change. Extend suppression only for this single observation.
        var writeWindow = TimeSpan.FromSeconds(3);
        if (_wakeStarted is long start &&
            _clock.GetElapsedTime(start) < RoutineDeviceAvailabilityCoordinator.WakeConfirmationLimit + writeWindow)
            writeWindow += RoutineDeviceAvailabilityCoordinator.WakeConfirmationLimit;
        _wakeStarted = null;
        List<AudioRoutine>? dispatch = null;
        for (int i = 0; i < _rules.Length; i++)
        {
            var rule = _rules[i];
            if (readings[i].Selected is not bool selected) continue;
            bool owned = string.Equals(readings[i].Id, rule.WriteId, StringComparison.OrdinalIgnoreCase)
                && (rule.Completed == null || _clock.GetElapsedTime(rule.Completed.Value) < writeWindow);
            if (owned || rule.Completed != null) rule.WriteId = null;
            var previous = rule.Selected;
            rule.Selected = selected;
            if (previous == selected) continue;
            rule.Pending = null;
            if (previous == null || owned || selected != rule.Expected) continue;
            if (dispatch != null)
            {
                foreach (var occurrence in dispatch)
                {
                    if (!string.Equals(occurrence.Id, rule.Routine.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    rule.Pending = occurrence;
                    break;
                }
                if (rule.Pending != null) continue;
            }
            // Give each occurrence a distinct identity. Returning to a matching
            // endpoint after a reversal must not resurrect an older delayed action.
            rule.Pending = rule.Routine.Clone();
            (dispatch ??= []).Add(rule.Pending);
        }
        return dispatch == null ? [] : [.. dispatch];
    }

    internal bool IsCurrent(AudioRoutine source, Reading[] readings)
    {
        for (int i = 0; i < _rules.Length; i++)
            if (ReferenceEquals(_rules[i].Pending, source) && readings[i].Selected == _rules[i].Expected) return true;
        return false;
    }
}
