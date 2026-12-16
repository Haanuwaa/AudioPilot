using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>A playback rule has only one value per field, even when the app has several sessions.</summary>
internal sealed record RoutineMixApp(string Target, decimal? Volume, bool? Muted)
{
    // Only the review window uses the verified process identity to fetch an icon.
    internal (uint Pid, long Started)? IconSource { get; init; }
    internal bool CanSelect => Volume.HasValue || Muted.HasValue;
}

internal sealed record RoutineMixSnapshot(IReadOnlyList<RoutineMixApp> Apps, bool Skipped)
{
    // Capture all process identities once, before reading the sessions, then verify only
    // the PIDs with audio. Never persist a process ID, window title or mixer display name.
    internal static RoutineMixSnapshot Capture(
        IRoutineProcessSnapshotProvider processes,
        Func<IReadOnlyList<RoutineSessionLevel>> readLevels,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var all = processes.CaptureAll();
        var identities = RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all);
        token.ThrowIfCancellationRequested();
        var levels = readLevels();
        Dictionary<uint, string?> targets = [];
        Dictionary<string, RoutineMixApp> apps = [with(StringComparer.OrdinalIgnoreCase)];
        bool skipped = false;
        foreach (var level in levels)
        {
            token.ThrowIfCancellationRequested();
            if (!targets.TryGetValue(level.ProcessId, out string? target))
            {
                target = ResolveTarget(level.ProcessId, identities, processes);
                targets.Add(level.ProcessId, target);
            }
            if (target == null || level.Volume is not (>= 0m and <= 100m) || !level.Muted.HasValue)
            {
                skipped = true;
                targets[level.ProcessId] = null;
                continue;
            }

            decimal volume = VolumePercent.NormalizeLevel(level.Volume.Value);
            apps[target] = apps.TryGetValue(target, out var existing)
                ? existing with
                {
                    Volume = existing.Volume == volume ? volume : null,
                    Muted = existing.Muted == level.Muted ? level.Muted : null,
                }
                : new(target, volume, level.Muted)
                {
                    IconSource = (level.ProcessId, identities.SnapshotsByPid[(int)level.ProcessId].StartTimeUtcTicks!.Value),
                };
        }

        List<RoutineMixApp> safe = [];
        foreach (var app in apps.Values)
        {
            token.ThrowIfCancellationRequested();
            // Rules also affect descendants. Avoid silently applying a parent app's
            // settings to a different app or to a session we could not verify.
            if (OverlapsOtherTargets(app.Target, identities, targets))
            {
                skipped = true;
                continue;
            }
            safe.Add(app);
        }
        return new(safe, skipped);
    }

    private static bool OverlapsOtherTargets(string target, RoutineAppStartSnapshotSet identities,
        Dictionary<uint, string?> targets)
    {
        // Use the execution engine's matching rules, but only test descendants
        // with audio. Expanding every process tree for each candidate is costly.
        foreach (var root in identities.Snapshots)
        {
            if (!RoutineApplicationRouting.IsRoutineAppDirectMatch(target, root)) continue;
            foreach (var (pid, other) in targets)
            {
                if (pid > int.MaxValue || string.Equals(target, other, StringComparison.OrdinalIgnoreCase)) continue;
                if (RoutineApplicationRouting.IsRoutineAppOutputCandidateProcess(
                    (int)pid, root.ProcessId, identities.SnapshotsByPid, rootProcessAlive: true))
                    return true;
            }
        }
        return false;
    }

    private static string? ResolveTarget(uint pid, RoutineAppStartSnapshotSet identities, IRoutineProcessSnapshotProvider processes)
    {
        if (pid is 0 or > int.MaxValue || !identities.SnapshotsByPid.TryGetValue((int)pid, out var before)
            || before.IdentityUnavailable || before.StartTimeUtcTicks is not > 0
            || processes.TryCapture((int)pid, RoutineProcessSnapshotCaptureOptions.None) is not { } after
            || after.IdentityUnavailable || !after.StartTimeUtcTicks.HasValue
            || !RoutineApplicationRouting.IsSameProcess(before, after)) return null;

        string path = RoutineTriggerPathHelper.LooksLikePackagedAppId(before.AppUserModelId)
            ? before.AppUserModelId! : before.ExecutablePath;
        return RoutineApplicationRouting.IsRoutineAppDirectMatch(path, before)
            ? RoutineTriggerPathHelper.NormalizeTriggerTarget(path) : null;
    }
}
