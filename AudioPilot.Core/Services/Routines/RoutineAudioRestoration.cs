using AudioPilot.Logging;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineOwnedLevel(uint ProcessId, float? Before, float? Applied,
    bool? PreviousMute, bool? AppliedMute, decimal? Reduction)
{
    internal static RoutineOwnedLevel? Read(RoutineAppSessionRestoreRecord record)
    {
        float? applied = record.Progress == null ? record.AppliedVolume : record.Progress.Expected;
        if (applied == null && record.AppliedMute == null) return null;
        // A ramp may still be in progress, or an overlapping duck may have inherited
        // another baseline. Report the reduction actually applied to this baseline.
        decimal? reduction = record.DuckPercent.HasValue && record.OriginalVolume is > 0 and <= 1
            && applied is >= 0 && applied < record.OriginalVolume
            ? Math.Round((decimal)(100d * (1d - (double)applied.Value / record.OriginalVolume.Value)), 2) : null;
        return new(record.ProcessId, record.OriginalVolume, applied, record.OriginalMute, record.AppliedMute, reduction);
    }
}

// Owned by one serialized release. Keep only counts, never process or device identifiers.
internal sealed class RoutineRestoreReport
{
    // Restores skipped because the value changed externally, not successful writes.
    internal int Changed { get; set; }
    internal int Unavailable { get; set; }
    internal int Superseded { get; set; }
    internal int Failed { get; set; }
}

internal interface IRoutineAudioChange : IDisposable
{
    void Restore(RoutineRestoreReport? report = null);
}

internal readonly record struct RoutineMuteApplicationResult(bool Success, IRoutineAudioChange? Change = null, string? FailureDetail = null, bool Changed = false,
    bool BlockedByMuteSafeguard = false);

/// <summary>Owns endpoint volume, mute, and default-role changes shared by all active triggers of one routine.</summary>
internal sealed class RoutineAudioRestoration(IEnumerable<IRoutineAudioChange> changes, Logger? logger) : IDisposable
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
            if (_changes.Count != 0 && RoutineAppSessionAudioService.TryCombine(_changes[^1], change)) return true;
            _changes.Add(change);
            return true;
        }
    }

    internal bool HasTemporaryDuck
    {
        get
        {
            lock (_sync)
            {
                if (_changes != null)
                    foreach (var change in _changes)
                        if (RoutineAppSessionAudioService.DescribeOwned(change, null)) return true;
                return false;
            }
        }
    }

    internal void CopyOwnedLevels(List<RoutineOwnedLevel> destination)
    {
        lock (_sync)
        {
            if (_changes != null)
                foreach (var change in _changes) RoutineAppSessionAudioService.DescribeOwned(change, destination);
        }
    }

    internal RoutineRestoreReport? Report { get; private set; }

    internal bool TryResumeDucking(Func<bool> active)
    {
        using var ramps = new RoutineVolumeRamps(logger) { PreparingDuckReturn = true };
        try
        {
            IRoutineAudioChange[] changes;
            lock (_sync)
            {
                if (_changes == null) return false;
                changes = [.. _changes];
            }
            foreach (var change in changes) RoutineAppSessionAudioService.PrepareDuckReturn(change, ramps);
            return ramps.TryReverseDuckReturn(active);
        }
        catch (Exception)
        {
            // Fall through to normal conditional restoration if an endpoint vanished.
            return false;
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
        if (restore) Report = new();
        using var ramps = new RoutineVolumeRamps(logger, Report);
        for (int index = owned.Count - 1; index >= 0; index--)
        {
            IRoutineAudioChange change = owned[index];
            try
            {
                if (restore)
                {
                    if (change is IRoutineFadeChange fade) fade.Restore(ramps);
                    else change.Restore(Report);
                    if (change is RoutineRoleRestoration { RestoredDeviceId: { Length: > 0 } restoredId } roleRestoration)
                    {
                        if (roleRestoration.Playback) Volatile.Write(ref _restoredOutputDeviceId, restoredId);
                        else Volatile.Write(ref _restoredInputDeviceId, restoredId);
                    }
                }
            }
            catch (Exception ex)
            {
                if (Report != null) Report.Failed++;
                logger?.Warning("RoutineAudio", "routine-audio-restore-failed", nameof(Complete), ex);
            }
            finally
            {
                try { change.Dispose(); }
                catch (Exception ex) { logger?.Warning("RoutineAudio", "routine-audio-release-failed", nameof(Complete), ex); }
            }
        }
        if (!ramps.Play() && Report != null) Report.Failed++;
    }

    public void Dispose() => Complete(false);
}
