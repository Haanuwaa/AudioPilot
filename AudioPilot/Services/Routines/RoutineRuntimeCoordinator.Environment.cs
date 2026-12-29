using System.Threading.Channels;
using AudioPilot.Models;
using Microsoft.Win32;

namespace AudioPilot.Services.Routines;

internal sealed partial class RoutineRuntimeCoordinator
{
    private RoutineActivityMonitor.Target[] _deviceTargets = [];
    private RoutineActivityMonitor.Target[] _rangeTargets = [];
    private ChannelWriter<bool>? _rangeSignal;
    private volatile RoutineRangeObserver? _ranges;
    private AudioRoutine[] _powerRoutines = [];
    private readonly Lock _powerTransition = new();
    private bool _powerSubscribed;
    private RoutinePowerSource? _lastSupply;

    internal static RoutineActivityMonitor.ScanResult ObserveDevices(
        RoutineActivityMonitor.Target[] targets, RoutineStateReader reader,
        Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches,
        RoutineActivityMonitor.ScanResult scan)
    {
        // One logical source per endpoint rule, regardless of how many streams
        // are open. An unreliable read cannot begin an activation or end one.
        var unreadable = scan.Unreadable;
        var removed = scan.Removed;
        foreach (var target in targets)
        {
            if (target.Routine.RuntimeTrigger.Activity is not { } activity) continue;
            bool? present = reader.IsDeviceActive(activity, missingIsInactive: true, out bool missing);
            if (present == true) matches[new(target.Trigger, 0)] = new(target, null, true);
            else if (present == null) (unreadable ??= []).Add((target.Trigger, target.Fingerprint));
            else if (missing && target.ReleaseMilliseconds > 0) (removed ??= []).Add(target.Trigger);
        }
        return unreadable == scan.Unreadable && removed == scan.Removed
            ? scan : scan with { Unreadable = unreadable, Removed = removed };
    }

    internal async Task<bool> RecheckEnvironmentAsync(AudioRoutine routine, string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stopping || AutomaticPaused) return false;
        if (source == "obs-studio")
            return ReadObs().IsActive(routine.RuntimeTrigger.Obs) ?? throw new RoutineActivityMonitor.RecheckUnavailableException();
        if (source == "schedule-range")
        {
            RoutineActivityMonitor.Target[] targets;
            lock (Sync) targets = _rangeTargets;
            return _ranges?.IsCurrent(routine, targets, _timeProvider.GetUtcNow().UtcDateTime) == true;
        }
        if (source == "device-activity")
        {
            if (_audio == null || routine.RuntimeTrigger.Activity is not { } activity) return false;
            var active = await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => new RoutineStateReader(_audio).IsDeviceActive(activity, missingIsInactive: true), token);
            return active ?? throw new RoutineActivityMonitor.RecheckUnavailableException();
        }
        return RoutineStateReader.GetPowerSource() == (source == "power-battery" ? RoutinePowerSource.Battery : RoutinePowerSource.PluggedIn);
    }

    internal void RequestScheduleCheck()
    {
        if (!_stopping && !AutomaticPaused && _scheduleTriggerCoordinator.IsValueCreated)
            _scheduleTriggerCoordinator.Value.RequestCheck();
    }

    private void ReconcileAfterRecovery()
    {
        RequestScheduleCheck();
        SignalRanges();
        SignalDeviceActivity();
        QueueDefaultCheck();
        QueuePowerCheck();
    }

    private void EnsureEnvironmentMonitoring()
    {
        lock (Sync)
        {
            if (_stopping || !MonitoringEnabled) return;
            if (_rangeTargets.Length != 0 && _rangeSignal == null)
            {
                var signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true });
                Volatile.Write(ref _rangeSignal, signals.Writer);
                if (!QueueMonitor(token => MonitorRangesAsync(signals.Reader, token), "routine-schedule-ranges"))
                    Volatile.Write(ref _rangeSignal, null);
            }
        }
        // Subscribe outside Sync. Windows may deliver a notification immediately.
        lock (_powerTransition)
        {
            bool needed;
            lock (Sync) needed = !_stopping && MonitoringEnabled && _powerRoutines.Length != 0;
            if (!needed) { StopPowerMonitoring(); return; }
            if (_powerSubscribed) return;
            try
            {
                lock (Sync) _lastSupply = RoutineStateReader.GetPowerSource();
                Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _powerSubscribed = true;
                QueuePowerCheck();
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutinePower", $"subscribe-failed | error={ex.GetType().Name}");
            }
        }
    }

    private void StopPowerMonitoring()
    {
        lock (_powerTransition)
        {
            if (!_powerSubscribed) return;
            _powerSubscribed = false;
            try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; }
            catch (Exception ex)
            {
                _logger.Warning("RoutinePower", $"unsubscribe-failed | error={ex.GetType().Name}");
            }
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange) QueuePowerCheck();
    }

    private void QueuePowerCheck()
    {
        lock (Sync)
        {
            if (_stopping || _powerRoutines.Length == 0) return;
            QueueDebounced(RoutineRuntimeWork.PowerSource, 450, token =>
            {
                AudioRoutine[] targets;
                long generation;
                var current = RoutineStateReader.GetPowerSource();
                lock (Sync)
                {
                    token.ThrowIfCancellationRequested();
                    if (_stopping) return Task.CompletedTask;
                    generation = AutomationGeneration;
                    targets = PowerTransitions(_powerRoutines, _lastSupply, current, AutomaticPaused);
                    // A transient unknown status does not erase the last confirmed source.
                    if (current.HasValue) _lastSupply = current;
                }
                foreach (var routine in targets)
                {
                    if (_stopping || AutomaticPaused || generation != AutomationGeneration) break;
                    _callbacks.ExecuteScheduled(routine, current == RoutinePowerSource.Battery ? "power-battery" : "power-plugged-in");
                }
                return Task.CompletedTask;
            }, "routine-power-source");
        }
    }

    internal static AudioRoutine[] PowerTransitions(AudioRoutine[] routines, RoutinePowerSource? previous, RoutinePowerSource? current, bool paused)
    {
        if (paused || previous is null or RoutinePowerSource.Any || current is null or RoutinePowerSource.Any || previous == current) return [];
        return [.. routines.Where(r => r.Enabled && r.TriggerKind == RoutineTriggerKind.PowerSource &&
            (r.RuntimeTrigger.PowerSource == RoutinePowerSource.Any || r.RuntimeTrigger.PowerSource == current))
            .DistinctBy(static r => r.Id, StringComparer.OrdinalIgnoreCase)];
    }

    private void SignalRanges() => Volatile.Read(ref _rangeSignal)?.TryWrite(true);

    // Reuse the schedule coordinator's minute boundary and the same cancellable
    // activation tracker used by stream triggers. No timer per range or routine.
    private async Task MonitorRangesAsync(ChannelReader<bool> signals, CancellationToken token)
    {
        using var monitor = new RoutineActivityMonitor(_callbacks.ExecuteFocused, _callbacks.DeactivateFocused,
            Lifetime.IsApplicationTriggerActive,
            ex => _logger.Warning("RoutineSchedule", $"range-operation-failed | error={ex.GetType().Name}"));
        var ranges = _ranges = new RoutineRangeObserver();
        bool OwnsRange(AudioRoutine routine, int pid) =>
            monitor.IsPending(routine, pid) || Lifetime.IsApplicationTriggerActive(routine, pid);
        try
        {
            do
            {
                RoutineActivityMonitor.Target[] targets;
                lock (Sync)
                {
                    if (_stopping || !MonitoringEnabled) return;
                    targets = _rangeTargets;
                }
                var matches = ranges.Observe(targets, _timeProvider.GetUtcNow().UtcDateTime, OwnsRange);
                await monitor.ReconcileAsync(matches, AutomaticPaused, AutomationGeneration, token);
                if (targets.Length == 0) return;
            }
            while (await signals.ReadAsync(token));
        }
        finally
        {
            await monitor.StopAsync();
            _ranges = null;
            lock (Sync) Volatile.Write(ref _rangeSignal, null);
            if (!token.IsCancellationRequested) EnsureEnvironmentMonitoring();
        }
    }
}

internal sealed class RoutineRangeObserver
{
    private readonly record struct Range(RoutineActivityMonitor.Target Target, DateTime Start, DateTime End, DateTime LatestStart);
    private RoutineActivityMonitor.Target[]? _previousTargets;
    private volatile Dictionary<string, Range> _previous = [with(StringComparer.OrdinalIgnoreCase)];

    // The activation delay can cross a minute boundary before the scheduler wakes.
    // Accept a touching interval, never an unrelated later occurrence after sleep.
    internal bool IsCurrent(AudioRoutine routine, RoutineActivityMonitor.Target[] targets, DateTime now)
    {
        if (!_previous.TryGetValue(routine.Id, out var range) || range.Target.Trigger != routine.RuntimeTriggerKey || now < range.Start)
            return false;
        foreach (var target in targets)
            if (string.Equals(target.Routine.Id, routine.Id, StringComparison.OrdinalIgnoreCase) &&
                RoutineScheduleCalculator.TryGetActiveRange(target.Routine.RuntimeTrigger, now, out var start, out _) &&
                start <= range.End) return true;
        return false;
    }

    internal Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> Observe(
        RoutineActivityMonitor.Target[] targets, DateTime now, Func<AudioRoutine, int, bool> active)
    {
        // Most minute ticks keep the same active set. Size for active routines only.
        Dictionary<string, Range> current = [with(Math.Min(_previous.Count, targets.Length), StringComparer.OrdinalIgnoreCase)];
        foreach (var target in targets)
        {
            if (!RoutineScheduleCalculator.TryGetActiveRange(target.Routine.RuntimeTrigger, now, out var start, out var end)) continue;
            string id = target.Routine.Id;
            if (current.TryGetValue(id, out Range other))
            {
                current[id] = new(start > other.LatestStart ? target : other.Target,
                    start < other.Start ? start : other.Start, end > other.End ? end : other.End,
                    start > other.LatestStart ? start : other.LatestStart);
            }
            else current.Add(id, new(target, start, end, start));
        }

        // Preserve the owner across adjacent/overlapping ranges. A different day's
        // occurrence after sleep must end the old activation and check conditions anew.
        Dictionary<RoutineActivityMonitor.Key, RoutineActivityMonitor.Observation> matches = [with(current.Count)];
        foreach (var (id, range) in current)
        {
            var owner = range;
            if (_previous.TryGetValue(id, out var previous) && previous.End >= range.Start && previous.Start <= now &&
                (ReferenceEquals(_previousTargets, targets) || IsStillConfigured(targets, previous.Target)) &&
                (range.LatestStart <= previous.LatestStart || active(previous.Target.Routine, 0)))
            {
                // Keep a skipped attempt until a genuinely new range starts. The end of
                // a nested interval must not replay an older one that already ran.
                owner = range with
                {
                    Start = previous.Start,
                    Target = previous.Target,
                    LatestStart = range.LatestStart > previous.LatestStart ? range.LatestStart : previous.LatestStart,
                };
                current[id] = owner;
            }
            matches[new(owner.Target.Trigger, 0)] = new(owner.Target, owner.Start.Ticks, true);
        }
        _previousTargets = targets;
        _previous = current;
        return matches;
    }

    private static bool IsStillConfigured(RoutineActivityMonitor.Target[] targets, RoutineActivityMonitor.Target previous)
    {
        foreach (var target in targets)
            if (target.Trigger == previous.Trigger && target.Fingerprint == previous.Fingerprint) return true;
        return false;
    }
}
