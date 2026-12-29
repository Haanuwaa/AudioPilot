using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>A playback rule has only one value per field, even when the app has several sessions.</summary>
internal sealed record RoutineMixApp(string Target, decimal? Volume, bool? Muted)
{
    // Transient identities for the preference read and icon lookup. Never copied to a draft.
    internal List<(uint Pid, long Started)> Processes { get; } = [];
    internal (uint Pid, long Started)? IconSource { get; init; }
    internal RoutineDeviceReference? Output { get; init; }
    internal bool OutputSkipped { get; init; }
    internal bool CanSelect => Volume.HasValue || Muted.HasValue || Output != null;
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

        foreach (var (pid, target) in targets)
            if (target != null && apps.TryGetValue(target, out var match))
                match.Processes.Add((pid, identities.SnapshotsByPid[(int)pid].StartTimeUtcTicks!.Value));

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

    // A single action applies to every matching process. A representative stream
    // device is never evidence of a saved preference.
    internal RoutineMixSnapshot WithOutputs(Func<uint, ApplicationDevicePreference> read,
        Func<IReadOnlyList<CycleDevice>> inventory, Func<uint, long, bool> isCurrent, CancellationToken token)
    {
        Dictionary<uint, ApplicationDevicePreference> preferences = [];
        foreach (var app in Apps)
            foreach (var (pid, started) in app.Processes)
            {
                token.ThrowIfCancellationRequested();
                if (isCurrent(pid, started)) preferences[pid] = read(pid);
            }
        token.ThrowIfCancellationRequested();
        var devices = inventory();
        return new([.. Apps.Select(Resolve)], Skipped);

        RoutineMixApp Resolve(RoutineMixApp app)
        {
            string? output = null;
            bool first = true;
            foreach (var (pid, started) in app.Processes)
            {
                token.ThrowIfCancellationRequested();
                if (!preferences.TryGetValue(pid, out var preference) || !preference.Available || preference.Mixed
                    || !isCurrent(pid, started) || (!first && !string.Equals(output, preference.DeviceId, StringComparison.OrdinalIgnoreCase)))
                    return app with { OutputSkipped = true };
                first = false;
                output = preference.DeviceId;
            }
            if (string.IsNullOrWhiteSpace(output)) return app;
            CycleDevice? match = null;
            foreach (var device in devices)
            {
                if (!string.Equals(device.Id, output, StringComparison.OrdinalIgnoreCase)) continue;
                if (match != null) return app with { OutputSkipped = true };
                match = device;
            }
            return devices is AudioDeviceInventory { IsComplete: false } || match == null || string.IsNullOrWhiteSpace(match.Name)
                ? app with { OutputSkipped = true }
                : app with { Output = new() { Id = match.Id, Name = match.Name, StableId = match.StableId } };
        }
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

        return ApplicationTarget(before);
    }

    internal static string? ApplicationTarget(RoutineProcessSnapshot before)
    {
        if (before.IdentityUnavailable || before.StartTimeUtcTicks is not > 0) return null;
        string path = RoutineTriggerPathHelper.LooksLikePackagedAppId(before.AppUserModelId)
            ? before.AppUserModelId! : before.ExecutablePath;
        return RoutineApplicationRouting.IsRoutineAppDirectMatch(path, before)
            ? RoutineTriggerPathHelper.NormalizeTriggerTarget(path) : null;
    }
}
