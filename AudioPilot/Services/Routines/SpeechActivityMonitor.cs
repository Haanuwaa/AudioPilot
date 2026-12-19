using AudioPilot.Models;
using AudioPilot.Services.Speech;
using static AudioPilot.Services.Routines.RoutineActivityMonitor;

namespace AudioPilot.Services.Routines;

/// <summary>Holds leases only while an approved trigger has a matching source.
/// PID zero inside _entries denotes the microphone. The lifetime owns one logical
/// activation per speech trigger, even when the active speaker changes.</summary>
internal sealed class SpeechActivityMonitor(Action wake,
    Func<string?, SpeechSettings, int, long?, Action?, ISpeechLease?>? subscribe = null,
    IRoutineProcessSnapshotProvider? processes = null) : IDisposable
{
    private sealed record Entry(Observation Match, ISpeechLease Lease);
    private readonly Func<string?, SpeechSettings, int, long?, Action?, ISpeechLease?> _subscribe =
        subscribe ?? SpeechAnalysis.Subscribe;
    private readonly Lock _sync = new();
    private readonly Dictionary<Key, Entry> _entries = [];
    private readonly Dictionary<Key, Observation> _open = [];
    internal bool Monitoring => _entries.Count > 0;

    // Keep the full configured list for permission status and microphone leases.
    // An unapproved speech trigger must not request playback or process discovery.
    internal static Target[] StreamTargets(Target[] configured, bool paused) =>
        [.. configured.Where(target => target.Routine.Speech is not { } speech ||
            !paused && speech.Source != SpeechSource.Microphone &&
            SpeechAnalysis.IsAuthorized(target.Routine.TriggerAppPath, speech))];

    internal void Discover(Target[] targets, Dictionary<Key, Observation> matches,
        HashSet<(string Trigger, string Fingerprint)>? unreadable, bool paused,
        IReadOnlySet<string>? capturing = null)
    {
        // A conversation may already be ducking on microphone activity when a
        // voice process starts under the target launcher. There is no second
        // activation to recheck in that case, so release the entire trigger.
        HashSet<string>? blocked = null;
        if (!paused && processes != null)
        {
            foreach (var (key, match) in matches)
            {
                if (key.Pid <= 0 || !match.Known || match.Target.Routine.Speech is not { } settings ||
                    settings.RequireAppCapture && capturing?.Contains(key.Trigger) != true) continue;
                if (processes.TryCapture(key.Pid) is not { IdentityUnavailable: false } source ||
                    source.StartTimeUtcTicks != match.Started ||
                    PlaybackSignalMonitor.WouldModifySource(match.Target.Routine, source, processes))
                    (blocked ??= []).Add(key.Trigger);
            }
        }
        lock (_sync)
        {
            SpeechNotice notices = SpeechNotice.None;
            foreach (var target in targets)
            {
                if (target.Routine.Speech is not { } speech) continue;
                notices |= SpeechAnalysis.GetNotice(target.Routine.TriggerAppPath, speech);
                unreadable?.Remove((target.Trigger, target.Fingerprint));
                // Loss of recording or an unreadable capture endpoint must drop
                // both sources, even during the microphone's quiet delay.
                if (speech.RequireAppCapture && capturing?.Contains(target.Trigger) != true)
                {
                    (blocked ??= []).Add(target.Trigger);
                    continue;
                }
                if (speech.Source != SpeechSource.Application)
                    matches[new(target.Trigger, 0)] = new(target, null, true);
            }

            SpeechAnalysis.SetRoutineNotices(notices);
            foreach (var (key, entry) in _entries)
            {
                if (!paused && blocked?.Contains(key.Trigger) != true && entry.Lease.Current &&
                    matches.TryGetValue(key, out var match) && match.Known &&
                    match.Started == entry.Match.Started && entry.Match.Target.Fingerprint == match.Target.Fingerprint) continue;
                entry.Lease.Dispose();
                _entries.Remove(key);
            }

            foreach (var (key, match) in matches)
            {
                var routine = match.Target.Routine;
                if (routine.Speech is not { } speech) continue;
                matches.Remove(key);
                if (paused || !match.Known || blocked?.Contains(key.Trigger) == true || _entries.ContainsKey(key)) continue;
                if (_subscribe(routine.TriggerAppPath, speech, key.Pid, match.Started, wake) is { } lease)
                    _entries.Add(key, new(match, lease));
            }
        }
    }

    internal bool Update(Dictionary<Key, Observation> matches)
    {
        _open.Clear();
        foreach (var (key, entry) in _entries)
            if (entry.Lease.State == true) _open.TryAdd(new(key.Trigger, 0), entry.Match with { Started = null });

        // Reconcile a handoff from mic to app (or between two helper processes)
        // in one observation so the return fade cannot start in the middle of a call.
        bool changed = false;
        foreach (var (key, match) in matches)
            if (match.Target.Routine.Speech != null && !_open.ContainsKey(key)) changed |= matches.Remove(key);
        foreach (var pair in _open) changed |= matches.TryAdd(pair.Key, pair.Value);
        return changed;
    }

    internal int[] PlaybackSources(string trigger, bool openOnly)
    {
        lock (_sync)
            return [.. _entries.Where(pair => pair.Key.Trigger == trigger && pair.Key.Pid > 0 &&
                (!openOnly || pair.Value.Lease.State == true)).Select(pair => pair.Key.Pid)];
    }

    internal bool HasSource(Target target, bool speaking)
    {
        lock (_sync)
        {
            foreach (var (key, entry) in _entries)
                if (key.Trigger == target.Trigger && entry.Match.Target.Fingerprint == target.Fingerprint &&
                    entry.Lease.Current && (!speaking || entry.Lease.State == true)) return true;
            return false;
        }
    }

    internal bool ReleaseRestricted()
    {
        lock (_sync)
        {
            bool released = false;
            foreach (var (key, entry) in _entries)
            {
                if (entry.Match.Target.Routine.Speech?.RequireAppCapture != true) continue;
                entry.Lease.Dispose();
                released |= _entries.Remove(key);
            }
            return released;
        }
    }

    internal bool IsOpen(AudioRoutine routine, int pid, long? started)
    {
        lock (_sync)
            return _entries.TryGetValue(new(routine.RuntimeTriggerKey, pid), out var entry) &&
                entry.Match.Started == started && entry.Lease.State == true &&
                entry.Match.Target.Fingerprint == Coordinators.AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var entry in _entries.Values) entry.Lease.Dispose();
            _entries.Clear();
            SpeechAnalysis.SetRoutineNotices(SpeechNotice.None);
        }
    }
}
