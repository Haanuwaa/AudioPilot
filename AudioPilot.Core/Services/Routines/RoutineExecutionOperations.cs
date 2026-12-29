using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal sealed record RoutineExecutionOptions(
    bool PreserveAudioLevels = false,
    bool MuteInput = false,
    bool MuteOutput = false,
    bool Deafen = false,
    bool AllowDeferredRouting = true,
    bool CaptureAudioRestoration = false,
    bool TrackLaunchRoutes = false);

internal readonly record struct RoutineDeviceSwitchRequest(
    bool Playback,
    CycleDevice Target,
    RoutineExecutionOptions Options,
    bool RestoreOutputVolume,
    bool RestoreInputVolume,
    string OperationId,
    bool Communications = false,
    IReadOnlySet<string>? ExcludedProcessIdentities = null,
    bool AwaitPostSwitchCompletion = false,
    CancellationToken CancellationToken = default)
{
    internal Role[] Roles => Communications ? [Role.Communications] : [Role.Console, Role.Multimedia];
}

internal readonly record struct RoutineApplicationSwitchRequest(
    bool Playback,
    CycleDevice Target,
    uint ProcessId,
    string OperationId,
    bool DetectChange = false);

internal readonly record struct RoutineVolumeRequest(
    bool Playback,
    string? DeviceId,
    decimal Percent,
    bool CaptureRestoration,
    string OperationId,
    bool LowerOnly = false);

internal readonly record struct RoutineMuteRequest(
    bool Playback,
    string? DeviceId,
    bool Muted,
    bool CaptureRestoration,
    string OperationId);

internal readonly record struct RoutineInputMonitoringRequest(
    string? InputDeviceId,
    bool Enable,
    bool CaptureRestoration,
    string OperationId);

internal readonly record struct RoutineAppAudioRequest(
    uint ProcessId,
    string TargetAppPath,
    decimal? VolumePercent,
    RoutineMuteAction MuteAction,
    bool CaptureRestoration,
    string OperationId,
    string? PreferredOutputDeviceId = null,
    bool LowerOnly = false);

internal readonly record struct RoutineAppAudioRuleRequest(
    string TargetAppPath,
    decimal? VolumePercent,
    RoutineMuteAction MuteAction,
    bool CaptureRestoration,
    string OperationId,
    Logger? ActivityLogger,
    IReadOnlyList<RoutineProcessSnapshot>? PreCapturedSnapshots = null,
    RoutineAppStartSnapshotSet? PreCapturedSnapshotSet = null,
    bool Duck = false,
    int FadeMilliseconds = 0,
    RoutineVolumeRamps? Ramps = null,
    IReadOnlySet<string>? SkipSessionKeys = null,
    int? ReturnFadeMilliseconds = null,
    bool LowerOnly = false);

/// <summary>Audio and reconnect operations used by the shared executor; callers retain ownership of these resources.</summary>
internal sealed record RoutineExecutionOperations(
    Func<bool, IReadOnlyList<CycleDevice>> GetActiveDevices,
    Func<bool, CycleDevice, CycleDevice?> FindActiveDevice,
    Func<bool, CycleDevice, IReadOnlyList<CycleDevice>, string, CancellationToken, Task<BluetoothReconnectAttemptResult>> ReconnectAsync,
    Func<bool, CycleDevice, BluetoothReconnectAttemptResult, string, CancellationToken, Task> WaitForReconnectAsync,
    Func<RoutineDeviceSwitchRequest, ValueTask<RoutineRoleSwitchResult>> SwitchRolesAsync,
    Func<RoutineApplicationSwitchRequest, ValueTask<ProcessAudioDeviceSwitchResult>> SwitchApplicationAsync,
    Func<RoutineVolumeRequest, RoutineVolumeApplicationResult> ApplyVolume)
{
    internal bool OwnsRoleRestoration { get; init; }
    internal bool OwnsVolumeRestoration { get; init; }
    internal Func<RoutineMuteRequest, RoutineMuteApplicationResult>? ApplyMute { get; init; }
    internal Func<RoutineInputMonitoringRequest, RoutineInputMonitoringApplicationResult>? ApplyInputMonitoring { get; init; }
    internal Func<RoutineAppAudioRequest, RoutineAppAudioApplicationResult>? ApplyAppAudio { get; init; }
    internal Func<IReadOnlyList<RoutineAppAudioRule>, (IReadOnlyList<RoutineProcessSnapshot> Snapshots, RoutineAppStartSnapshotSet SnapshotSet)>? CaptureAppAudioRuleSnapshots { get; init; }
    internal Func<RoutineProcessSnapshot, bool, string, bool, RoutineAppAudioApplicationResult>? ApplyAppRoute { get; init; }
    internal Func<RoutineAppAudioRuleRequest, RoutineAppAudioApplicationResult>? ApplyAppAudioRule { get; init; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = static () => DateTimeOffset.UtcNow;
    internal Func<RoutinePowerSource?>? GetPowerSource { get; init; }
    internal Func<RoutineStateReader>? CreateStateReader { get; init; }
    internal Func<string, bool?>? IsApplicationRunning { get; init; }
    internal Func<bool, CycleDevice?>? GetCommunicationsDefaultDevice { get; init; }
    internal Func<bool, string, bool?>? GetDeviceMuted { get; init; }
    internal Func<Obs.ObsSnapshot>? ReadObs { get; init; }
    internal Func<string, bool?>? IsWebsitePlaying { get; init; }
    internal Func<bool, CycleDevice?>? GetDefaultDevice { get; init; }
    internal Func<IReadOnlyCollection<string>?>? GetConnectedNetworks { get; init; }

    internal static RoutineExecutionOperations Create(
        AudioDeviceService audio,
        Func<BluetoothReconnectCoordinator> getReconnectCoordinator,
        BluetoothReconnectOptions reconnectOptions,
        Logger logger,
        IRoutineProcessSnapshotProvider? processSnapshots = null,
        Func<bool, bool, string?>? muteGuard = null,
        Func<(string? DeviceId, string? DeviceName, string? StableId)>? getMonitorOutput = null,
        Action<bool, Role, string>? roleRestored = null)
    {
        IRoutineProcessSnapshotProvider snapshotProvider = processSnapshots ?? new RoutineProcessSnapshotProvider(logger);
        RoutineReadOperations reads = RoutineReadOperations.Create(audio, logger, snapshotProvider);
        ValueTask<(bool Success, string? DeviceName)> SwitchDefaultAsync(RoutineDeviceSwitchRequest request) => request.Playback
            ? audio.SwitchAudioDeviceAsync(request.Target.Id, request.Options.MuteInput, request.Options.MuteOutput,
                request.Options.Deafen, request.Options.PreserveAudioLevels, request.RestoreOutputVolume, request.RestoreInputVolume,
                opId: request.OperationId, preserveEndpointMute: true, roles: request.Roles,
                excludedProcessIdentities: request.ExcludedProcessIdentities, awaitPostSwitchCompletion: request.AwaitPostSwitchCompletion,
                cancellationToken: request.CancellationToken)
            : audio.SwitchInputDeviceToAsync(request.Target.Id, request.Target.Name,
                request.Options.PreserveAudioLevels && request.RestoreInputVolume, showOverlay: null, opId: request.OperationId, roles: request.Roles, preserveEndpointMute: true, awaitPostSwitchCompletion: request.AwaitPostSwitchCompletion, cancellationToken: request.CancellationToken);

        async ValueTask<RoutineRoleSwitchResult> SwitchRolesAsync(RoutineDeviceSwitchRequest request)
        {
            DataFlow expectedFlow = request.Playback ? DataFlow.Render : DataFlow.Capture;
            string? Read(Role role) => ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                MMDeviceEnumerator? owned = null;
                try
                {
                    MMDeviceEnumerator enumerator = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? worker) && worker != null
                        ? worker
                        : (owned = new MMDeviceEnumerator());
                    using var device = enumerator.GetDefaultAudioEndpoint(expectedFlow, role);
                    return device.ID;
                }
                finally
                {
                    owned?.Dispose();
                }
            });
            bool IsEndpointActive(string deviceId)
            {
                MMDeviceEnumerator? owned = null;
                try
                {
                    MMDeviceEnumerator enumerator = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? worker) && worker != null
                        ? worker
                        : (owned = new MMDeviceEnumerator());
                    using var device = enumerator.GetDevice(deviceId);
                    return device.State == NAudio.CoreAudioApi.DeviceState.Active && device.DataFlow == expectedFlow;
                }
                catch (Exception ex)
                {
                    ComThreadingHelper.ResetWorkerDeviceEnumeratorIfComFailure(ex);
                    return false;
                }
                finally
                {
                    owned?.Dispose();
                }
            }
            void PrepareRestore(string deviceId)
            {
                bool enforceMute = audio.ResolveSwitchMuteOverride?.Invoke(request.Playback, false) == true;
                if (!enforceMute && (!request.Playback || !audio.HasOutputPolicies)) return;
                try { ApplyRestoreSafeguards(deviceId, enforceMute); }
                catch (Exception ex) when (!enforceMute)
                {
                    // Balance and volume adjustments alone remain best effort.
                    logger.Warning("RoutineRoles", "routine-role-restore-volume-failed", nameof(PrepareRestore), ex);
                }
            }
            void ApplyRestoreSafeguards(string deviceId, bool enforceMute)
            {
                using MMDevice? device = request.Playback
                    ? audio.TryGetPlaybackDeviceForRoutine(deviceId)
                    : audio.TryGetRecordingDeviceForRoutine(deviceId);
                if (device == null)
                {
                    if (enforceMute) throw new InvalidOperationException("The device requiring mute is unavailable.");
                    return;
                }
                decimal? outputCap = request.Playback ? audio.GetOutputVolumeCap(device) : null;
                int? outputBalance = request.Playback ? audio.GetOutputStereoBalance(device) : null;
                if (!enforceMute && !outputCap.HasValue && !outputBalance.HasValue) return;
                if (AudioDeviceHelper.TryGetEndpointVolume(logger, device, out AudioEndpointVolume? volume, "routine-role-restore-safeguards"))
                {
                    using (volume)
                    {
                        if (enforceMute && !volume.Mute)
                        {
                            audio.RecordEndpointMuteIntent(request.Playback);
                            volume.Mute = true;
                        }
                        bool clampedWithBalance = false;
                        uint? speakerMask = outputBalance is int sb && sb != 0
                            ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device)
                            : null;
                        if (outputCap is decimal capPercent)
                        {
                            float currentPercent = Math.Clamp(volume.MasterVolumeLevelScalar * 100f, 0f, 100f);
                            float maxPercent = (float)OutputVolumeCapPolicy.NormalizeCap(capPercent)!.Value;
                            if (currentPercent > maxPercent + 0.05f)
                            {
                                EndpointVolumeOperations.TryApplyEndpointVolume(volume, maxPercent, muteAtZero: false, unmuteAboveZero: false, out _, capPercent, outputBalance, speakerMask);
                                clampedWithBalance = true;
                            }
                        }
                        if (!clampedWithBalance && outputBalance is int stereoBalance && stereoBalance != 0)
                        {
                            _ = OutputStereoBalancePolicy.TryApplyStereoBalance(volume, stereoBalance, physicalSpeakerMask: speakerMask);
                        }
                        // Verify after all level writes since a driver can clear mute during adjustment.
                        if (enforceMute && !volume.Mute)
                            throw new InvalidOperationException("The device did not retain the required mute.");
                    }
                }
                else if (enforceMute) throw new InvalidOperationException("Cannot verify the required mute.");
            }
            var pending = new RoutineRoleRestoration(request.Playback, request.Target.Id, request.Roles, Read,
                (id, role) =>
                {
                    audio.NotifyExplicitRoleSwitch(request.Playback, [role]);
                    AudioRoleConfiguration.ApplyConfiguredRole(id, role);
                }, observer => audio.DefaultRoleChanged += observer,
                observer => audio.DefaultRoleChanged -= observer, logger, IsEndpointActive, PrepareRestore, roleRestored);
            bool retained = false;
            try
            {
                bool alreadySelected = pending.AlreadySelected;
                if (alreadySelected) audio.NotifyExplicitRoleSwitch(request.Playback, request.Roles);
                (bool success, string? name) = alreadySelected ? (true, request.Target.Name) : await SwitchDefaultAsync(request);
                if (!success) return new(false, name);
                if (!alreadySelected || !request.Options.CaptureAudioRestoration)
                {
                    pending.Claim();
                }
                retained = request.Options.CaptureAudioRestoration && !alreadySelected;
                return new(true, name, retained ? pending : null, Changed: !alreadySelected);
            }
            finally { if (!retained) pending.Dispose(); }
        }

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
            SwitchRolesAsync,
            request => request.Playback
                ? audio.SwitchApplicationOutputDeviceDetailedAsync(request.ProcessId, request.Target.Id, request.Target.Name, request.OperationId, detectChange: request.DetectChange)
                : audio.SwitchApplicationInputDeviceDetailedAsync(request.ProcessId, request.Target.Id, request.Target.Name, request.OperationId, detectChange: request.DetectChange),
            request => RoutineEndpointVolumeService.Apply(audio, logger, request.Playback, request.DeviceId, request.Percent, request.CaptureRestoration, request.OperationId, request.LowerOnly))
        {
            OwnsRoleRestoration = true,
            OwnsVolumeRestoration = true,
            ApplyMute = request => RoutineEndpointMuteService.Apply(audio, logger, request.Playback, request.DeviceId, request.Muted, request.CaptureRestoration, request.OperationId, muteGuard),
            ApplyInputMonitoring = request => RoutineInputMonitoringService.Apply(audio, logger, request.InputDeviceId, request.Enable, request.CaptureRestoration, request.OperationId, getMonitorOutput),
            ApplyAppAudio = request => RoutineAppSessionAudioService.Apply(audio, snapshotProvider, logger, request.ProcessId, request.TargetAppPath, request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId, request.PreferredOutputDeviceId, request.LowerOnly),
            CaptureAppAudioRuleSnapshots = rules =>
            {
                RoutineProcessSnapshotCaptureOptions captureOptions = RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId;
                for (int i = 0; i < rules.Count; i++)
                {
                    if (RoutineTriggerPathHelper.LooksLikePackagedAppId(RoutineTriggerPathHelper.NormalizeTriggerTarget(rules[i].AppPath)))
                    {
                        captureOptions |= RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId;
                        break;
                    }
                }

                List<RoutineProcessSnapshot> all = snapshotProvider.CaptureAll(captureOptions);
                return (all, RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(all));
            },
            ApplyAppRoute = audio.ApplyRoutineAppRoute,
            ApplyAppAudioRule = request =>
                RoutineAppSessionAudioService.ApplyForAppPath(
                    audio,
                    snapshotProvider,
                    request.ActivityLogger,
                    request.TargetAppPath,
                    request.VolumePercent,
                    request.MuteAction,
                    request.CaptureRestoration,
                    request.OperationId,
                    skipSession: request.SkipSessionKeys == null ? null : request.SkipSessionKeys.Contains,
                    preCapturedSnapshots: request.PreCapturedSnapshots,
                    preCapturedSnapshotSet: request.PreCapturedSnapshotSet,
                    duck: request.Duck,
                    fadeMilliseconds: request.FadeMilliseconds,
                    ramps: request.Ramps,
                    returnFadeMilliseconds: request.ReturnFadeMilliseconds,
                    lowerOnly: request.LowerOnly),
            IsApplicationRunning = reads.IsApplicationRunning,
            GetPowerSource = reads.GetPowerSource,
            CreateStateReader = reads.CreateStateReader,
            GetCommunicationsDefaultDevice = reads.GetCommunicationsDefaultDevice,
            GetDeviceMuted = reads.GetDeviceMuted,
            ReadObs = reads.ReadObs,
            IsWebsitePlaying = reads.IsWebsitePlaying,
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
        };
    }
}
