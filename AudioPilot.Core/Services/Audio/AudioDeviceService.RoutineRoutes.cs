using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

public partial class AudioDeviceService
{
    private readonly RoutineRouteOwnership _routineRoutes = new();

    internal RoutineAppAudioApplicationResult ApplyRoutineAppRoute(RoutineProcessSnapshot process, bool playback, string target, bool restore)
    {
        using var app = System.Diagnostics.Process.GetProcessById(process.ProcessId);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (app.SessionId != self.SessionId) return new(false);
        uint pid = checked((uint)process.ProcessId);
        bool Current() => !_disposed && process.StartTimeUtcTicks is > 0
            && ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(pid, out long ticks, out _) && ticks == process.StartTimeUtcTicks;

        bool Write(string? deviceId)
        {
            var flow = playback ? DataFlow.Render : DataFlow.Capture;
            if (deviceId != null)
            {
                using var device = playback ? TryGetPlaybackDeviceById(deviceId) : TryGetCaptureDeviceById(deviceId);
                if (device?.State != DeviceState.Active || device.DataFlow != flow) return false;
            }
            if (!Current()) return false;
            var write = _processAudioRouter.WriteProcessPreference(pid, flow, ApplicationPreferenceRoles, deviceId);
            if (write.MayHaveWritten)
            {
                _sessionService.InvalidateRecentMixerSnapshotState();
                NotifyApplicationRoutingChanged(flow);
            }
            return write.Result != ProcessAudioRoutingResult.Failed && write.MayHaveWritten;
        }

        return ComThreadingHelper.RunOnCoreAudioThread(() => _routineRoutes.Apply(pid, playback, target, restore,
            Current, () => ReadApplicationPreference(pid, playback), Write));
    }
}

/// <summary>Tracks only active temporary app preferences. Never reconstruct a mixed set of roles from a single ID.</summary>
internal sealed class RoutineRouteOwnership
{
    private readonly Lock _sync = new();
    private readonly Dictionary<(uint Pid, bool Playback), Change> _owners = [];

    internal void Forget(uint pid, bool playback)
    {
        lock (_sync) _owners.Remove((pid, playback));
    }

    internal void Clear()
    {
        lock (_sync) _owners.Clear();
    }

    internal RoutineAppAudioApplicationResult Apply(uint pid, bool playback, string target, bool restore,
        Func<bool> current, Func<ApplicationDevicePreference> read, Func<string?, bool> write)
    {
        lock (_sync)
        {
            if (!current()) return new(false);
            var before = read();
            // Only an unavailable pre-write baseline can wait for the first session.
            // After any write attempt the preference may already have changed.
            if (!before.Available) return new(false, DeferredNoAudio: before.AwaitingAudio);
            if (before.Mixed) return new(false);
            var key = (pid, playback);
            bool changed = !Same(before.DeviceId, target);
            // Carry the original baseline forward when a newer temporary rule takes over.
            // A permanent write, including one to the same device, ends temporary ownership.
            if (_owners.TryGetValue(key, out var previous) && (!previous.Current() || !Same(previous.Applied, before.DeviceId)))
            {
                _owners.Remove(key);
                previous = null;
            }
            bool accepted = !changed || write(target);
            // A failed write can still persist a preference. Keep restoration
            // ownership only when all roles on the same process confirm our target.
            if (changed && (!current() || read() is not { Available: true, Mixed: false } after
                || !Same(after.DeviceId, target))) return new(false);

            _owners.Remove(key);
            Change? change = null;
            // Even an unchanged preference may be held by an older primary route.
            if (restore)
            {
                change = new Change(this, key, previous == null ? before.DeviceId : previous.Baseline, target, current, read, write)
                {
                    Previous = previous,
                };
                _owners.Add(key, change);
            }
            return new(accepted, Applied: true, Changed: changed, Change: change);
        }
    }

    // The primary routing mode normally clears its preference on release. If an
    // app rule took over, retire that baseline without clearing the newer route.
    internal bool ReleasePrimary(uint pid, bool playback, string expected, ApplicationDevicePreference actual, Func<bool> reset)
    {
        lock (_sync)
        {
            if (!actual.Available || actual.Mixed || string.IsNullOrWhiteSpace(expected)) return false;
            if (_owners.TryGetValue((pid, playback), out var head) && head.Current())
            {
                if (!Same(actual.DeviceId, head.Applied))
                    _owners.Remove((pid, playback));
                else if (Same(head.Baseline, expected))
                    for (var rule = head; rule != null; rule = rule.Previous) rule.Baseline = null;
                return true;
            }
            return !Same(actual.DeviceId, expected) || reset();
        }
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private sealed class Change(RoutineRouteOwnership owner, (uint Pid, bool Playback) key, string? baseline,
        string applied, Func<bool> current, Func<ApplicationDevicePreference> read, Func<string?, bool> write) : IRoutineRouteChange
    {
        internal string? Baseline { get; set; } = baseline;
        internal string Applied { get; } = applied;
        internal Func<bool> Current { get; } = current;

        internal Change? Previous { get; set; }

        // Only the newest live rule can write. Unlink older rules immediately so
        // ending a long-running rule never resurrects a shorter, expired one.
        private bool Release()
        {
            if (!owner._owners.TryGetValue(key, out var head)) return false;
            if (head == this) return owner._owners.Remove(key);
            for (var newer = head; newer != null; newer = newer.Previous)
            {
                if (newer.Previous != this) continue;
                newer.Previous = Previous;
                break;
            }
            return false;
        }

        public RoutineRouteBaseline? DetachForRestart()
        {
            lock (owner._sync)
            {
                bool owned = Release();
                Previous = null;
                return owned && !Same(Baseline, Applied) && !Current() ? new(Applied, Baseline) : null;
            }
        }

        public void Inherit(RoutineRouteBaseline prior)
        {
            lock (owner._sync)
            {
                // Windows kept the temporary device. A different pre-write
                // preference or a competing owner must keep its own baseline.
                if (Previous == null && Same(Baseline, prior.Applied) && Same(Applied, prior.Applied)
                    && owner._owners.GetValueOrDefault(key) == this)
                    Baseline = prior.Original;
            }
        }

        public void Dispose()
        {
            lock (owner._sync)
            {
                Release();
                Previous = null;
            }
        }

        public void Restore(RoutineRestoreReport? report = null) => ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            lock (owner._sync)
            {
                if (!Release())
                {
                    if (report != null) report.Superseded++;
                }
                else if (!Current() || read() is not { Available: true, Mixed: false } preference)
                {
                    if (report != null) report.Unavailable++;
                }
                else if (!Same(preference.DeviceId, Applied))
                {
                    if (report != null) report.Superseded++;
                }
                else
                {
                    string? target = Previous == null ? Baseline : Previous.Applied;
                    bool changed = !Same(target, Applied);
                    bool accepted = !changed || write(target);
                    if (changed && (!Current() || read() is not { Available: true, Mixed: false } after
                        || !Same(after.DeviceId, target)))
                    {
                        if (report != null) report.Failed++;
                        return true;
                    }
                    if (Previous != null) owner._owners[key] = Previous;
                    if (!accepted && report != null) report.Failed++;
                }
            }
            return true;
        });
    }
}
