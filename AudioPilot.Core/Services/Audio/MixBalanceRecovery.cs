using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Audio;

internal readonly record struct MixRestoreKey(string Device, string Session, string Member)
{
    internal static MixRestoreKey? Capture(IRoutineAppAudioSession session, string member)
    {
        if (session.DeviceId.Length == 0) return null;
        try { return session.SessionId is { Length: > 0 } id ? new(session.DeviceId, id, member) : null; }
        catch (Exception) { return null; }
    }
}

// Windows can persist a playback session's last volume across process restarts.
// Keep no COM controls, files or permanent app history. Process restarts get
// one short chance to return an inherited volume to its pre-balance value.
internal sealed class MixBalanceRecovery(TimeProvider? clock = null)
{
    private readonly record struct Missing(MixRestoreKey Key, uint Pid, long After, float Last, float Original, bool Muted);
    private readonly List<Missing> _missing = [];
    private bool _pending;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _started;
    internal bool Pending => Volatile.Read(ref _pending);
    // The Windows performance counter includes sleep. TickCount64 on .NET 11
    // pauses during sleep, which could let an old restore survive until wake.
    internal bool Expired => _clock.GetElapsedTime(_started) >= TimeSpan.FromSeconds(5);

    internal void Remember(MixRestoreKey key, uint pid, long writtenAt, float last, float original, bool muted)
    {
        if (_missing.Count == 0) _started = _clock.GetTimestamp();
        // Allow one missed monitor tick, but never restore an older parallel player.
        long after = Math.Max(writtenAt, _clock.GetUtcNow().UtcTicks - 2 * TimeSpan.TicksPerSecond);
        _missing.Add(new(key, pid, after, last, original, muted));
        Volatile.Write(ref _pending, true);
    }

    internal bool MayInclude(HashSet<uint> targets, Func<uint, long?> started)
    {
        // Avoid a full render scan for each unrelated, already-running routine target.
        if (Expired) return false;
        foreach (uint pid in targets)
        {
            if (started(pid) is not long start) continue;
            foreach (var item in _missing)
                if (pid != item.Pid && start > item.After) return true;
        }
        return false;
    }

    internal void Clear()
    {
        _missing.Clear();
        Volatile.Write(ref _pending, false);
    }

    internal void Check(IReadOnlyList<IRoutineAppAudioSession> sessions, Func<uint, long, string?> identify,
        Func<uint, bool> hasExited)
    {
        if (Expired) { Clear(); return; }
        for (int i = _missing.Count - 1; i >= 0; --i)
        {
            var item = _missing[i];
            try
            {
                IRoutineAppAudioSession? found = null;
                bool ambiguous = false;
                foreach (var candidate in sessions)
                {
                    if (candidate.DeviceId != item.Key.Device || candidate.SessionId != item.Key.Session) continue;
                    if (found != null) { ambiguous = true; break; }
                    found = candidate;
                }
                if (found == null) continue;
                // Once ambiguous, never retry even if one candidate goes away.
                if (!ambiguous && found.ProcessId is > 0 and <= int.MaxValue && found.ProcessId != item.Pid &&
                    !string.IsNullOrEmpty(found.InstanceId) && found.IsActive && hasExited(item.Pid) &&
                    string.Equals(identify(found.ProcessId, item.After), item.Key.Member, StringComparison.OrdinalIgnoreCase) &&
                    !RoutineAppSessionAudioService.IsOwned(found.InstanceId) && found.Mute == item.Muted &&
                    Math.Abs(found.Volume - item.Last) < 0.0001f && !Expired)
                {
                    found.Volume = item.Original;
                }
            }
            catch (Exception) { /* Unreadable or disconnected. Do not retry an ambiguous write. */ }
            _missing.RemoveAt(i);
        }
        if (_missing.Count == 0) Clear();
    }
}
