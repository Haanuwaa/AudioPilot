using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators;

/// <summary>Detects endpoint availability transitions from completed audio snapshots without polling or treating startup as a connection.</summary>
internal sealed class RoutineDeviceAvailabilityCoordinator(Logger logger)
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, (string Configuration, bool Available)> _states = [with(StringComparer.OrdinalIgnoreCase)];

    private readonly Dictionary<string, string> _configured = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, AudioRoutine> _pending = [with(StringComparer.OrdinalIgnoreCase)];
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
            return _pending.TryGetValue(trigger.RuntimeTriggerKey, out var current)
                && Configuration(current) == Configuration(trigger);
    }

    internal bool TryBeginDelayed(IReadOnlyList<AudioRoutine> group)
    {
        if (group.Count == 0) return false;
        string routineId = group[0].Id;
        lock (_sync)
        {
            bool alreadyDispatchedForRoutine = _dispatchedDelayed.Values.Any(active =>
                string.Equals(active.Id, routineId, StringComparison.OrdinalIgnoreCase) &&
                _pending.TryGetValue(active.RuntimeTriggerKey, out var pendingCurrent) &&
                ReferenceEquals(pendingCurrent, active));

            bool claimedAny = false;
            foreach (AudioRoutine trigger in group)
            {
                if (!_pending.TryGetValue(trigger.RuntimeTriggerKey, out var current) || !ReferenceEquals(current, trigger))
                {
                    continue;
                }

                if (_dispatchedDelayed.TryGetValue(trigger.RuntimeTriggerKey, out var active) && ReferenceEquals(active, trigger))
                {
                    continue;
                }

                _dispatchedDelayed[trigger.RuntimeTriggerKey] = trigger;
                claimedAny = true;
            }

            return !alreadyDispatchedForRoutine && claimedAny;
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

    private static string Configuration(AudioRoutine trigger) => RoutineTrigger.Capture(trigger).ConfigurationKey + "\u001e" + AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(trigger);

    internal void Complete(AudioRoutine trigger)
    {
        lock (_sync)
        {
            if (_pending.TryGetValue(trigger.RuntimeTriggerKey, out var current) && ReferenceEquals(current, trigger))
                _pending.Remove(trigger.RuntimeTriggerKey);
            if (_dispatchedDelayed.TryGetValue(trigger.RuntimeTriggerKey, out var dispatched) && ReferenceEquals(dispatched, trigger))
                _dispatchedDelayed.Remove(trigger.RuntimeTriggerKey);
        }
    }

    internal void CompleteRoutine(string routineId)
    {
        if (string.IsNullOrWhiteSpace(routineId)) return;
        lock (_sync)
        {
            foreach (string key in _pending.Where(entry => string.Equals(entry.Value.Id, routineId, StringComparison.OrdinalIgnoreCase)).Select(static entry => entry.Key).ToArray())
                _pending.Remove(key);
            foreach (string key in _dispatchedDelayed.Where(entry => string.Equals(entry.Value.Id, routineId, StringComparison.OrdinalIgnoreCase)).Select(static entry => entry.Key).ToArray())
                _dispatchedDelayed.Remove(key);
        }
    }

    internal IReadOnlyList<AudioRoutine> Observe(IEnumerable<AudioRoutine> configured, Func<bool, IReadOnlyList<CycleDevice>> getActiveDevices, bool evaluateTransitions)
    {
        AudioRoutine[] triggers = [.. configured.Where(static routine => routine.Enabled && routine.HasExecutionTarget).SelectMany(static routine => routine.ExpandAutomaticTriggers(static trigger => trigger.Kind == RoutineTriggerKind.DeviceAvailability))
            .Where(static trigger => trigger.Enabled && trigger.HasExecutionTarget && trigger.TriggerKind == RoutineTriggerKind.DeviceAvailability && trigger.TriggerDevice is { IsValid: true } && Enum.IsDefined(trigger.DeviceTransition))];
        long configurationVersion;
        long observationVersion;
        lock (_sync)
        {
            if (!evaluateTransitions)
            {
                _configurationVersion++;
                _configured.Clear();
                foreach (AudioRoutine trigger in triggers) _configured[trigger.RuntimeTriggerKey] = Configuration(trigger);
                foreach (string old in _states.Keys.Where(key => !_configured.ContainsKey(key)).ToArray()) { _states.Remove(old); _pending.Remove(old); _dispatchedDelayed.Remove(old); }
                foreach (string key in _pending.Keys.Where(key => !_configured.TryGetValue(key, out var current) || current != Configuration(_pending[key])).ToArray()) { _pending.Remove(key); _dispatchedDelayed.Remove(key); }
            }
            if (triggers.Length == 0) return [];
            configurationVersion = _configurationVersion;
            observationVersion = ++_observationVersion;
        }

        IReadOnlyList<CycleDevice>? output = Read(true);
        IReadOnlyList<CycleDevice>? input = Read(false);
        lock (_sync)
        {
            if (_configurationVersion != configurationVersion) return [];
            bool outputCurrent = output != null && observationVersion > _outputObservation;
            bool inputCurrent = input != null && observationVersion > _inputObservation;
            if (outputCurrent) _outputObservation = observationVersion;
            if (inputCurrent) _inputObservation = observationVersion;
            var observedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioRoutine trigger in triggers)
            {
                var device = trigger.TriggerDevice!;
                if (device.Playback ? !outputCurrent : !inputCurrent) continue;
                string configuration = Configuration(trigger);
                if (!_configured.TryGetValue(trigger.RuntimeTriggerKey, out string? currentConfiguration) || currentConfiguration != configuration) continue;
                bool? observed = device.GetAvailability((device.Playback ? output : input)!);
                if (!observed.HasValue) continue;
                observedKeys.Add(trigger.RuntimeTriggerKey);
                bool available = observed.Value;
                bool existing = _states.TryGetValue(trigger.RuntimeTriggerKey, out var previous) && previous.Configuration == configuration;
                if (!evaluateTransitions && existing) continue;
                if (!existing || previous.Available != available) { _pending.Remove(trigger.RuntimeTriggerKey); _dispatchedDelayed.Remove(trigger.RuntimeTriggerKey); }
                _states[trigger.RuntimeTriggerKey] = (configuration, available);
                if (!evaluateTransitions || !existing || previous.Available == available) continue;
                bool matches = trigger.DeviceTransition == DeviceAvailabilityTransition.Both ||
                    (available ? trigger.DeviceTransition == DeviceAvailabilityTransition.Connected : trigger.DeviceTransition == DeviceAvailabilityTransition.Disconnected);
                if (!matches) continue;
                logger.Info("RoutineDeviceAvailability", () => $"routine-device-transition | routineId={LogPrivacy.Id(trigger.Id)} trigger={LogPrivacy.Id(trigger.RuntimeTriggerKey)} available={available} device={LogPrivacy.Id(device.Id)}");
                _pending[trigger.RuntimeTriggerKey] = trigger;
                _dispatchedDelayed.Remove(trigger.RuntimeTriggerKey);
            }
            return evaluateTransitions ? [.. _pending.Values.Where(trigger => observedKeys.Contains(trigger.RuntimeTriggerKey))] : [];
        }

        IReadOnlyList<CycleDevice>? Read(bool playback)
        {
            if (!triggers.Any(trigger => trigger.TriggerDevice!.Playback == playback)) return null;
            try { return AudioDeviceInventory.Capture(getActiveDevices(playback)); }
            catch (Exception ex)
            {
                logger.Warning("RoutineDeviceAvailability", $"routine-device-snapshot-failed | direction={(playback ? "output" : "input")}", nameof(Observe), ex);
                return null;
            }
        }
    }
}
