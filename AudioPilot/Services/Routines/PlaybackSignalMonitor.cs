using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using static AudioPilot.Services.Routines.RoutineActivityMonitor;

namespace AudioPilot.Services.Routines;

internal enum SignalStage { Unavailable, Invalid, Below, Cooldown, Attack, Release, Active }

/// <summary>One monotonic gate per trigger and process. Missing measurements are not silence.</summary>
internal sealed class PlaybackSignalGate(PlaybackSignalSettings settings)
{
    private long? _candidate;
    private long? _unknown;
    private long? _lastSample;
    private long _rearm;

    internal bool Open { get; private set; }
    internal SignalStage Stage
    {
        get
        {
            if (_unknown.HasValue || !_lastSample.HasValue) return SignalStage.Unavailable;
            if (Open) return _candidate.HasValue ? SignalStage.Release : SignalStage.Active;
            if (_lastSample < _rearm) return SignalStage.Cooldown;
            return _candidate.HasValue ? SignalStage.Attack : SignalStage.Below;
        }
    }

    // Preview progress follows measured time, never the UI redraw rate.
    internal double Progress => Stage switch
    {
        SignalStage.Attack => (double)(_lastSample!.Value - _candidate!.Value) / settings.MinimumActiveMilliseconds,
        SignalStage.Active => 1,
        SignalStage.Release => 1 - (double)(_lastSample!.Value - _candidate!.Value) / settings.QuietMilliseconds,
        SignalStage.Cooldown => (double)(_rearm - _lastSample!.Value) / settings.CooldownMilliseconds,
        _ => 0,
    };

    internal bool CanForget(long now) => !Open && now >= _rearm;

    internal bool Update(float? db, long now)
    {
        if (db == null || !float.IsFinite(db.Value))
        {
            // Interrupt a pending attack. Preserve a previously observed quiet
            // interval so intermittent read failures cannot hold a duck forever.
            if (!Open) _candidate = null;
            _unknown ??= now;
            if (Open && now - _unknown.Value >= 2000) Close(now);
            return Open;
        }

        _unknown = null;
        // Neither a stalled driver nor time spent asleep counts as sustained input.
        if (!Open && _lastSample is { } last && now - last > 250) _candidate = null;
        _lastSample = now;
        bool crossing = Open ? db < settings.EffectiveReleaseThresholdDb
            : now >= _rearm && db >= settings.ThresholdDb;
        if (!crossing) _candidate = null;
        else
        {
            _candidate ??= now;
            if (now - _candidate.Value >= (Open ? settings.QuietMilliseconds : settings.MinimumActiveMilliseconds))
            {
                if (Open) Close(now);
                else
                {
                    Open = true;
                    _candidate = null;
                }
            }
        }
        return Open;
    }

    private void Close(long now)
    {
        Open = false;
        _candidate = null;
        _rearm = now + settings.CooldownMilliseconds;
    }
}

/// <summary>
/// Reuses a single output sampler across all threshold rules. Only discovery changes
/// the PID filter. The fast path evaluates cached session peaks without process or COM scans.
/// </summary>
internal sealed class PlaybackSignalMonitor : IDisposable
{
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(50);
    private sealed class Entry(Observation match)
    {
        internal Observation Match = match;
        internal PlaybackSignalGate Gate { get; } = new(match.Target.Routine.PlaybackSignal!);
        internal bool Streaming;
        internal bool Unknown;
        internal long FirstSample;
    }

    private readonly Dictionary<Key, Entry> _entries = [];
    private readonly AudioMeterSampler _sampler;
    private readonly TimeProvider _clock;
    private readonly Dictionary<int, float> _levels = [];
    private Dictionary<int, long?> _requested = [];
    private Target[]? _targets;
    private readonly HashSet<(string Trigger, string Fingerprint)> _configured = [];
    private IDisposable? _lease;
    private bool _paused;

    internal PlaybackSignalMonitor(TimeProvider clock, Action wake, Func<IAudioMeterBackend>? backend = null)
    {
        _clock = clock;
        _sampler = new(backend ?? (() => new CoreAudioMeterBackend(includeOutputSessionControls: false,
            sessionFilter: pid => Volatile.Read(ref _requested).ContainsKey(pid))),
            clock, SampleInterval, sampleReady: wake);
    }

    internal bool NeedsWatchdog => _lease != null || _entries.Values.Any(static entry => entry.Gate.Open);
    internal Task Completion => _sampler.Completion;

    // The caller owns the stream dictionary. Remove closed gates from this same
    // dictionary so the normal lifetime service continues to own every transition.
    internal void Discover(Target[] targets, Dictionary<Key, Observation> matches,
        HashSet<(string Trigger, string Fingerprint)>? unreadable, bool paused)
    {
        _paused = paused;
        long timestamp = _clock.GetTimestamp();
        long now = Milliseconds(timestamp);
        if (!ReferenceEquals(_targets, targets))
        {
            _configured.Clear();
            foreach (var target in targets)
                if (target.Routine.PlaybackSignal != null)
                    _configured.Add((target.Trigger, target.Fingerprint));
            _targets = targets;
        }
        Dictionary<int, long?> requested = [];
        bool reused = false;
        foreach (var (key, entry) in _entries)
        {
            var target = entry.Match.Target;
            if (!_configured.Contains((key.Trigger, target.Fingerprint)))
            {
                _entries.Remove(key);
                continue;
            }
            entry.Streaming = false;
            entry.Unknown = unreadable?.Contains((key.Trigger, target.Fingerprint)) == true;
            if (!matches.ContainsKey(key) && entry.Gate.CanForget(now)) _entries.Remove(key);
        }
        // A regular activity rule preserves an unreadable edge until the next scan.
        // Here the gate owns a bounded release timer instead.
        unreadable?.ExceptWith(_configured);

        foreach (var (key, match) in matches)
        {
            if (match.Target.Routine.PlaybackSignal == null) continue;
            if (!_entries.TryGetValue(key, out var entry) ||
                entry.Match.Started != null && match.Started != null && entry.Match.Started != match.Started)
            {
                entry = new(match) { FirstSample = timestamp };
                _entries[key] = entry;
            }
            entry.Match = match with { Started = match.Started ?? entry.Match.Started };
            entry.Streaming = true;
            entry.Unknown = !match.Known;
            if (!entry.Unknown && (!paused || entry.Gate.Open))
            {
                requested[key.Pid] = entry.Match.Started;
                if (_requested.GetValueOrDefault(key.Pid) is { } old && entry.Match.Started is { } current && old != current)
                    reused = true;
            }
            matches.Remove(key);
        }

        Volatile.Write(ref _requested, requested);
        // Invalidate in-flight samples from an earlier process with the same PID.
        if (requested.Count == 0 || reused)
        {
            _lease?.Dispose();
            _lease = null;
        }
        if (requested.Count == 0) return;
        if (_lease == null) _lease = _sampler.AcquireVisibility(AudioMixerMode.Output);
        else _sampler.RequestRefresh();
    }

    internal bool Update(Dictionary<Key, Observation> matches)
    {
        _sampler.TryGetLatest(AudioMixerMode.Output, out var snapshot);
        PlaybackSignalLevels.GroupByProcess(snapshot, _levels);
        long now = Milliseconds(_clock.GetTimestamp());
        long measured = snapshot == null ? now : Milliseconds(snapshot.SampleStarted);
        bool changed = false;
        foreach (var (key, entry) in _entries)
        {
            float? db = null;
            long sample = now;
            // Another open trigger on the same PID can still be metering while paused.
            // Let active gates release, but don't accumulate attack time or start a cooldown.
            if (!entry.Unknown && (!_paused || entry.Gate.Open))
            {
                if (!entry.Streaming) db = -96; // A known stream end also observes the quiet delay.
                else if (snapshot != null && snapshot.SampleStarted >= entry.FirstSample && _levels.TryGetValue(key.Pid, out var value))
                {
                    db = value;
                    sample = measured;
                }
            }
            if (entry.Gate.Update(db, sample))
            {
                // Keep an existing activation during release, but never start one on silence.
                bool known = entry.Streaming && db >= entry.Match.Target.Routine.PlaybackSignal!.EffectiveReleaseThresholdDb;
                if (!matches.TryGetValue(key, out var current) || current.Known != known)
                {
                    matches[key] = entry.Match with { Known = known };
                    changed = true;
                }
            }
            else if (matches.Remove(key)) changed = true;
        }
        return changed;
    }

    internal bool CanReopen(Key key) => !_paused && _entries.TryGetValue(key, out var entry)
        && entry.Streaming && !entry.Unknown && entry.Match.Started != null;

    // Reconciliation awaits the fade, so it retains exclusive access to the gate.
    // Sample the existing meter only. A quiet stream must still satisfy the full
    // threshold, minimum duration and cooldown before reversing the return.
    internal bool TryReopen(Key key)
    {
        if (!CanReopen(key)) return false;
        var entry = _entries[key];
        if (!_sampler.TryGetLatest(AudioMixerMode.Output, out var snapshot) || snapshot == null ||
            snapshot.SampleStarted < entry.FirstSample)
            return entry.Gate.Update(null, Milliseconds(_clock.GetTimestamp()));
        return entry.Gate.Update(PlaybackSignalLevels.PeakDb(snapshot, key.Pid), Milliseconds(snapshot.SampleStarted));
    }

    // Called by a pending activation on a different thread after its delay and audio gate.
    // Read only the published process identities and immutable meter snapshot here.
    internal bool IsAboveReleaseLevel(int pid, PlaybackSignalSettings settings, long? started = null) =>
        Volatile.Read(ref _requested).TryGetValue(pid, out var expected)
        && (expected == null || started == null || expected == started)
        && _sampler.TryGetLatest(AudioMixerMode.Output, out var snapshot)
        && PlaybackSignalLevels.PeakDb(snapshot, pid) >= settings.EffectiveReleaseThresholdDb;

    private long Milliseconds(long timestamp) => _clock.GetElapsedTime(0, timestamp).Ticks / TimeSpan.TicksPerMillisecond;

    // Per-app actions include descendants. A helper can therefore be affected
    // even when the saved targets differ. Check only at activation, following
    // the same 12-hop bound and PID reuse guard as routine app routing.
    internal static bool WouldModifySource(AudioRoutine routine, RoutineProcessSnapshot source, IRoutineProcessSnapshotProvider provider)
    {
        if (!routine.RouteToApplication && routine.AppAudioRules == null) return false;
        var options = RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId;
        if (routine.RouteToApplication && RoutineTriggerPathHelper.LooksLikePackagedAppId(routine.TargetAppPath) ||
            routine.AppAudioRules?.Exists(static rule => rule != null && RoutineTriggerPathHelper.LooksLikePackagedAppId(rule.AppPath)) == true)
            options |= RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;

        Span<int> visited = stackalloc int[RoutineApplicationRouting.MaxAncestorDepth + 1];
        for (int index = 0; index < visited.Length; index++)
        {
            if (routine.RouteToApplication && RoutineApplicationRouting.IsRoutineAppDirectMatch(routine.TargetAppPath, source)) return true;
            if (routine.AppAudioRules != null)
                foreach (var rule in routine.AppAudioRules)
                    if (rule != null && RoutineApplicationRouting.IsRoutineAppDirectMatch(rule.AppPath, source)) return true;

            visited[index] = source.ProcessId;
            if (index == visited.Length - 1 || source.ParentProcessId is not int parent || parent <= 0 ||
                visited[..(index + 1)].Contains(parent) || provider.TryCapture(parent, options) is not { IdentityUnavailable: false } ancestor ||
                ancestor.StartTimeUtcTicks > source.StartTimeUtcTicks) break;
            source = ancestor;
        }
        return false;
    }

    public void Dispose()
    {
        _lease?.Dispose();
        _sampler.Dispose();
    }
}
