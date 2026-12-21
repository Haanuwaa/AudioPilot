using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators;

/// <summary>Detects endpoint availability transitions from completed audio snapshots without polling or treating startup as a connection.</summary>
internal sealed class RoutineDeviceAvailabilityCoordinator(Logger logger, TimeProvider? timeProvider = null)
{
    internal static readonly TimeSpan WakeConfirmationLimit = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private long? _wakeStarted;
    private bool _confirmationPending;
    private volatile bool _hasInventoryFilters;
    internal bool HasInventoryFilters => _hasInventoryFilters;
    private readonly Lock _sync = new();
    private readonly record struct Inventory(HashSet<string>? Outputs, HashSet<string>? Inputs)
    {
        internal bool Matches(Inventory previous, DeviceAvailabilityTransition transition) =>
            (transition != DeviceAvailabilityTransition.Disconnected && HasNewDevices(previous)) ||
            (transition != DeviceAvailabilityTransition.Connected && previous.HasNewDevices(this));

        private bool HasNewDevices(Inventory previous) => Added(previous.Outputs, Outputs) || Added(previous.Inputs, Inputs);

        private static bool Added(HashSet<string>? before, HashSet<string>? after) =>
            before != null && after != null && !after.IsSubsetOf(before);
    }

    private readonly record struct State(string Configuration, bool Available = false,
        Inventory Devices = default, Inventory BeforeChange = default);
    private readonly Dictionary<string, State> _states = [with(StringComparer.OrdinalIgnoreCase)];

    private readonly Dictionary<string, string> _configured = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, AudioRoutine> _pending = [with(StringComparer.OrdinalIgnoreCase)];
    // Each matching trigger points to the event that owns the shared routine delay.
    private readonly Dictionary<string, AudioRoutine> _dispatchedDelayed = [with(StringComparer.OrdinalIgnoreCase)];
    private long _configurationVersion;
    private long _observationVersion;
    private long _outputObservation;
    private long _inputObservation;

    internal bool IsCurrentConfiguration(AudioRoutine trigger)
    {
        lock (_sync)
            return _configured.TryGetValue(trigger.RuntimeTriggerKey, out string? expected) && expected == Configuration(trigger);
    }

    internal bool IsPending(AudioRoutine trigger)
    {
        lock (_sync)
        {
            if (_pending.TryGetValue(trigger.RuntimeTriggerKey, out var current) && ReferenceEquals(current, trigger)) return true;
            // Another matching OR trigger can keep the delay alive after the first one reverses.
            foreach (var owner in _dispatchedDelayed.Values)
                if (ReferenceEquals(owner, trigger)) return true;
            return false;
        }
    }

    internal bool TryBeginDelayed(IReadOnlyList<AudioRoutine> group)
    {
        if (group.Count == 0) return false;
        AudioRoutine first = group[0];
        lock (_sync)
        {
            if (!_pending.TryGetValue(first.RuntimeTriggerKey, out var pending) || !ReferenceEquals(first, pending))
                return false;
            var owner = _dispatchedDelayed.Values.FirstOrDefault(active =>
                string.Equals(active.Id, first.Id, StringComparison.OrdinalIgnoreCase));

            foreach (AudioRoutine trigger in group)
            {
                string key = trigger.RuntimeTriggerKey;
                if (_pending.TryGetValue(key, out var current) && ReferenceEquals(current, trigger))
                    _dispatchedDelayed[key] = owner ?? first;
            }
            return owner == null;
        }
    }

    internal void ClearPending()
    {
        lock (_sync)
        {
            _pending.Clear();
            _dispatchedDelayed.Clear();
        }
    }

    private static string Configuration(AudioRoutine trigger) => AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(trigger);

    internal void Complete(AudioRoutine trigger)
    {
        lock (_sync)
        {
            if (_pending.TryGetValue(trigger.RuntimeTriggerKey, out var current) && ReferenceEquals(current, trigger))
                _pending.Remove(trigger.RuntimeTriggerKey);
            // Include triggers that joined after the original work was queued, but
            // never clear a replacement event for the same device.
            foreach (var (key, owner) in _dispatchedDelayed)
            {
                if (!ReferenceEquals(owner, trigger)) continue;
                _pending.Remove(key);
                _dispatchedDelayed.Remove(key);
            }
        }
    }

    // A second suspend can cancel an outstanding confirmation. Carry that real signal
    // into the next refresh even if the driver never sends another notification.
    internal bool BeginWake()
    {
        lock (_sync)
        {
            _wakeStarted = _states.Count == 0 ? null : _clock.GetTimestamp();
            return _confirmationPending;
        }
    }

    // Preserve the last confirmed inventory when Windows is still restoring a watched
    // device. A newer hotplug cancels the wait and checks again against the same deadline.
    internal async ValueTask<IReadOnlyList<AudioRoutine>> ObserveChangesAsync(IReadOnlyList<AudioRoutine> configured,
        Func<bool, IReadOnlyList<CycleDevice>> getActiveDevices, CancellationToken token)
    {
        // A timer can complete just before the monotonic deadline. Honor any
        // remaining delay instead of dropping the last check in that case.
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var matches = ObserveCore(configured, getActiveDevices, true, out var retryAfter);
            if (retryAfter <= TimeSpan.Zero) return matches;
            await Task.Delay(retryAfter, _clock, token);
        }
    }

    internal IReadOnlyList<AudioRoutine> Observe(IEnumerable<AudioRoutine> configured, Func<bool, IReadOnlyList<CycleDevice>> getActiveDevices, bool evaluateTransitions) =>
        ObserveCore(configured, getActiveDevices, evaluateTransitions, out _);

    private IReadOnlyList<AudioRoutine> ObserveCore(IEnumerable<AudioRoutine> configured,
        Func<bool, IReadOnlyList<CycleDevice>> getActiveDevices, bool evaluateTransitions, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        AudioRoutine[] triggers = [.. configured.Where(static routine => routine.Enabled && routine.HasExecutionTarget)
            .SelectMany(static routine => routine.ExpandAutomaticTriggers(static trigger =>
                trigger is { Kind: RoutineTriggerKind.DeviceChange, DeviceChange.IsUnfiltered: false } ||
                trigger.Kind == RoutineTriggerKind.DeviceAvailability &&
                trigger.DeviceTransition is DeviceAvailabilityTransition.Connected or DeviceAvailabilityTransition.Disconnected or DeviceAvailabilityTransition.Both))];
        long configurationVersion;
        long observationVersion;
        lock (_sync)
        {
            if (!evaluateTransitions)
            {
                _configurationVersion++;
                _hasInventoryFilters = triggers.Any(static t => t.RuntimeTrigger.DeviceChange != null);
                _configured.Clear();
                foreach (AudioRoutine trigger in triggers) _configured[trigger.RuntimeTriggerKey] = Configuration(trigger);
                foreach (string old in _states.Keys.Where(key => !_configured.ContainsKey(key)).ToArray()) { _states.Remove(old); _pending.Remove(old); _dispatchedDelayed.Remove(old); }
                foreach (string key in _pending.Keys.Where(key => !_configured.TryGetValue(key, out var current) || current != Configuration(_pending[key])).ToArray()) { _pending.Remove(key); _dispatchedDelayed.Remove(key); }
            }
            if (triggers.Length == 0)
            {
                if (!evaluateTransitions)
                {
                    _wakeStarted = null;
                    _confirmationPending = false;
                }
                return [];
            }
            configurationVersion = _configurationVersion;
            observationVersion = ++_observationVersion;
        }

        IReadOnlyList<CycleDevice>? output = Read(true);
        IReadOnlyList<CycleDevice>? input = Read(false);
        var outputIds = CaptureIds(true, output);
        var inputIds = CaptureIds(false, input);
        lock (_sync)
        {
            if (_configurationVersion != configurationVersion) return [];
            bool outputCurrent = output != null && observationVersion > _outputObservation;
            bool inputCurrent = input != null && observationVersion > _inputObservation;
            if (evaluateTransitions && _wakeStarted is long wake)
            {
                TimeSpan remaining = WakeConfirmationLimit - _clock.GetElapsedTime(wake);
                if (remaining > TimeSpan.Zero && WaitingForDevice())
                {
                    _confirmationPending = true;
                    retryAfter = TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
                    return [];
                }
                _confirmationPending = false;
                _wakeStarted = null;
            }
            if (outputCurrent) _outputObservation = observationVersion;
            if (inputCurrent) _inputObservation = observationVersion;
            var observedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioRoutine trigger in triggers)
            {
                string key = trigger.RuntimeTriggerKey;
                string configuration = Configuration(trigger);
                if (!_configured.TryGetValue(key, out string? currentConfiguration) || currentConfiguration != configuration) continue;
                bool existing = _states.TryGetValue(key, out var previous) && previous.Configuration == configuration;
                if (!evaluateTransitions && existing) continue;
                if (trigger.RuntimeTrigger.DeviceChange is { } filter)
                {
                    // Each complete direction establishes its own baseline. A failed scan
                    // must neither invent removals nor erase the last confirmed inventory.
                    if (!existing) previous = new(configuration);
                    var outputs = outputCurrent && filter.Includes(true) ? outputIds : null;
                    var inputs = inputCurrent && filter.Includes(false) ? inputIds : null;
                    if (outputs == null && inputs == null) continue;
                    var devices = new Inventory(outputs ?? previous.Devices.Outputs, inputs ?? previous.Devices.Inputs);
                    observedKeys.Add(key);
                    // Detect each new event against the last scan. Only use the older
                    // baseline to decide whether a pending one-way change was reversed.
                    bool changed = evaluateTransitions && existing && devices.Matches(previous.Devices, filter.Transition);
                    bool oneWay = filter.Transition != DeviceAvailabilityTransition.Both;
                    bool stillMatches = oneWay && _pending.ContainsKey(key) && devices.Matches(previous.BeforeChange, filter.Transition);
                    if (changed)
                    {
                        _dispatchedDelayed.Remove(key);
                        _pending[key] = trigger;
                    }
                    else if (oneWay && !stillMatches && _pending.Remove(key))
                    {
                        _dispatchedDelayed.Remove(key);
                    }
                    _states[key] = new(configuration, Devices: devices,
                        BeforeChange: stillMatches ? previous.BeforeChange : changed && oneWay ? previous.Devices : default);
                    continue;
                }
                var device = trigger.TriggerDevice!;
                if (device.Playback ? !outputCurrent : !inputCurrent) continue;
                bool? observed = device.GetAvailability((device.Playback ? output : input)!);
                if (!observed.HasValue) continue;
                observedKeys.Add(key);
                bool available = observed.Value;
                if (!existing || previous.Available != available) { _pending.Remove(key); _dispatchedDelayed.Remove(key); }
                _states[key] = new(configuration, available);
                if (!evaluateTransitions || !existing || previous.Available == available) continue;
                bool matches = trigger.DeviceTransition == DeviceAvailabilityTransition.Both ||
                    (available ? trigger.DeviceTransition == DeviceAvailabilityTransition.Connected : trigger.DeviceTransition == DeviceAvailabilityTransition.Disconnected);
                if (!matches) continue;
                logger.Info("RoutineDeviceAvailability", () => $"routine-device-transition | routineId={LogPrivacy.Id(trigger.Id)} trigger={LogPrivacy.Id(trigger.RuntimeTriggerKey)} available={available} device={LogPrivacy.Id(device.Id)}");
                _pending[key] = trigger;
                _dispatchedDelayed.Remove(key);
            }
            return evaluateTransitions ? [.. _pending.Values.Where(trigger => observedKeys.Contains(trigger.RuntimeTriggerKey))] : [];

            bool WaitingForDevice()
            {
                foreach (var trigger in triggers)
                {
                    if (!_states.TryGetValue(trigger.RuntimeTriggerKey, out var before)) continue;
                    if (trigger.RuntimeTrigger.DeviceChange is { } filter)
                    {
                        if (filter.Includes(true) && before.Devices.Outputs is { } outputs &&
                            (!outputCurrent || outputIds == null || !outputs.IsSubsetOf(outputIds))) return true;
                        if (filter.Includes(false) && before.Devices.Inputs is { } inputs &&
                            (!inputCurrent || inputIds == null || !inputs.IsSubsetOf(inputIds))) return true;
                    }
                    else if (before.Available && trigger.TriggerDevice is { } device)
                    {
                        var devices = device.Playback ? output : input;
                        if (devices == null || device.GetAvailability(devices) != true) return true;
                    }
                }
                return false;
            }
        }

        HashSet<string>? CaptureIds(bool playback, IReadOnlyList<CycleDevice>? devices)
        {
            if (devices == null || devices is AudioDeviceInventory { IsComplete: false } ||
                !triggers.Any(t => t.RuntimeTrigger.DeviceChange?.Includes(playback) == true)) return null;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in devices)
            {
                if (string.IsNullOrWhiteSpace(device.Id)) return null;
                ids.Add(device.Id);
            }
            return ids;
        }

        IReadOnlyList<CycleDevice>? Read(bool playback)
        {
            if (!triggers.Any(t => t.TriggerDevice?.Playback == playback || t.RuntimeTrigger.DeviceChange?.Includes(playback) == true)) return null;
            try { return AudioDeviceInventory.Capture(getActiveDevices(playback)); }
            catch (Exception ex)
            {
                logger.Warning("RoutineDeviceAvailability", $"routine-device-snapshot-failed | direction={(playback ? "output" : "input")}", nameof(Observe), ex);
                return null;
            }
        }
    }
}
