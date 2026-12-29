using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Audio;

public partial class AudioDeviceService
{
    private readonly MixBalanceEngine _balance = new();
    private volatile bool _mixStopping;
    internal Lock MixLock { get; } = new();
    internal int MixOffset => _balance.Offset;
    internal bool NeedsMixCheck => MixOffset != 0 || _balance.Recovery.Pending;

    internal Task StopMixBalanceAsync()
    {
        // The first adjustment can be writing levels before Offset is published.
        // Close admission, then check under the same lock or queue behind the writer.
        _mixStopping = true;
        if (MixLock.TryEnter())
        {
            try { if (!NeedsMixCheck) return Task.CompletedTask; }
            finally { MixLock.Exit(); }
        }
        // MixLock serializes the final restore with writers even if the audio queue
        // rejects admission and cleanup has to run on a separate MTA thread.
        return ComThreadingHelper.RunCleanupOnCoreAudioOrThreadPoolAsync(() =>
        {
            lock (MixLock)
                if (NeedsMixCheck) ApplyMixBalance([], [], 0, false);
        });
    }

    internal Task<string> ApplyMixBalanceAsync(HashSet<string> left, HashSet<string> right, int value,
        bool relative, CancellationToken token) => ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
        {
            lock (MixLock)
            {
                token.ThrowIfCancellationRequested();
                if (_mixStopping && (relative || value != 0)) return "busy";
                try { return ApplyMixBalance(left, right, value, relative); }
                catch (Exception ex)
                {
                    _logger.Warning("MixBalance", $"enumeration-failed | hresult=0x{ex.HResult:X8}");
                    return "failed";
                }
            }
        }, token);

    // A routine must capture the original levels, never a temporary attenuation.
    internal void YieldMixBalance(HashSet<uint> targets)
    {
        if (NeedsMixCheck && _balance.ShouldYield(targets, ProcessEnumerationHelper.HasExited, ProcessEnumerationHelper.TryGetStartTimeUtcTicks))
            ApplyMixBalance([], [], 0, false);
    }

    private string ApplyMixBalance(HashSet<string> left, HashSet<string> right, int value, bool relative)
    {
        if (_balance.Recovery.Pending) CheckReturn();
        if (MixOffset == 0 && value == 0) return "applied";
        bool wasActive = MixOffset != 0;
        var sessions = RoutineAppSessionAudioService.EnumerateMatchingRenderSessions(this, _balance.Processes, _logger, out bool complete,
            includeDeviceId: !wasActive);
        string result;
        try
        {
            if (!complete && _balance.NeedsCenterRetry(sessions, value, relative))
            {
                // Center releases ownership, so give a missing, lowered session one
                // more chance. Restore consumes each instance ID at most once.
                try { sessions.AddRange(RoutineAppSessionAudioService.EnumerateMatchingRenderSessions(this, _balance.Processes, _logger)); }
                catch (Exception) { /* Already logged. Restore the verified first scan. */ }
            }
            result = _balance.Apply(sessions, left, right, value, relative, static pid => Identify(pid, 0), complete);
        }
        finally { Release(sessions); }
        if (wasActive && _balance.Recovery.Pending) CheckReturn();
        return result;

        static string? Identify(uint pid, long after)
        {
            var identity = SpecificAppTarget.ReadIdentity((int)pid);
            return identity.Started > after ? SpecificAppTarget.MemberIdentity(identity, identity.Started.Value) : null;
        }

        void CheckReturn()
        {
            if (_balance.Recovery.Expired) { _balance.Recovery.Clear(); return; }
            // A restarted player may have a new PID. Only this short recovery path
            // needs a second, complete scan after losing an attenuated instance.
            List<IRoutineAppAudioSession> candidates;
            bool scanComplete;
            try { candidates = RoutineAppSessionAudioService.EnumerateMatchingRenderSessions(this, null, _logger, out scanComplete, includeDeviceId: true); }
            catch (Exception) { return; } // Already logged. Never block a routine on best-effort recovery.
            try { if (scanComplete) _balance.Recovery.Check(candidates, Identify, ProcessEnumerationHelper.HasExited); }
            finally { Release(candidates); }
        }

        void Release(List<IRoutineAppAudioSession> items)
        {
            foreach (var session in items)
            {
                try { session.Dispose(); }
                catch (Exception ex) { _logger.Warning("MixBalance", $"session-dispose | hresult=0x{ex.HResult:X8}"); }
            }
        }
    }
}

// Only the original instances participate in balance. A verified replacement
// can qualify for restoration, never for further attenuation.
internal sealed class MixBalanceEngine
{
    private sealed class Level(uint pid, bool left, float original, MixRestoreKey? key)
    {
        internal readonly uint Pid = pid;
        internal readonly bool Left = left;
        internal readonly float Original = original;
        internal float Last = original;
        internal MixRestoreKey? Key = key;
        internal long WrittenAt;
        internal bool Muted;
    }

    internal MixBalanceRecovery Recovery { get; } = new();
    private readonly Dictionary<string, Level> _levels = [with(StringComparer.OrdinalIgnoreCase)];
    private HashSet<string>? _left, _right;
    private volatile int _offset;
    internal int Offset => _offset;
    internal HashSet<uint>? Processes { get; private set; }

    internal bool NeedsCenterRetry(List<IRoutineAppAudioSession> sessions, int value, bool relative)
    {
        if (Offset == 0 || value != (relative ? -Offset : 0)) return false;
        foreach (var (id, level) in _levels)
        {
            if (level.Last >= level.Original) continue;
            bool found = false;
            foreach (var session in sessions)
            {
                if (!string.Equals(session.InstanceId, id, StringComparison.OrdinalIgnoreCase)) continue;
                found = true;
                break;
            }
            if (!found) return true;
        }
        return false;
    }

    internal bool ShouldYield(HashSet<uint> targets, Func<uint, bool> hasExited, Func<uint, long?> started)
    {
        if (targets.Count == 0) return false;
        if (Processes?.Overlaps(targets) == true) return true;
        // A routine can reach a restarted player before the next monitor tick.
        // Run the normal guarded restore before capturing its inherited level.
        if (Recovery.Pending) return Recovery.MayInclude(targets, started);
        foreach (var level in _levels.Values)
            if (level.Last < level.Original && level.Key.HasValue && hasExited(level.Pid)) return true;
        return false;
    }

    internal string Apply(IReadOnlyList<IRoutineAppAudioSession> sessions, HashSet<string> left, HashSet<string> right,
        int value, bool relative, Func<uint, string?> identify, bool inventoryComplete = true)
    {
        int next = Math.Clamp((relative ? Offset : 0) + Math.Clamp(value, -200, 200), -100, 100);
        if (next == 0) return Restore(sessions) ? "applied" : "changed";
        bool attemptedWrite = false;
        try
        {
            if (Offset == 0)
            {
                if (!inventoryComplete) return "failed";
                if (left.Overlaps(right)) return "unavailable";
                var identities = new Dictionary<uint, string?>();
                HashSet<MixRestoreKey> keys = [];
                HashSet<MixRestoreKey>? ambiguous = null;
                bool hasLeft = false, hasRight = false;
                foreach (var session in sessions)
                {
                    if (session.ProcessId is 0 or > int.MaxValue || session.ReadExpired() || !session.IsActive) continue;
                    if (!identities.TryGetValue(session.ProcessId, out string? member))
                        identities[session.ProcessId] = member = identify(session.ProcessId);
                    if (member == null) continue;
                    bool onLeft = left.Contains(member);
                    if (!onLeft && !right.Contains(member)) continue;
                    var key = MixRestoreKey.Capture(session, member);
                    if (key.HasValue && !keys.Add(key.Value)) (ambiguous ??= []).Add(key.Value);
                    float volume = session.Volume;
                    if (string.IsNullOrEmpty(session.InstanceId) || RoutineAppSessionAudioService.IsOwned(session.InstanceId) ||
                        volume is not (>= 0 and <= 1) ||
                        !_levels.TryAdd(session.InstanceId, new(session.ProcessId, onLeft, volume, key)))
                        return "unavailable";
                    hasLeft |= onLeft;
                    hasRight |= !onLeft;
                }
                if (!hasLeft || !hasRight) return "unavailable";
                if (ambiguous != null)
                    foreach (var entry in _levels.Values)
                        if (entry.Key is { } key && ambiguous.Contains(key)) entry.Key = null;
                _left = new(left, left.Comparer);
                _right = new(right, right.Comparer);
                Processes = [.. _levels.Values.Select(static level => level.Pid)];
            }
            else if (!_left!.SetEquals(left) || !_right!.SetEquals(right))
            {
                Restore(sessions);
                return "changed";
            }

            int seen = 0;
            foreach (var session in sessions)
            {
                if (!_levels.TryGetValue(session.InstanceId, out var level)) continue;
                if (!Matches(session, level)) break;
                ++seen;
            }
            if (seen != _levels.Count)
            {
                // A failed scan is not evidence a player disappeared. Keep the original
                // levels for the next check. Explicit centering still restores what it can.
                if (!inventoryComplete) return "failed";
                Restore(sessions);
                return "changed";
            }

            if (next != Offset)
            {
                // Keep the previous recovery through all reads, including the mute
                // check immediately before the first write.
                bool retireRecovery = Offset == 0 && Recovery.Pending;
                foreach (var session in sessions)
                {
                    if (!_levels.TryGetValue(session.InstanceId, out var level)) continue;
                    float desired = level.Original * ((100 - Math.Max(0, level.Left ? next : -next)) / 100f);
                    if (desired == level.Last) continue;
                    if (!Matches(session, level))
                    {
                        Restore(sessions);
                        return "changed";
                    }
                    if (level.Key.HasValue)
                    {
                        level.Muted = session.Mute;
                        level.WrittenAt = DateTime.UtcNow.Ticks;
                    }
                    if (retireRecovery && !attemptedWrite) Recovery.Clear();
                    attemptedWrite = true;
                    try { session.Volume = desired; }
                    catch
                    {
                        // The group rollback must recognize either the previous step
                        // or a write that reached this session before throwing.
                        if (session.Volume == desired) level.Last = desired;
                        throw;
                    }
                    level.Last = desired;
                    if (!Matches(session, level))
                    {
                        Restore(sessions);
                        return "failed";
                    }
                }
                // A new balance can also start with an already silent side.
                if (retireRecovery && !attemptedWrite) Recovery.Clear();
                _offset = next;
            }
            return "applied";
        }
        catch (Exception)
        {
            // A transient failure while inspecting the group must not reset
            // a previous balance or raise an attenuated session.
            if (attemptedWrite) Restore(sessions);
            return "failed";
        }
        finally
        {
            if (_offset == 0)
            {
                _levels.Clear();
                Processes = null;
                _left = _right = null;
            }
        }
    }

    private static bool Matches(IRoutineAppAudioSession session, Level level) =>
        session.ProcessId == level.Pid && !session.ReadExpired() &&
        !RoutineAppSessionAudioService.IsOwned(session.InstanceId) && Math.Abs(ReadVolume(session) - level.Last) < 0.0001f;

    private static float ReadVolume(IRoutineAppAudioSession session)
    {
        float volume = session.Volume;
        return volume is >= 0 and <= 1 ? volume : throw new InvalidOperationException("Invalid session volume.");
    }

    private bool Restore(IReadOnlyList<IRoutineAppAudioSession> sessions)
    {
        int expected = _levels.Count, restored = 0;
        foreach (var session in sessions)
        {
            // Even an external edit or a failed read disqualifies this instance
            // from later recovery. Only genuinely missing instances remain.
            if (!_levels.Remove(session.InstanceId, out var level)) continue;
            try
            {
                if (!Matches(session, level)) continue;
                if (level.Last != level.Original)
                {
                    session.Volume = level.Original;
                    if (Math.Abs(ReadVolume(session) - level.Original) >= 0.0001f) continue;
                }
                ++restored;
            }
            catch (Exception) { /* Continue restoring other independent sessions. */ }
        }
        foreach (var level in _levels.Values)
            if (level.Key is { } key && level.Original > level.Last)
                Recovery.Remember(key, level.Pid, level.WrittenAt, level.Last, level.Original, level.Muted);
        bool complete = restored == expected;
        _levels.Clear();
        Processes = null;
        _left = _right = null;
        _offset = 0;
        return complete;
    }
}
