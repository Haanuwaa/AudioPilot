using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal sealed record RoutineExecutionOptions(
    bool PreserveAudioLevels = false,
    bool MuteMic = false,
    bool MuteSound = false,
    bool Deafen = false,
    bool AllowDeferredRouting = true,
    bool CaptureAudioRestoration = false);

internal readonly record struct RoutineDeviceSwitchRequest(
    bool Playback,
    CycleDevice Target,
    RoutineExecutionOptions Options,
    bool RestoreMasterVolume,
    bool RestoreMicVolume,
    string OperationId,
    bool Communications = false,
    CancellationToken CancellationToken = default)
{
    internal Role[] Roles => Communications ? [Role.Communications] : [Role.Console, Role.Multimedia];
}

/// <summary>Audio and reconnect operations used by the shared executor; callers retain ownership of these resources.</summary>
internal sealed record RoutineExecutionOperations(
    Func<bool, IReadOnlyList<CycleDevice>> GetActiveDevices,
    Func<bool, CycleDevice, CycleDevice?> FindActiveDevice,
    Func<bool, CycleDevice, IReadOnlyList<CycleDevice>, string, CancellationToken, Task<BluetoothReconnectAttemptResult>> ReconnectAsync,
    Func<bool, CycleDevice, BluetoothReconnectAttemptResult, string, CancellationToken, Task> WaitForReconnectAsync,
    Func<RoutineDeviceSwitchRequest, ValueTask<(bool Success, string? DeviceName)>> SwitchDefaultAsync,
    Func<bool, CycleDevice, uint, string, ValueTask<ProcessAudioDeviceSwitchResult>> SwitchApplicationAsync,
    Func<bool, string?, decimal, string, bool> ApplyVolume)
{
    internal Func<bool, string?, decimal, bool, string, RoutineVolumeApplicationResult>? ApplyOwnedVolume { get; init; }
    internal Func<RoutineDeviceSwitchRequest, ValueTask<RoutineRoleSwitchResult>>? SwitchRolesAsync { get; init; }
    internal Func<bool, string?, bool, bool, string, RoutineMuteApplicationResult>? ApplyMute { get; init; }
    internal Func<bool, bool, string, RoutineInputMonitoringApplicationResult>? ApplyInputMonitoring { get; init; }
    internal Func<string?, bool, bool, string, RoutineInputMonitoringApplicationResult>? ApplyInputMonitoringForDevice { get; init; }
    internal Func<uint, string, decimal?, RoutineMuteAction, bool, string, RoutineAppAudioApplicationResult>? ApplyAppAudio { get; init; }
    internal Func<uint, string, decimal?, RoutineMuteAction, bool, string, string?, RoutineAppAudioApplicationResult>? ApplyAppAudioForEndpoint { get; init; }
    internal Func<bool, CycleDevice, uint, string, ValueTask<ProcessAudioDeviceSwitchResult>>? SwitchApplicationWithChangeAsync { get; init; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = static () => DateTimeOffset.UtcNow;
    internal Func<string, bool?>? IsApplicationRunning { get; init; }
    internal Func<bool, CycleDevice?>? GetDefaultDevice { get; init; }
    internal Func<IReadOnlyCollection<string>?>? GetConnectedNetworks { get; init; }

    internal static RoutineExecutionOperations Create(
        AudioDeviceService audio,
        Func<BluetoothReconnectCoordinator> getReconnectCoordinator,
        BluetoothReconnectOptions reconnectOptions,
        Logger logger,
        IRoutineProcessSnapshotProvider? processSnapshots = null,
        Func<bool, bool, string?>? muteGuard = null,
        Func<(string? DeviceId, string? DeviceName, string? StableId)>? getMonitorOutput = null)
    {
        IRoutineProcessSnapshotProvider snapshotProvider = processSnapshots ?? new RoutineProcessSnapshotProvider(logger);
        RoutineReadOperations reads = RoutineReadOperations.Create(audio, logger, snapshotProvider);
        var operations = new RoutineExecutionOperations(
            reads.GetActiveDevices,
            (playback, target) => (playback
                ? audio.TryGetActivePlaybackCycleEntry(target.Id, target.Name)
                : audio.TryGetActiveRecordingCycleEntry(target.Id, target.Name))
                ?? PersistedAudioDeviceResolver.TryResolveMatch(target, reads.GetActiveDevices(playback)),
            (playback, target, active, opId, cancellationToken) => getReconnectCoordinator().TryReconnectDetailedAsync(
                [target], active.Select(device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
                playback ? BluetoothReconnectDeviceKind.Output : BluetoothReconnectDeviceKind.Input,
                reconnectOptions, opId, cancellationToken: cancellationToken),
            (_, _, _, _, _) => Task.CompletedTask,
            request => request.Playback
                ? audio.SwitchAudioDeviceAsync(request.Target.Id, request.Options.MuteMic, request.Options.MuteSound,
                    request.Options.Deafen, request.Options.PreserveAudioLevels, request.RestoreMasterVolume, request.RestoreMicVolume,
                    opId: request.OperationId, preserveEndpointMute: true, roles: request.Roles, cancellationToken: request.CancellationToken)
                : audio.SwitchInputDeviceToAsync(request.Target.Id, request.Target.Name,
                    request.Options.PreserveAudioLevels && request.RestoreMicVolume, showOverlay: null, opId: request.OperationId, roles: request.Roles, preserveEndpointMute: true, cancellationToken: request.CancellationToken),
            (playback, target, processId, opId) => playback
                ? audio.SwitchApplicationOutputDeviceDetailedAsync(processId, target.Id, target.Name, opId)
                : audio.SwitchApplicationInputDeviceDetailedAsync(processId, target.Id, target.Name, opId),
            (playback, targetId, percent, opId) => ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                using MMDevice? device = playback
                    ? audio.TryGetPlaybackDeviceForRoutine(targetId)
                    : audio.TryGetRecordingDeviceForRoutine(targetId);
                return EndpointVolumeOperations.TryApplyEndpointVolume(logger, device, (float)percent, opId,
                    muteAtZero: false, unmuteAboveZero: false, out _);
            }))
        {
            ApplyOwnedVolume = (playback, id, percent, capture, opId) => RoutineEndpointVolumeService.Apply(audio, logger, playback, id, percent, capture, opId),
            ApplyMute = (playback, id, muted, capture, opId) => RoutineEndpointMuteService.Apply(audio, logger, playback, id, muted, capture, opId, muteGuard),
            ApplyInputMonitoring = (enable, capture, opId) => RoutineInputMonitoringService.Apply(audio, logger, enable, capture, opId, getMonitorOutput),
            ApplyInputMonitoringForDevice = (inputDeviceId, enable, capture, opId) => RoutineInputMonitoringService.Apply(audio, logger, inputDeviceId, enable, capture, opId, getMonitorOutput),
            ApplyAppAudio = (pid, targetAppPath, volume, muteAction, capture, opId) => RoutineAppSessionAudioService.Apply(audio, snapshotProvider, logger, pid, targetAppPath, volume, muteAction, capture, opId),
            ApplyAppAudioForEndpoint = (pid, targetAppPath, volume, muteAction, capture, opId, preferredOutputDeviceId) => RoutineAppSessionAudioService.Apply(audio, snapshotProvider, logger, pid, targetAppPath, volume, muteAction, capture, opId, preferredOutputDeviceId),
            SwitchApplicationWithChangeAsync = (playback, target, processId, opId) => playback
                ? audio.SwitchApplicationOutputDeviceDetailedAsync(processId, target.Id, target.Name, opId, detectChange: true)
                : audio.SwitchApplicationInputDeviceDetailedAsync(processId, target.Id, target.Name, opId, detectChange: true),
            IsApplicationRunning = reads.IsApplicationRunning,
            GetDefaultDevice = reads.GetDefaultDevice,
            GetConnectedNetworks = reads.GetConnectedNetworks,
        };
        return operations with
        {
            WaitForReconnectAsync = async (playback, target, result, opId, cancellationToken) =>
            {
                bool ready = await BluetoothReconnectReadiness.WaitAsync(
                    () => operations.FindActiveDevice(playback, target) != null, result,
                    callback => audio.DeviceStateChanged += callback,
                    callback => audio.DeviceStateChanged -= callback,
                    cancellationToken);
                logger.Debug("BluetoothReconnect", () => $"bluetooth-reconnect-routine-readiness | opId={opId} requestAccepted={result.RequestAccepted} connected={result.Connected} ready={ready}");
            },
            SwitchRolesAsync = async request =>
            {
                DataFlow expectedFlow = request.Playback ? DataFlow.Render : DataFlow.Capture;
                string? Read(Role role) => ComThreadingHelper.RunOnCoreAudioThread(() =>
                {
                    using var enumerator = new MMDeviceEnumerator();
                    using var device = enumerator.GetDefaultAudioEndpoint(expectedFlow, role);
                    return device.ID;
                });
                bool IsEndpointActive(string deviceId)
                {
                    try
                    {
                        using var enumerator = new MMDeviceEnumerator();
                        using var device = enumerator.GetDevice(deviceId);
                        return device.State == NAudio.CoreAudioApi.DeviceState.Active && device.DataFlow == expectedFlow;
                    }
                    catch
                    {
                        return false;
                    }
                }
                void EnforceMuteIfBlocked(string deviceId)
                {
                    if (audio.ResolveSwitchMuteOverride?.Invoke(request.Playback, false) != true) return;
                    using MMDevice? device = request.Playback
                        ? audio.TryGetPlaybackDeviceForRoutine(deviceId)
                        : audio.TryGetRecordingDeviceForRoutine(deviceId);
                    if (device == null) return;
                    if (AudioDeviceHelper.TryGetEndpointVolume(logger, device, out AudioEndpointVolume? volume, "routine-role-restore-deafen"))
                    {
                        using (volume)
                        {
                            if (!volume.Mute)
                            {
                                audio.RecordEndpointMuteIntent(request.Playback);
                                volume.Mute = true;
                            }
                        }
                    }
                }
                var pending = new RoutineRoleRestoration(request.Playback, request.Target.Id, request.Roles, Read,
                    AudioRoleConfiguration.ApplyConfiguredRole, observer => audio.DefaultRoleChanged += observer,
                    observer => audio.DefaultRoleChanged -= observer, logger, IsEndpointActive, EnforceMuteIfBlocked);
                bool retained = false;
                try
                {
                    bool alreadySelected = pending.AlreadySelected;
                    (bool success, string? name) = alreadySelected ? (true, request.Target.Name) : await operations.SwitchDefaultAsync(request);
                    if (!success) return new(false, name);
                    pending.Claim();
                    retained = request.Options.CaptureAudioRestoration;
                    return new(true, name, retained ? pending : null, Changed: !alreadySelected);
                }
                finally { if (!retained) pending.Dispose(); }
            },
        };
    }
}
