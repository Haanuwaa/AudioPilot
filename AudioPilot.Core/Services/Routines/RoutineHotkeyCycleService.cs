using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineCycleResult(string Code, AudioRoutine? Routine = null, RoutineExecutionResult Execution = default);

/// <summary>Advances explicit hotkey groups without queuing overlapping presses or changing individual manual runs.</summary>
internal sealed class RoutineHotkeyCycleService
{
    private readonly Lock _sync = new();
    private readonly HashSet<string> _activeGroups = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, string> _lastRoutineByGroup = [with(StringComparer.OrdinalIgnoreCase)];

    internal async Task<RoutineCycleResult> RunAsync(string group, IReadOnlyList<AudioRoutine> configured,
        Func<AudioRoutine, CancellationToken, Task<RoutineExecutionResult>> execute, CancellationToken cancellationToken,
        Func<AudioRoutine[], CancellationToken, Task<RoutineCycleResult>>? cycleAppDevices = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedGroup = group?.Trim() ?? string.Empty;
        if (normalizedGroup.Length == 0) return new("routine-cycle-no-eligible-routines");

        AudioRoutine[] members;
        int last;
        lock (_sync)
        {
            if (!_activeGroups.Add(normalizedGroup)) return new("routine-cycle-busy");
            var groups = configured.Select(static routine => routine.HotkeyCycleGroup).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string removed in _lastRoutineByGroup.Keys.Where(key => !groups.Contains(key) && !_activeGroups.Contains(key)).ToArray())
                _lastRoutineByGroup.Remove(removed);
            members = [.. configured.Where(routine => string.Equals(routine.HotkeyCycleGroup, normalizedGroup, StringComparison.OrdinalIgnoreCase))
                .OrderBy(static routine => routine.DisplayOrder).ThenBy(static routine => routine.Name, StringComparer.OrdinalIgnoreCase).Select(static routine => routine.Clone())];
            last = _lastRoutineByGroup.TryGetValue(normalizedGroup, out string? lastId)
                ? Array.FindIndex(members, routine => string.Equals(routine.Id, lastId, StringComparison.OrdinalIgnoreCase)) : -1;
        }

        try
        {
            // A route-only cycle follows the live preference, including changes made outside AudioPilot.
            // Keep the read and the one verified write inside the same group gate.
            if (cycleAppDevices != null && AppDeviceCycle.IsRouteGroup(members))
                return await cycleAppDevices(members, cancellationToken);

            for (int offset = 1; offset <= members.Length; offset++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AudioRoutine routine = members[(last + offset) % members.Length];
                if (!routine.Enabled || !routine.HasExecutionTarget) continue;
                RoutineExecutionResult result = await execute(routine, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Skipped || result.SkipCode != null) continue;
                if (result.Success)
                {
                    lock (_sync) _lastRoutineByGroup[normalizedGroup] = routine.Id;
                }
                return new(result.Success ? "routine-cycle-applied" : "routine-cycle-failed", routine, result);
            }
            return new("routine-cycle-no-eligible-routines");
        }
        finally
        {
            lock (_sync) _activeGroups.Remove(normalizedGroup);
        }
    }
}
