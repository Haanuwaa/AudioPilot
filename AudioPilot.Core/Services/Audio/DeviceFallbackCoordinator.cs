using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal enum DeviceFallbackOutcome { Switched, Skipped, Recording, Unconfirmed }

internal readonly record struct DeviceFallbackResult(bool Output, Role Role, bool Returning, DeviceFallbackOutcome Outcome);

internal sealed record FallbackRoleObservation(Role Role, string? Current, bool Owned, DeviceFallbackOutcome? LastAttempt);

internal sealed record DeviceFallbackObservation(bool Suspended, bool Settling, string? GuardReason,
    Dictionary<string, CycleDevice>? Active, CycleDevice?[]? Choices, FallbackRoleObservation[] Roles);

internal sealed record DeviceFallbackBackend(
    Func<bool, AudioDeviceInventory> Inventory,
    Func<bool, Role, string?> Current,
    Func<bool> Recording,
    Func<bool, Role, string, string, Func<bool>, bool?> Assign);

/// <summary>
/// Coalesces endpoint/default notifications into one settled observation. A role may return only
/// after our own confirmed fallback write. Windows choosing the same endpoint conveys no ownership.
/// </summary>
internal sealed class DeviceFallbackCoordinator(
    DeviceFallbackBackend backend,
    Func<Func<CancellationToken, Task>, bool> enqueue,
    Func<bool, string?> getGuardReason,
    Logger logger,
    Action<DeviceFallbackResult> report,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _time = clock ?? TimeProvider.System;
    private readonly Lock _sync = new();
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(1500);
    private Direction[] _directions = [];
    private bool _suspended;
    private bool _running;
    private long _revision;
    private long _changedAt;
    private TimeSpan _delay;

    private sealed class Assignment(Role role)
    {
        public Role Role { get; } = role;
        public string? Current, Owned, Pending, Writing;
        public bool Overridden;
        public DeviceFallbackOutcome? LastAttempt;

        public void Reset(string? current = null)
        {
            Current = current;
            Owned = Pending = Writing = null;
            Overridden = false;
        }
    }

    private sealed class Direction(bool output, CycleDevice[] order, Role[] roles, bool allowReturn, bool skipRecording)
    {
        public bool Output { get; } = output;
        public CycleDevice[] Order { get; } = order;
        public Assignment[] Assignments { get; } = [.. roles.Select(static role => new Assignment(role))];
        public bool AllowReturn { get; } = allowReturn;
        public bool SkipRecording { get; } = skipRecording;
        public Dictionary<string, CycleDevice>? Active { get; set; }
        public CycleDevice?[]? Choices { get; set; }

        public void Clear()
        {
            Active = null;
            Choices = null;
            foreach (Assignment state in Assignments)
            {
                state.Reset();
                state.LastAttempt = null;
            }
        }

        public bool Matches(Direction other) =>
            Output == other.Output && AllowReturn == other.AllowReturn && SkipRecording == other.SkipRecording
            && Assignments.Select(static a => a.Role).SequenceEqual(other.Assignments.Select(static a => a.Role))
            && Order.Length == other.Order.Length
            && Order.Zip(other.Order).All(static pair =>
                Same(pair.First.Id, pair.Second.Id) && pair.First.StableId == pair.Second.StableId);
    }

    private static bool Same(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    internal void Configure(DeviceSwitchingSettings settings)
    {
        List<Direction> next = [];
        if (settings.Fallback.Output) Add(true, settings.Output.CycleDevices, settings.Output.SwitchRoles);
        if (settings.Fallback.Input) Add(false, settings.Input.CycleDevices, settings.Input.SwitchRoles);
        lock (_sync)
        {
            // Editing one list must not revoke a confirmed fallback on the other.
            int retained = 0;
            for (int i = 0; i < next.Count; i++)
            {
                foreach (Direction existing in _directions)
                {
                    if (!existing.Matches(next[i])) continue;
                    next[i] = existing;
                    retained++;
                    break;
                }
            }
            if (retained == next.Count && retained == _directions.Length) return;
            _directions = [.. next];
            Schedule(immediate: retained == 0 || !_running);
        }

        void Add(bool output, List<CycleDevice> order, List<string> roles)
        {
            if (order.Count == 0) return;
            Role[] selected = AudioRoleConfiguration.GetFallbackRoles(roles, settings.Fallback.IncludeCommunications);
            if (selected.Length == 0) return;
            next.Add(new(output, [.. order.Select(static d => new CycleDevice { Id = d.Id, StableId = d.StableId })],
                selected, settings.Fallback.ReturnOnReconnect, settings.Fallback.SkipWhileRecording));
        }
    }

    // The index and exact/stable matches are replaced, never mutated. Reuse the monitor's
    // actual choices so a diagnostic query cannot introduce display-name matches.
    // A pending default notification can invalidate both the observed device and its ownership.
    internal DeviceFallbackObservation CaptureStatus(bool output)
    {
        string? guard = getGuardReason(output);
        lock (_sync)
        {
            Direction? direction = _directions.FirstOrDefault(d => d.Output == output);
            return new(_suspended, _running, guard, direction?.Active, direction?.Choices,
                direction == null ? [] : [.. direction.Assignments.Select(static state =>
                    new FallbackRoleObservation(state.Role, state.Current,
                        state.Owned != null && Same(state.Owned, state.Current), state.LastAttempt))]);
        }
    }

    internal void SetSuspended(bool suspended)
    {
        lock (_sync)
        {
            _suspended = suspended;
            foreach (Direction direction in _directions) direction.Clear();
            Schedule();
        }
    }

    internal void DevicesChanged()
    {
        lock (_sync)
        {
            if (_directions.Length > 0 && !_suspended) Schedule();
        }
    }

    internal void ExplicitSwitch(bool output, IReadOnlyList<Role>? roles)
    {
        lock (_sync)
        {
            foreach (Direction direction in _directions)
            {
                if (direction.Output != output || _suspended) continue;
                foreach (Assignment state in direction.Assignments)
                    if (roles == null || roles.Contains(state.Role)) state.Reset();
                Schedule();
            }
        }
    }

    internal void DefaultChanged(DataFlow flow, Role role, string? deviceId)
    {
        if (flow is not (DataFlow.Render or DataFlow.Capture)) return;
        lock (_sync)
        {
            foreach (Direction direction in _directions)
            {
                if (_suspended || direction.Output != (flow == DataFlow.Render)) continue;
                foreach (Assignment state in direction.Assignments)
                {
                    if (state.Role != role) continue;
                    if (!string.IsNullOrEmpty(deviceId))
                    {
                        if (Same(state.Writing, deviceId)) return;
                        if (state.Pending == null && Same(state.Current, deviceId)) return;
                        // A second destination during the settling interval can be a manual override.
                        if (state.Pending != null && !Same(state.Pending, deviceId)) state.Overridden = true;
                        state.Pending = deviceId;
                    }
                    state.Owned = null;
                    Schedule();
                    return;
                }
            }
        }
    }

    // Called under _sync. No timer, device polling or worker remains active at rest.
    private void Schedule(bool immediate = false)
    {
        _revision++;
        _changedAt = _time.GetTimestamp();
        _delay = immediate ? TimeSpan.Zero : Settle;
        if (_running || _suspended || _directions.Length == 0) return;
        _running = true;
        if (!enqueue(RunAsync)) _running = false;
    }

    private async Task RunAsync(CancellationToken token)
    {
        long revision = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                Direction[] directions;
                TimeSpan delay;
                lock (_sync)
                {
                    if (_suspended || _directions.Length == 0 || revision == _revision) return;
                    delay = _delay - _time.GetElapsedTime(_changedAt);
                    directions = _directions;
                    if (delay <= TimeSpan.Zero) revision = _revision;
                }

                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, _time, token).ConfigureAwait(false);
                    continue;
                }

                await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                {
                    foreach (Direction direction in directions)
                    {
                        if (token.IsCancellationRequested) return;
                        try { Observe(direction, revision, token); }
                        catch (Exception ex)
                        {
                            lock (_sync) direction.Clear();
                            ComThreadingHelper.ResetWorkerDeviceEnumeratorIfComFailure(ex);
                            logger.Warning("DeviceFallback", () => $"observation-failed | output={direction.Output} error={ex.GetType().Name}");
                        }
                    }
                }, token).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sync)
            {
                _running = false;
                if (!token.IsCancellationRequested && revision != _revision && !_suspended && _directions.Length != 0)
                    Schedule();
            }
        }
    }

    private void Observe(Direction direction, long revision, CancellationToken token)
    {
        bool output = direction.Output;
        AudioDeviceInventory inventory = backend.Inventory(output);
        if (!inventory.IsComplete)
        {
            lock (_sync) direction.Clear();
            logger.Debug("DeviceFallback", "skipped | incomplete inventory");
            return;
        }

        var index = PersistedAudioDeviceResolver.IndexAvailableDevices(inventory);
        // Only exact or unique stable IDs are eligible for unattended changes. Never match by name.
        CycleDevice?[] choices = PersistedAudioDeviceResolver.MatchConfiguredDevices(direction.Order, index, exactOnly: false);
        string? best = choices.FirstOrDefault(static d => d != null)?.Id;
        bool? recording = null;
        foreach (Assignment state in direction.Assignments)
        {
            string? current = backend.Current(output, state.Role);
            bool returning;
            lock (_sync)
            {
                if (revision != _revision || token.IsCancellationRequested) return;
                bool lost = state.Current != null && direction.Active?.ContainsKey(state.Current) == true && !index.ContainsKey(state.Current);
                returning = direction.AllowReturn && state.Owned != null && Same(state.Owned, current)
                    && best != null && direction.Active?.ContainsKey(best) == false;
                bool eligible = !state.Overridden && (state.Pending == null || Same(current, state.Pending))
                    && current != null && index.ContainsKey(current) && best != null && !Same(best, current) && (lost || returning);
                bool retain = !state.Overridden && Same(state.Owned, current);
                state.Reset(current);
                if (retain) state.Owned = current;
                if (!eligible) continue;
                state.Writing = best;
            }

            bool StillCurrent()
            {
                if (token.IsCancellationRequested || getGuardReason(output) != null) return false;
                lock (_sync) return revision == _revision && Same(best, state.Writing);
            }

            DeviceFallbackOutcome outcome = DeviceFallbackOutcome.Unconfirmed;
            try
            {
                if (!StillCurrent()) outcome = DeviceFallbackOutcome.Skipped;
                else if (direction.SkipRecording && (recording ??= backend.Recording())) outcome = DeviceFallbackOutcome.Recording;
                else outcome = backend.Assign(output, state.Role, current!, best!, StillCurrent) switch
                {
                    true => DeviceFallbackOutcome.Switched,
                    false => DeviceFallbackOutcome.Unconfirmed,
                    null => DeviceFallbackOutcome.Skipped,
                };
            }
            finally
            {
                lock (_sync)
                {
                    if (outcome == DeviceFallbackOutcome.Switched && Same(state.Writing, best) && state.Pending == null)
                        state.Current = state.Owned = best;
                    if (!_suspended) state.LastAttempt = outcome;
                    state.Writing = null;
                }
                report(new(output, state.Role, returning, outcome));
                logger.Info("DeviceFallback", () => $"output={output} role={state.Role} return={returning} outcome={outcome}");
            }
        }
        lock (_sync)
        {
            if (revision == _revision)
            {
                direction.Active = index;
                direction.Choices = choices;
            }
        }
    }
}
