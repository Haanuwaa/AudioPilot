using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>Recognizes ordinary shortcut groups that exclusively change one app preference.</summary>
internal static class AppDeviceCycle
{
    internal static bool IsRouteGroup(IReadOnlyList<AudioRoutine> members) =>
        members.Count > 1 && members.Any(r => r.Enabled) && !string.IsNullOrWhiteSpace(members[0].TargetAppPath)
        && members.All(r => r.RouteToApplication && r.HasOutputTarget != r.HasInputTarget
            && r.HasOutputTarget == members[0].HasOutputTarget
            && string.Equals(r.TargetAppPath, members[0].TargetAppPath, StringComparison.OrdinalIgnoreCase)
            && !r.HasMuteTarget && !r.HasVolumeTarget && !r.HasAppAudioTarget && !r.HasAppAudioRules
            && !r.HasCommunicationsTarget && !r.HasInputMonitoringTarget && !r.Conditions.HasRequirements
            && !r.Conditions.RequiresRepair && r.Triggers.Count == 0);

    internal const string Unavailable = "routine-cycle-routing-unavailable";
    internal const string NoAlternative = "routine-cycle-no-other-device";

    internal static async Task<RoutineCycleResult> ApplyAsync(AudioRoutine[] members, ApplicationRoutingCheck check,
        Func<string, CancellationToken, Task<ApplicationRoutingChange>> write, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsRouteGroup(members) || check.Output != members[0].HasOutputTarget || !check.CanChange ||
            check.Devices is AudioDeviceInventory { IsComplete: false } ||
            !check.HasPreference(check.Roles[0].Preference.DeviceId)) return new(Unavailable);

        // Prefer the saved route even if an old stream has not moved yet.
        string? current = check.Roles[0].Preference.DeviceId;
        if (current == null)
        {
            if (check.ActiveIds.Length > 1) return new(Unavailable);
            current = check.ActiveIds.FirstOrDefault();
            if (current == null)
            {
                // An idle app may use any role. A split or missing default gives no safe starting point.
                current = check.Roles[0].DefaultId;
                if (string.IsNullOrWhiteSpace(current) || !check.Roles.All(role => Same(role.DefaultId, current)))
                    return new(Unavailable);
            }
        }

        // A name alone is insufficient when a disconnected device shares a label with another endpoint.
        var available = new CycleDevice?[members.Length];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int previous = -1;
        for (int i = 0; i < members.Length; i++)
        {
            var member = members[i];
            var target = check.Output
                ? new CycleDevice { Id = member.OutputDeviceId, StableId = member.OutputDeviceStableId }
                : new CycleDevice { Id = member.InputDeviceId, StableId = member.InputDeviceStableId };
            var (device, ambiguous) = PersistedAudioDeviceResolver.ResolveMatch(target, check.Devices);
            if (member.Enabled && (ambiguous || PersistedAudioDeviceResolver.StableIdsConflict(target.StableId, device?.StableId)))
                return new(Unavailable);
            // Edited routines can point at the same endpoint. Count its first enabled
            // occurrence only, or A → B → A → C can get stuck alternating A and C.
            if (member.Enabled && device != null && !seen.Add(device.Id)) continue;
            if (current != null && Same(device?.Id ?? target.Id, current))
            {
                if (previous < 0 || !members[previous].Enabled) previous = i;
            }
            else if (member.Enabled) available[i] = device;
        }

        int index = Array.FindIndex(available, previous + 1, d => d != null);
        if (index < 0) index = Array.FindIndex(available, d => d != null);
        if (index < 0) return new(NoAlternative);
        AudioRoutine routine = members[index];
        CycleDevice next = available[index]!;
        token.ThrowIfCancellationRequested();
        ApplicationRoutingChange change = await write(next.Id, token);
        bool success = change.Result == ProcessAudioRoutingResult.Applied
            && change.Preference is { Available: true, Mixed: false } && Same(change.Preference.DeviceId, next.Id);
        var stage = new RoutineDeviceStageResult(success, next.Name,
            success ? null : "Couldn’t confirm the new device. Check the app’s routing before trying again.", AppRouteApplied: success)
        { AppliedRouteId = success ? next.Id : null };
        return new(success ? "routine-cycle-applied" : "routine-cycle-failed", routine,
            new(success, Output: check.Output ? stage : default, Input: check.Output ? default : stage, AudioChanged: success));
    }

    private static bool Same(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
