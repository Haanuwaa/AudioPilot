using AudioPilot.Logging;

namespace AudioPilot.Services.Routines;

internal interface IRoutineAudioChange : IDisposable
{
    void Restore();
}

internal readonly record struct RoutineMuteApplicationResult(bool Success, IRoutineAudioChange? Change = null, string? FailureDetail = null, bool Changed = false,
    bool BlockedByMuteSafeguard = false);

/// <summary>Owns endpoint volume, mute, and default-role changes shared by all active triggers of one routine.</summary>
internal sealed class RoutineAudioRestoration(IEnumerable<IRoutineAudioChange> changes, Logger logger) : IDisposable
{
    private readonly Lock _sync = new();
    private List<IRoutineAudioChange>? _changes = [.. changes];
    private string? _restoredOutputDeviceId;
    private string? _restoredInputDeviceId;

    internal (string? OutputDeviceId, string? InputDeviceId) RestoredRoleDeviceIds =>
        (Volatile.Read(ref _restoredOutputDeviceId), Volatile.Read(ref _restoredInputDeviceId));

    internal bool TryAddChange(IRoutineAudioChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_sync)
        {
            if (_changes == null) return false;
            _changes.Add(change);
            return true;
        }
    }

    internal void Complete(bool restore)
    {
        List<IRoutineAudioChange>? owned;
        lock (_sync)
        {
            owned = _changes;
            _changes = null;
        }

        if (owned == null) return;
        for (int index = owned.Count - 1; index >= 0; index--)
        {
            IRoutineAudioChange change = owned[index];
            try
            {
                if (restore)
                {
                    change.Restore();
                    if (change is RoutineRoleRestoration { RestoredDeviceId: { Length: > 0 } restoredId } roleRestoration)
                    {
                        if (roleRestoration.Playback) Volatile.Write(ref _restoredOutputDeviceId, restoredId);
                        else Volatile.Write(ref _restoredInputDeviceId, restoredId);
                    }
                }
            }
            catch (Exception ex) { logger.Warning("RoutineAudio", "routine-audio-restore-failed", nameof(Complete), ex); }
            finally
            {
                try { change.Dispose(); }
                catch (Exception ex) { logger.Warning("RoutineAudio", "routine-audio-release-failed", nameof(Complete), ex); }
            }
        }
    }

    public void Dispose() => Complete(false);
}
