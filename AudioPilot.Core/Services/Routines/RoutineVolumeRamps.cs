using System.Diagnostics;
using AudioPilot.Logging;

namespace AudioPilot.Services.Routines;

internal sealed class RoutineVolumeProgress(float initial)
{
    // Read by state explanations while the audio worker advances a fade.
    private float _expected = initial;
    internal float? ReturnedTo { get; set; }

    internal float? Expected
    {
        get
        {
            float value = Volatile.Read(ref _expected);
            return float.IsNaN(value) ? null : value;
        }
        set => Volatile.Write(ref _expected, value ?? float.NaN);
    }
}

internal interface IRoutineFadeChange : IRoutineAudioChange
{
    void Restore(RoutineVolumeRamps ramps);
}

/// <summary>
/// The routine worker owns one batch for the entire attack or release. Only a single frame at a
/// time runs on the COM executor. A session is released there even if it disappears mid-transition.
/// </summary>
internal sealed class RoutineVolumeRamps(Logger? logger, RoutineRestoreReport? report = null) : IDisposable
{
    internal RoutineRestoreReport? Report { get; } = report;
    private sealed class Ramp(IRoutineAppAudioSession session, float start, float target, int duration, RoutineVolumeProgress progress, RoutineVolumeProgress? resume)
    {
        internal IRoutineAppAudioSession Session { get; } = session;
        internal int? AttackMilliseconds { get; init; }
        internal bool LowerOnly { get; init; }
        internal bool Finished { get; set; }

        internal Ramp? Reverse()
        {
            progress.ReturnedTo = null;
            return progress.Expected is float current && AttackMilliseconds is int attack
                ? new(Session, current, start, Math.Clamp(attack, 1, 2000), progress, null)
                : null;
        }

        internal bool Step(double milliseconds, RoutineRestoreReport? report)
        {
            bool expired = Session.IsExpired;
            float current = expired ? float.NaN : Session.Volume;
            if (expired || progress.Expected is not float expected ||
                !RoutineAppSessionAudioService.MatchesVolume(current, expected, LowerOnly))
            {
                if (report != null)
                {
                    if (expired) report.Unavailable++;
                    else report.Changed++;
                }
                progress.Expected = null;
                return true;
            }

            float portion = (float)Math.Clamp(milliseconds / duration, 0, 1);
            float requested = portion >= 1 ? target : start + (target - start) * portion;
            if (LowerOnly && current <= requested) return portion >= 1;
            try { Session.Volume = requested; }
            catch
            {
                // Keep ownership of the last confirmed frame, including a write
                // that took effect despite an error. Never adopt an unrelated level.
                float after = Session.Volume;
                progress.Expected = after == requested || after == current ? after : null;
                throw;
            }
            // If readback fails after a successful write, release can still verify the requested level.
            progress.Expected = requested;
            float observed = Session.Volume;
            if (observed is not (>= 0 and <= 1)) throw new InvalidOperationException("Invalid session volume.");
            if (!RoutineAppSessionAudioService.MatchesVolume(observed, requested, LowerOnly))
            {
                // Do not continue the fade or restore through a competing edit.
                progress.Expected = null;
                throw new InvalidOperationException("Session volume changed during fade.");
            }
            progress.Expected = observed;
            if (portion >= 1 && resume != null) resume.Expected = progress.Expected;
            if (portion >= 1 && AttackMilliseconds.HasValue) progress.ReturnedTo = target;
            return portion >= 1;
        }
    }

    private List<Ramp>? _ramps;
    private HashSet<IRoutineAppAudioSession>? _owned;
    internal bool PreparingDuckReturn { get; init; }

    internal void AddDuckReturn(IRoutineAppAudioSession session, float start, float target,
        RoutineAppSessionRestoreRecord record)
    {
        (_ramps ??= []).Add(new(session, start, target, Math.Clamp(record.FadeMilliseconds, 1, 2000), record.Progress!, null)
        {
            AttackMilliseconds = record.AttackMilliseconds,
        });
        RoutineAppSessionAudioService.BeginFade(session.InstanceId);
        _owned?.Add(session);
    }

    // A shorter ramp may already have finished when the source becomes active again. Keep
    // its handle until the whole batch finishes so it can reverse with the others.
    internal bool TryReverseDuckReturn(Func<bool> active)
    {
        if (_ramps is not { Count: > 0 }) return false;
        long started = Stopwatch.GetTimestamp();
        bool pending = true;
        while (pending)
        {
            Thread.Sleep(16);
            if (active())
            {
                for (int i = 0; i < _ramps.Count; i++)
                    if (_ramps[i].Reverse() is { } reversed) _ramps[i] = reversed;
                Play();
                return true;
            }
            pending = false;
            ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                foreach (var ramp in _ramps)
                {
                    if (ramp.Finished) continue;
                    // A disappearing session must not block reversal on the remaining sessions.
                    Advance(ramp, elapsed);
                    pending |= !ramp.Finished;
                }
            });
        }
        return false;
    }

    internal RoutineVolumeProgress Add(IRoutineAppAudioSession session, float start, float target, int duration, RoutineVolumeProgress? resume = null, bool lowerOnly = false)
    {
        var progress = new RoutineVolumeProgress(start);
        (_ramps ??= []).Add(new(session, start, target, Math.Clamp(duration, 1, 2000), progress, resume) { LowerOnly = lowerOnly });
        RoutineAppSessionAudioService.BeginFade(session.InstanceId);
        _owned?.Add(session);
        return progress;
    }

    internal bool Owns(IRoutineAppAudioSession session)
    {
        if (_ramps == null) return false;
        // Avoid a closure per session and repeated full scans for large batches.
        if (_owned == null && _ramps.Count < 16)
        {
            foreach (var ramp in _ramps)
                if (ReferenceEquals(ramp.Session, session)) return true;
            return false;
        }
        if (_owned == null)
        {
            _owned = new(_ramps.Count, ReferenceEqualityComparer.Instance);
            foreach (var ramp in _ramps) _owned.Add(ramp.Session);
        }
        return _owned.Contains(session);
    }

    private bool Advance(Ramp ramp, double elapsed)
    {
        try
        {
            ramp.Finished = ramp.Step(elapsed, Report);
            return true;
        }
        catch (Exception ex)
        {
            ramp.Finished = true;
            logger?.Debug("RoutineAppAudio", () => $"routine-app-fade-stopped | error={ex.GetType().Name}");
            return false;
        }
    }

    internal bool Play(CancellationToken cancellationToken = default)
    {
        if (_ramps is not { Count: > 0 }) return true;
        long started = Stopwatch.GetTimestamp();
        bool success = true;
        // Synchronous routine operations run on a worker and must complete before ownership transfers.
        while (_ramps.Count > 0)
        {
            Thread.Sleep(16);
            cancellationToken.ThrowIfCancellationRequested();
            ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                for (int index = _ramps.Count - 1; index >= 0; index--)
                {
                    Ramp ramp = _ramps[index];
                    success &= Advance(ramp, elapsed);
                    if (!ramp.Finished) continue;
                    _ramps.RemoveAt(index);
                    _owned?.Remove(ramp.Session);
                    Release(ramp.Session);
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
        }
        return success;
    }

    private static void Release(IRoutineAppAudioSession session)
    {
        RoutineAppSessionAudioService.EndFade(session.InstanceId);
        try { session.Dispose(); }
        catch { }
    }

    public void Dispose()
    {
        if (_ramps is not { Count: > 0 }) return;
        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            foreach (var item in _ramps) Release(item.Session);
            _ramps.Clear();
            _owned?.Clear();
        });
    }
}
