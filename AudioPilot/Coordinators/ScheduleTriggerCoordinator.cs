using System.Collections.ObjectModel;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal readonly record struct ScheduledRoutineReminder(AudioRoutine Routine, DateTime OccurrenceUtc);

    internal sealed class ScheduleTriggerCoordinator(
        ObservableCollection<AudioRoutine> routines,
        Action<AudioRoutine, string> executeRoutine,
        Logger logger,
        Func<DateTime>? nowProvider = null,
        Func<IReadOnlyList<AudioRoutine>>? routineSnapshotProvider = null,
        Action<IReadOnlyList<ScheduledRoutineReminder>>? notifyUpcomingRoutines = null,
        TimeSpan? snapshotRetryDelay = null,
        Action? reconcileRanges = null) : IDisposable
    {
        private Timer? _timer;
        private readonly Lock _lock = new();
        private readonly Dictionary<string, List<DateTime>> _executions = [];
        private readonly Dictionary<string, List<DateTime>> _reminders = [];
        private long _generation;
        private DateTime? _lastCheckUtc;
        private bool _includeWindowStart;
        private bool _checking;
        private bool _checkRequested;
        private int _snapshotRetries;
        private bool _disposed;
        private readonly Func<DateTime> _nowProvider = nowProvider ?? (() => DateTime.UtcNow);
        private readonly Func<IReadOnlyList<AudioRoutine>> _routineSnapshotProvider = routineSnapshotProvider ?? (() => [.. routines]);

        public void Start()
        {
            DateTime nowUtc;
            long generation;

            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                if (_timer != null)
                {
                    return;
                }

                nowUtc = RoutineScheduleCalculator.NormalizeToUtc(_nowProvider());
                _lastCheckUtc = RoutineScheduleCalculator.TruncateToMinute(nowUtc);
                _includeWindowStart = true;
                _snapshotRetries = 0;
                generation = ++_generation;

                TimeSpan initialDelay = _lastCheckUtc.Value.AddMinutes(1) - nowUtc;

                _timer = new Timer(
                    CheckScheduledRoutines,
                    generation,
                    initialDelay,
                    TimeSpan.FromMinutes(1));

                logger.Info("ScheduleTriggerCoordinator", () => "Scheduler started");
                if (_checking)
                {
                    // The previous generation is still dispatching. Its finally block
                    // will check the new schedule as soon as that callback returns.
                    _checkRequested = true;
                    return;
                }
            }

            CheckScheduledRoutines(generation);
        }

        public void Stop()
        {
            lock (_lock)
            {
                if (_timer != null)
                {
                    _generation++;
                    _timer.Dispose();
                    _timer = null;
                    _checkRequested = false;
                    logger.Info("ScheduleTriggerCoordinator", () => "Scheduler stopped");
                }
            }
        }

        internal void DiscardPastOccurrences()
        {
            lock (_lock)
            {
                if (_disposed || _timer == null) return;
                DateTime now = RoutineScheduleCalculator.NormalizeToUtc(_nowProvider());
                _lastCheckUtc = now;
                _includeWindowStart = false;
                _timer.Dispose();
                _timer = new Timer(CheckScheduledRoutines, ++_generation,
                    RoutineScheduleCalculator.TruncateToMinute(now).AddMinutes(1) - now, TimeSpan.FromMinutes(1));
            }
        }

        // Keep the last acknowledged UTC instant for catch-up. An in-flight tick would
        // overwrite a timer change, so give it one follow-up instead of racing it.
        internal void RequestCheck()
        {
            lock (_lock)
            {
                if (_disposed || _timer == null) return;
                if (_checking) _checkRequested = true;
                else _timer.Change(TimeSpan.Zero, TimeSpan.FromMinutes(1));
            }
        }

        private void CheckScheduledRoutines(object? state)
        {
            DateTime nowUtc;
            DateTime windowStartUtc;
            long generation;
            bool includeWindowStart;

            lock (_lock)
            {
                generation = state is long callbackGeneration ? callbackGeneration : _generation;
                if (_disposed || _timer == null || generation != _generation || _checking)
                {
                    return;
                }

                nowUtc = RoutineScheduleCalculator.NormalizeToUtc(_nowProvider());
                windowStartUtc = _lastCheckUtc ?? RoutineScheduleCalculator.TruncateToMinute(nowUtc);
                includeWindowStart = _includeWindowStart;
                _checking = true;
            }

            try
            {
                // Ranges reflect current membership, even after a clock change or a missed tick.
                // They never replay a point-in-time occurrence from the catch-up window.
                reconcileRanges?.Invoke();
                IReadOnlyList<AudioRoutine>? snapshot = GetRoutineSnapshot();
                if (snapshot == null)
                {
                    lock (_lock)
                        if (IsRunning(generation) && _snapshotRetries++ < 3)
                            _timer!.Change(snapshotRetryDelay ?? TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1));
                    return;
                }
                CheckScheduledRoutinesCore(snapshot, windowStartUtc, nowUtc, includeWindowStart, generation);
                lock (_lock)
                {
                    if (!IsRunning(generation)) return;
                    _lastCheckUtc = nowUtc;
                    _includeWindowStart = false;
                    _snapshotRetries = 0;
                    _timer!.Change(RoutineScheduleCalculator.TruncateToMinute(nowUtc).AddMinutes(1) - nowUtc, TimeSpan.FromMinutes(1));
                }
            }
            finally
            {
                lock (_lock)
                {
                    _checking = false;
                    if (_checkRequested)
                    {
                        _checkRequested = false;
                        _timer?.Change(TimeSpan.Zero, TimeSpan.FromMinutes(1));
                    }
                }
            }
        }

        // A clock correction can put an acknowledged occurrence in the future.
        // Match exact UTC instants so it cannot suppress intervening runs. Keep
        // the preceding instant across a forward jump and retain displaced future
        // instants only until crossed. Normal monotonic operation keeps two entries.
        private static void Acknowledge(Dictionary<string, List<DateTime>> history, string key, DateTime occurrence)
        {
            if (!history.TryGetValue(key, out var times))
            {
                history[key] = [occurrence];
                return;
            }
            int index = times.BinarySearch(occurrence);
            if (index >= 0) return;
            int earlier = ~index;
            if (earlier > 1) times.RemoveRange(0, earlier - 1);
            times.Insert(Math.Min(1, earlier), occurrence);
        }

        private void CheckScheduledRoutinesCore(IReadOnlyList<AudioRoutine> routinesCopy, DateTime windowStartUtc, DateTime nowUtc, bool includeWindowStart, long generation)
        {
            if (!IsRunning(generation))
            {
                return;
            }

            var routinesToExecute = new List<(AudioRoutine Routine, DateTime OccurrenceUtc)>();
            var reminders = new List<ScheduledRoutineReminder>();
            HashSet<string> currentIds = routinesCopy.Select(static routine => routine.RuntimeTriggerKey).ToHashSet(StringComparer.Ordinal);
            lock (_lock)
            {
                if (_disposed || _timer == null || generation != _generation)
                {
                    return;
                }
                foreach (string id in _reminders.Keys.Where(id => !currentIds.Contains(id)).ToArray())
                {
                    _reminders.Remove(id);
                }
                foreach (string id in _executions.Keys.Where(id => !currentIds.Contains(id)).ToArray())
                {
                    _executions.Remove(id);
                }
            }

            foreach (AudioRoutine routine in routinesCopy)
            {
                if (!routine.Enabled || routine.TriggerKind != RoutineTriggerKind.Scheduled)
                {
                    continue;
                }

                // A saved zone can become unavailable between validation and the timer tick.
                if (!RoutineScheduleCalculator.TryResolveRoutineTimeZone(routine.ScheduleTimeZoneId, out var routineTimeZone))
                    continue;
                if (notifyUpcomingRoutines != null && TryGetReminderOccurrence(routine, nowUtc, out DateTime upcomingUtc, routineTimeZone))
                {
                    lock (_lock)
                    {
                        if (_disposed || _timer == null || generation != _generation)
                        {
                            return;
                        }

                        bool alreadyExecuted = _executions.TryGetValue(routine.RuntimeTriggerKey, out var executed) && executed.Contains(upcomingUtc);
                        bool alreadyReminded = _reminders.TryGetValue(routine.RuntimeTriggerKey, out var reminded) && reminded.Contains(upcomingUtc);
                        // The snapshot may repeat a trigger. Queue one reminder per key.
                        if (!alreadyExecuted && !alreadyReminded && currentIds.Remove(routine.RuntimeTriggerKey))
                        {
                            reminders.Add(new ScheduledRoutineReminder(routine, upcomingUtc));
                        }
                    }
                }
                if (routine.RuntimeTrigger.EndTime.HasValue) continue;
                if (!RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(
                        routine,
                        routineTimeZone,
                        windowStartUtc,
                        nowUtc,
                        includeWindowStart,
                        out DateTime occurrenceUtc))
                {
                    continue;
                }

                lock (_lock)
                {
                    if (_disposed || _timer == null || generation != _generation)
                    {
                        return;
                    }

                    if (_executions.TryGetValue(routine.RuntimeTriggerKey, out var previous) && previous.Contains(occurrenceUtc))
                    {
                        continue;
                    }
                }

                routinesToExecute.Add((routine, occurrenceUtc));
            }

            foreach (var group in routinesToExecute.GroupBy(static execution => (execution.Routine.Id, execution.OccurrenceUtc)))
            {
                AudioRoutine routine = group.First().Routine;
                if (!IsRunning(generation)) return;
                try
                {
                    logger.Info("ScheduleTriggerCoordinator", () => $"scheduled-routine-trigger | routineName={LogPrivacy.Label(routine.Name)}");
                    executeRoutine(routine, "Scheduled trigger");
                    // Only one check runs at a time. A callback may restart the
                    // scheduler, so acknowledge only the group it actually received.
                    lock (_lock)
                    {
                        foreach (var (trigger, occurrence) in group)
                            Acknowledge(_executions, trigger.RuntimeTriggerKey, occurrence);
                    }
                }
                catch (Exception ex)
                {
                    logger.Error("ScheduleTriggerCoordinator", () => $"scheduled-routine-trigger-failed | routineName={LogPrivacy.Label(routine.Name)} reason={ex.GetType().Name}", exception: ex);
                }
            }

            if (reminders.Count > 0)
            {
                lock (_lock)
                {
                    if (!IsRunning(generation)) return;
                    foreach (var reminder in reminders)
                        Acknowledge(_reminders, reminder.Routine.RuntimeTriggerKey, reminder.OccurrenceUtc);
                }
                try
                {
                    notifyUpcomingRoutines!(reminders);
                }
                catch (Exception ex)
                {
                    logger.Warning("ScheduleTriggerCoordinator", "scheduled-routine-reminder-failed", nameof(CheckScheduledRoutinesCore), ex);
                }
            }
        }

        private bool IsRunning(long generation)
        {
            lock (_lock)
            {
                return !_disposed && _timer != null && generation == _generation;
            }
        }

        /// <summary>Finds an opted-in future occurrence using the same time-zone and daylight-saving rules as execution.</summary>
        internal static bool TryGetReminderOccurrence(AudioRoutine routine, DateTime nowUtc, out DateTime occurrenceUtc,
            TimeZoneInfo? resolvedZone = null)
        {
            occurrenceUtc = default;
            DateTime normalizedUtc = RoutineScheduleCalculator.NormalizeToUtc(nowUtc);
            return routine.Enabled && routine.HasScheduledTrigger && routine.NotifyBeforeScheduledRun && routine.HasExecutionTarget
                && (resolvedZone != null || RoutineScheduleCalculator.TryResolveRoutineTimeZone(routine.ScheduleTimeZoneId, out resolvedZone))
                && RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(
                    routine, resolvedZone, normalizedUtc, normalizedUtc.AddMinutes(1),
                    includeWindowStart: false, out occurrenceUtc);
        }

        /// <summary>Rechecks queued reminders against saved settings so edits and dispatcher delays cannot produce stale notices.</summary>
        internal static IReadOnlyList<AudioRoutine> GetCurrentReminders(
            IReadOnlyList<ScheduledRoutineReminder> reminders, IReadOnlyList<AudioRoutine> currentRoutines, DateTime nowUtc)
        {
            var expectedOccurrences = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            foreach (ScheduledRoutineReminder reminder in reminders)
            {
                expectedOccurrences[reminder.Routine.RuntimeTriggerKey] = reminder.OccurrenceUtc;
            }

            return [.. currentRoutines.SelectMany(static routine => routine.ExpandAutomaticTriggers(static trigger => trigger.Kind == RoutineTriggerKind.Scheduled)).Where(routine => expectedOccurrences.TryGetValue(routine.RuntimeTriggerKey, out DateTime expectedUtc)
                && TryGetReminderOccurrence(routine, nowUtc, out DateTime occurrenceUtc)
                && occurrenceUtc == expectedUtc)];
        }

        private IReadOnlyList<AudioRoutine>? GetRoutineSnapshot()
        {
            try
            {
                // Retain disabled schedules in the history keys so re-enabling cannot replay an occurrence.
                return [.. _routineSnapshotProvider().SelectMany(static routine => routine.ExpandAutomaticTriggers(static trigger => trigger.Kind == RoutineTriggerKind.Scheduled))];
            }
            catch (Exception ex)
            {
                logger.Warning(
                    "ScheduleTriggerCoordinator",
                    () => $"scheduled-routine-snapshot-failed | reason={ex.GetType().Name}",
                    nameof(GetRoutineSnapshot),
                    ex);
                return null;
            }
        }

        internal void CheckScheduledRoutinesForTests()
        {
            CheckScheduledRoutines(null);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                Stop();
                _executions.Clear();
                _reminders.Clear();
                _lastCheckUtc = null;
            }
        }
    }
}
