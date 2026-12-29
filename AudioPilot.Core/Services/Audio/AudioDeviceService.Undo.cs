using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

public partial class AudioDeviceService
{
    internal AudioChangeJournal RecentChanges { get; } = new();

    internal Task<bool> UndoAsync(AudioEdit edit, Func<bool> permitted, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync(() =>
        {
            if (edit.Kind == AudioEditKind.Route || !permitted() || !RecentChanges.TryClaim(edit)) return false;
            try
            {
                bool restored = edit.Kind switch
                {
                    AudioEditKind.OutputVolume when edit.Playback => RestoreOutputVolume(edit.Levels![0], permitted),
                    AudioEditKind.Sessions when edit.Playback => RestoreSessions(edit.Levels!, permitted),
                    AudioEditKind.Device => RestoreDefaults(edit, permitted),
                    AudioEditKind.OutputMute when edit.Playback => RestoreOutputMutes(edit, permitted),
                    AudioEditKind.AppMute when edit.Playback => RestoreAppMutes(edit.Mutes!, permitted),
                    _ => false,
                };
                if (restored) RecentChanges.ConfirmRestored(edit);
                return restored;
            }
            finally { InvalidateRecentMixerSnapshotState(); }
        }, token);

    private bool RestoreOutputVolume(VolumeEdit change, Func<bool> permitted)
    {
        using var device = GetDefaultPlaybackDevice();
        if (device == null || device.ID != change.Instance ||
            !AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var volume) ||
            !(Math.Abs(volume.MasterVolumeLevelScalar - change.Applied) <= 0.0001f)) return false;
        decimal? cap = GetOutputVolumeCap(device);
        if (cap.HasValue && change.Before * 100f > (float)cap.Value + 0.001f) return false;
        var balance = GetOutputStereoBalance(device);
        return permitted() && EndpointVolumeOperations.TryApplyEndpointVolume(_logger, device, change.Before * 100f,
            "undo-output-volume", false, false, out _, cap, balance) && Math.Abs(volume.MasterVolumeLevelScalar - change.Before) <= 0.0001f;
    }

    internal Task<ApplicationRoutingChange> UndoRouteAsync(AudioEdit edit, Func<bool> permitted, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync<ApplicationRoutingChange>(() =>
        {
            if (edit.Kind != AudioEditKind.Route || !edit.Playback || !permitted() || !RecentChanges.TryClaim(edit)) return default;
            if (edit.Previous != null)
            {
                using var target = TryGetPlaybackDeviceById(edit.Previous);
                if (target?.State != DeviceState.Active) return default;
            }
            ValidateApplicationProcess(edit.ProcessId, edit.Started);
            var current = ReadApplicationPreference(edit.ProcessId, true);
            if (!current.Available || current.Mixed || current.DeviceId != edit.Destination || !permitted()) return default;
            var write = _processAudioRouter.WriteProcessPreference(edit.ProcessId, DataFlow.Render, ApplicationPreferenceRoles, edit.Previous);
            if (write.MayHaveWritten)
            {
                _routineRoutes.Forget(edit.ProcessId, true);
                InvalidateRecentMixerSnapshotState();
                NotifyApplicationRoutingChanged(DataFlow.Render);
            }
            // Preserve partial-write information so the routine cannot overwrite a manual edit.
            ApplicationDevicePreference after = default;
            try { after = ReadApplicationPreference(edit.ProcessId, true); }
            catch (Exception ex) { _logger.Debug("AudioUndo", () => $"route-check-failed | error={ex.GetType().Name}"); }
            bool verified = after.Available && !after.Mixed && after.DeviceId == edit.Previous;
            if (verified && write.Result != ProcessAudioRoutingResult.Failed) RecentChanges.ConfirmRestored(edit);
            return new(verified ? write.Result : ProcessAudioRoutingResult.Failed, after, write.MayHaveWritten);
        }, token);

    private bool RestoreSessions(VolumeEdit[] changes, Func<bool> permitted)
    {
        var sessions = RoutineAppSessionAudioService.EnumerateMatchingRenderSessions(this, [.. changes.Select(static change => change.Pid)], _logger);
        try { return RestoreSessionLevels(changes, sessions, permitted); }
        finally { foreach (var session in sessions) session.Dispose(); }
    }

    internal static bool RestoreSessionLevels(VolumeEdit[] changes, IReadOnlyList<IRoutineAppAudioSession> sessions, Func<bool> permitted)
    {
        // Validate the entire group before touching any member. Never restore by PID alone.
        if (changes.Length == 0) return false;
        var byId = new Dictionary<string, IRoutineAppAudioSession>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
            if (!session.IsExpired && !string.IsNullOrEmpty(session.InstanceId) && !byId.TryAdd(session.InstanceId, session)) return false;
        foreach (var change in changes)
            if (!byId.TryGetValue(change.Instance, out var session) || session.ProcessId != change.Pid ||
                !(Math.Abs(session.Volume - change.Applied) <= 0.0001f)) return false;
        foreach (var change in changes)
        {
            var session = byId[change.Instance];
            if (!permitted() || session.IsExpired || !(Math.Abs(session.Volume - change.Applied) <= 0.0001f)) return false;
            session.Volume = change.Before;
            if (!(Math.Abs(session.Volume - change.Before) <= 0.0001f)) return false;
        }
        return true;
    }

    private bool RestoreOutputMutes(AudioEdit edit, Func<bool> permitted)
    {
        var changes = edit.Mutes!;
        long revision = GetEndpointMuteIntentRevision(true);
        bool failed = false;
        List<MMDevice?> devices = edit.Source is AudioEditSource.Mixer or AudioEditSource.Controller
            ? [GetDefaultPlaybackDevice()] : GetMuteDevices(true, false, out failed);
        try
        {
            if (failed) return false;
            bool CanRestore(MuteEdit change, out AudioEndpointVolume? target)
            {
                target = null;
                var device = devices.Find(d => d != null && string.Equals(d.ID, change.Instance, StringComparison.OrdinalIgnoreCase));
                if (device?.State != DeviceState.Active || !AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var volume)) return false;
                float level = volume.MasterVolumeLevelScalar;
                if (!change.Matches(volume.Mute, level)) return false;
                if (change.Applied && (ResolveSwitchMuteOverride?.Invoke(true, false) == true ||
                    (GetOutputVolumeCap(device) is decimal cap && level * 100f > (float)cap + 0.001f))) return false;
                target = volume;
                return true;
            }

            foreach (var change in changes)
                if (!CanRestore(change, out _)) return false;
            if (!permitted() || Interlocked.CompareExchange(ref _playbackMuteRevision, revision + 1, revision) != revision) return false;
            foreach (var change in changes)
            {
                if (!CanRestore(change, out var volume) || !permitted() || GetEndpointMuteIntentRevision(true) != revision + 1) return false;
                if (!change.Applied) RoutineEndpointMuteService.CancelPendingUnmute(change.Instance);
                volume!.Mute = !change.Applied;
                if (volume.Mute == change.Applied) return false;
            }
            return true;
        }
        finally { foreach (var device in devices) device?.Dispose(); }
    }

    private bool RestoreAppMutes(MuteEdit[] changes, Func<bool> permitted)
    {
        var sessions = RoutineAppSessionAudioService.EnumerateMatchingRenderSessions(this, [.. changes.Select(static change => change.Pid)], _logger);
        try { return RestoreSessionMutes(changes, sessions, permitted); }
        finally { foreach (var session in sessions) session.Dispose(); }
    }

    internal static bool RestoreSessionMutes(MuteEdit[] changes, IReadOnlyList<IRoutineAppAudioSession> sessions, Func<bool> permitted)
    {
        if (changes.Length == 0) return false;
        var byId = new Dictionary<string, IRoutineAppAudioSession>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
            if (!session.IsExpired && !string.IsNullOrEmpty(session.InstanceId) && !byId.TryAdd(session.InstanceId, session)) return false;
        foreach (var change in changes)
            if (change.Pid == 0 || !byId.TryGetValue(change.Instance, out var session) || session.ProcessId != change.Pid ||
                !change.Matches(session.Mute, session.Volume)) return false;
        foreach (var change in changes)
        {
            var session = byId[change.Instance];
            if (!permitted() || session.IsExpired || !change.Matches(session.Mute, session.Volume)) return false;
            if (!change.Applied) PendingSessionUnmute.Cancel(change.Pid, change.Instance);
            session.Mute = !change.Applied;
            if (session.Mute == change.Applied) return false;
        }
        return true;
    }

    private bool RestoreDefaults(AudioEdit edit, Func<bool> permitted)
    {
        bool output = edit.Playback;
        if (!(output ? _switchExecutionCoordinator.TryEnterOutput() : _switchExecutionCoordinator.TryEnterInput())) return false;
        try
        {
            bool IsSafe(RoleEdit assignment)
            {
                using var previous = output ? TryGetPlaybackDeviceById(assignment.Previous) : TryGetCaptureDeviceById(assignment.Previous);
                if (previous?.State != DeviceState.Active) return false;
                if (output) return true;
                // Never switch capture from a muted device to an unmuted one.
                using var current = TryGetCaptureDeviceById(edit.Destination!);
                return current != null && AudioDeviceHelper.TryGetEndpointVolume(_logger, current, out var from) &&
                    AudioDeviceHelper.TryGetEndpointVolume(_logger, previous, out var to) && (!from.Mute || to.Mute);
            }

            if (!output && IsCaptureBusy()) return false;
            foreach (var assignment in edit.Roles!)
                if (!IsSafe(assignment) || !string.Equals(ReadDefaultRole(output, assignment.Role), edit.Destination, StringComparison.OrdinalIgnoreCase))
                    return false;
            if (!permitted()) return false;
            NotifyExplicitRoleSwitch(output, [.. edit.Roles!.Select(static r => r.Role)]);
            if (output) Interlocked.Increment(ref _outputSwitchRevision);
            else Interlocked.Increment(ref _inputSwitchRevision);
            return RestoreDefaultRoles(edit, permitted, IsSafe, role => ReadDefaultRole(output, role), ApplyConfiguredRole);
        }
        finally
        {
            if (output) _switchExecutionCoordinator.ReleaseOutput();
            else _switchExecutionCoordinator.ReleaseInput();
        }
    }

    internal static bool RestoreDefaultRoles(AudioEdit edit, Func<bool> permitted, Func<RoleEdit, bool> isSafe,
        Func<Role, string?> read, Action<string, Role> apply)
    {
        if (edit.Roles is not { Length: > 0 } roles || string.IsNullOrEmpty(edit.Destination)) return false;
        RoleEdit? regularWrite = null;
        foreach (var assignment in roles)
        {
            if (!permitted() || !isSafe(assignment)) return false;
            string? current = read(assignment.Role);
            if (assignment.RestoredByPair(regularWrite, current)) continue;
            if (!string.Equals(current, edit.Destination, StringComparison.OrdinalIgnoreCase)) return false;
            apply(assignment.Previous, assignment.Role);
            if (!string.Equals(read(assignment.Role), assignment.Previous, StringComparison.OrdinalIgnoreCase)) return false;
            if (assignment.Role != Role.Communications) regularWrite = assignment;
        }
        // The last role was just verified. A later write or a concurrent selection
        // may have moved an earlier role. Report incomplete without retrying it.
        for (int i = 0; i < roles.Length - 1; i++)
            if (!string.Equals(read(roles[i].Role), roles[i].Previous, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
