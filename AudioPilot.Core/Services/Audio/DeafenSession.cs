using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Audio;

/// <summary>Only the current process can release a Deafen hold. Lifetime is serialized on the audio worker.</summary>
internal sealed class DeafenSession : IDisposable
{
    private readonly Dictionary<string, IRoutineAudioChange> _changes = [with(StringComparer.OrdinalIgnoreCase)];
    internal bool Active => _changes.Count != 0;

    internal MuteOperationResult Apply(bool playback, bool enabled, IEnumerable<string> defaults,
        Func<string, RoutineMuteApplicationResult> mute, Func<string, bool> isMuted)
    {
        int attempted = 0, failed = 0;
        string prefix = playback ? "out:" : "in:";
        try
        {
            foreach (var id in defaults)
            {
                attempted++;
                string key = prefix + id;
                try
                {
                    if (enabled)
                    {
                        if (_changes.ContainsKey(key))
                        {
                            if (!isMuted(id)) failed++;
                            continue;
                        }
                        var result = mute(id);
                        if (result.Change is { } change) _changes.Add(key, change);
                        if (!result.Success || !isMuted(id)) failed++;
                    }
                    else if (_changes.Remove(key, out var owned))
                    {
                        using (owned)
                        {
                            var report = new RoutineRestoreReport();
                            owned.Restore(report);
                            // A newer explicit edit owns this endpoint. Never retry it.
                            if (report.Changed == 0 && isMuted(id)) failed++;
                        }
                    }
                }
                catch (Exception) { failed++; }
            }
        }
        finally
        {
            // A disappeared default must not be unmuted on a replacement or a later reconnect.
            if (!enabled)
            {
                foreach (var key in _changes.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                {
                    if (!_changes.Remove(key, out var abandoned)) continue;
                    try { abandoned.Dispose(); }
                    catch (Exception) { /* Other endpoints must still be released. */ }
                    attempted++;
                    failed++;
                }
            }
        }
        return new(attempted, attempted - failed, failed);
    }

    internal MuteOperationResult ApplyTest(bool playback, bool enabled, bool before, Func<bool, MuteOperationResult> write) =>
        Apply(playback, enabled, ["fixture"], _ => before ? new(true) : new(write(true).FullySucceeded, new TestChange(write)),
            _ => enabled);

    private sealed class TestChange(Func<bool, MuteOperationResult> write) : IRoutineAudioChange
    {
        public void Restore(RoutineRestoreReport? report = null) => write(false);
        public void Dispose() { }
    }

    public void Dispose()
    {
        // Shutdown abandons ownership. Never unmute a microphone on application exit.
        foreach (var change in _changes.Values)
        {
            try { change.Dispose(); }
            catch (Exception) { /* Continue detaching notifications for the other endpoints. */ }
        }
        _changes.Clear();
    }
}
