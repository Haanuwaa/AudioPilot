using AudioPilot.Constants;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Services.Internal
{
    internal sealed record PostSwitchMuteOptions
    {
        public bool? MuteInput { get; init; }
        public bool? MuteOutput { get; init; }
        public bool Deafen { get; init; }
        public bool PreserveEndpointMute { get; init; }
        public string? RecordingDeviceId { get; init; }
        public string? CommunicationsDeviceId { get; init; }
        public Func<bool, bool?, bool?>? ResolveMuteOverride { get; init; }
        public Func<bool>? CanRestorePlaybackMute { get; init; }
        public Func<bool>? IsPlaybackMuteIntentCurrent { get; init; }
        public Func<bool?, bool?, bool, CancellationToken, Task>? RunMuteApplyWorkAsync { get; init; }
    }

    internal sealed record PostSwitchVolumeOptions
    {
        public bool PreserveAudioLevels { get; init; }
        public bool RestoreOutputVolume { get; init; }
        public bool RestoreInputVolume { get; init; }
        public SessionVolumeSnapshot? Snapshot { get; init; }
        public Task<SessionVolumeSnapshot>? SnapshotTask { get; init; }
        public Action<SessionVolumeSnapshot>? RegisterSnapshot { get; init; }
        public Func<CancellationToken, Task>? PrepareSessionMonitoringAsync { get; init; }
        public Func<bool>? CanRestoreOutputVolume { get; init; }
        public decimal? MaxOutputVolumePercent { get; init; }
        public int? StereoBalancePercent { get; init; }
        public IReadOnlySet<string>? ExcludedProcessIdentities { get; init; }
    }

    internal sealed record PostSwitchExecutionRequest
    {
        public required Func<bool> IsDisposed { get; init; }
        public required Logger Logger { get; init; }
        public required VolumeControlService VolumeService { get; init; }
        public required string OpId { get; init; }
        public required string TargetDeviceId { get; init; }
        public NRole InputDetectionRole { get; init; } = NRole.Console;
        public Func<bool>? ShouldContinue { get; init; }
        public PostSwitchMuteOptions Mute { get; init; } = new();
        public PostSwitchVolumeOptions Volume { get; init; } = new();
    }

    internal static class PostSwitchCoordinator
    {
        /// <summary>Awaits tracked restoration and releases its optional guard on completion, rejection, or cancellation.</summary>
        internal static async Task RunTrackedAsync(Func<CancellationToken, Task> operation, Func<Func<CancellationToken, Task>, bool> tryQueue, CancellationToken token, IDisposable? ownedResource = null)
        {
            try
            {
                var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration registration = token.Register(() => completion.TrySetCanceled(token));
                token.ThrowIfCancellationRequested();
                string? traceId = OperationTrace.CurrentId;
                if (!tryQueue(async shutdownToken =>
                {
                    using var traceContext = OperationTrace.Attach(traceId);
                    using var trace = OperationTrace.Start("post-switch-work", id: traceId);
                    try
                    {
                        await operation(shutdownToken);
                        trace.Complete("completed");
                        completion.TrySetResult();
                    }
                    catch (OperationCanceledException ex) when (token.IsCancellationRequested || shutdownToken.IsCancellationRequested)
                    {
                        trace.Complete("cancelled");
                        completion.TrySetCanceled(
                            ex.CancellationToken.IsCancellationRequested ? ex.CancellationToken
                            : shutdownToken.IsCancellationRequested ? shutdownToken
                            : token);
                    }
                    catch (Exception ex)
                    {
                        trace.Complete(ex is OperationCanceledException ? "cancelled" : "failed");
                        completion.TrySetException(ex);
                    }
                }))
                {
                    throw new InvalidOperationException("Post-switch audio work could not be queued.");
                }
                await completion.Task;
            }
            finally { ownedResource?.Dispose(); }
        }

        internal static bool? ResolveSwitchMuteState(bool keepMuteState, bool? sourceMuted, bool forceMute)
            => forceMute ? true : keepMuteState ? sourceMuted : null;

        /// <summary>Restores microphone level and mute independently to the selected input without depending on playback availability.</summary>
        internal static async Task RestoreInputStateAsync(
            Task<SessionVolumeSnapshot>? snapshotTask,
            string targetDeviceId,
            Action<string, float?, bool?> applyState,
            Func<bool> shouldContinue,
            CancellationToken shutdownToken,
            bool? muted = null,
            Func<bool>? canRestoreVolume = null,
            Func<bool>? canRestoreMute = null,
            Func<bool, bool?, bool?>? resolveMuteOverride = null)
        {
            if (!shouldContinue() || shutdownToken.IsCancellationRequested)
            {
                if (snapshotTask is { IsCompleted: true }) await snapshotTask;
                return;
            }
            bool? ResolveEffectiveMute(bool? candidate)
            {
                if (candidate.HasValue && canRestoreMute?.Invoke() == false) candidate = null;
                return resolveMuteOverride != null ? resolveMuteOverride(false, candidate) : candidate;
            }
            if (snapshotTask is { IsCompletedSuccessfully: false })
            {
                bool? earlyMute = ResolveEffectiveMute(muted);
                if (earlyMute.HasValue) applyState(targetDeviceId, null, earlyMute);
                muted = null;
            }
            SessionVolumeSnapshot? snapshot;
            try { snapshot = snapshotTask != null ? await snapshotTask.WaitAsync(shutdownToken) : null; }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested) { return; }
            catch
            {
                bool? fallbackMute = shouldContinue() && !shutdownToken.IsCancellationRequested ? ResolveEffectiveMute(muted) : null;
                if (fallbackMute.HasValue) applyState(targetDeviceId, null, fallbackMute);
                throw;
            }
            if (!shouldContinue() || shutdownToken.IsCancellationRequested)
            {
                return;
            }

            float? volume = snapshot?.InputVolumePercent is float percent && float.IsFinite(percent) ? Math.Clamp(percent, 0f, 100f) : null;
            if (volume.HasValue && canRestoreVolume?.Invoke() == false) volume = null;
            bool? finalMute = ResolveEffectiveMute(muted);
            if (volume.HasValue || finalMute.HasValue) applyState(targetDeviceId, volume, finalMute);
        }

        /// <summary>
        /// Runs post-output-switch cleanup, including mute propagation and optional session volume restore for the
        /// newly selected playback device.
        /// </summary>
        /// <remarks>
        /// Mute propagation runs on a COM-initialized worker instead of the shared CoreAudio executor. The method rechecks disposal
        /// and shutdown before both the device-mute pass and the later session-volume restore so teardown does not
        /// race against delayed post-switch cleanup.
        /// </remarks>
        public static async Task ExecuteAsync(PostSwitchExecutionRequest request, CancellationToken shutdownToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            Func<bool> isDisposed = request.IsDisposed;
            Logger logger = request.Logger;
            VolumeControlService volumeService = request.VolumeService;
            string opId = request.OpId;
            string targetDeviceId = request.TargetDeviceId;
            Func<bool>? shouldContinue = request.ShouldContinue;
            PostSwitchMuteOptions mute = request.Mute;
            PostSwitchVolumeOptions volume = request.Volume;

            if (shutdownToken.IsCancellationRequested || isDisposed() || shouldContinue?.Invoke() == false)
            {
                return;
            }

            bool hasMuteOverride = mute.ResolveMuteOverride != null
                && (mute.ResolveMuteOverride(false, null).HasValue || mute.ResolveMuteOverride(true, null).HasValue);
            if ((!mute.PreserveEndpointMute && (mute.MuteInput.HasValue || mute.MuteOutput.HasValue)) || mute.Deafen || hasMuteOverride)
            {
                await ExecuteMutePassAsync(request, shutdownToken);
            }

            SessionVolumeSnapshot? snapshot = volume.Snapshot;
            if (volume.PreserveAudioLevels && snapshot == null && volume.SnapshotTask != null)
            {
                try { snapshot = await volume.SnapshotTask.WaitAsync(shutdownToken); }
                catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    logger.Warning("AudioDeviceService", () => $"switch-volume-capture-failed | opId={opId}", nameof(ExecuteAsync), ex);
                    snapshot = null;
                }
            }

            try
            {
                if (volume.PreserveAudioLevels && snapshot != null)
                {
                    if (shutdownToken.IsCancellationRequested || isDisposed() || shouldContinue?.Invoke() == false)
                    {
                        return;
                    }

                    volume.RegisterSnapshot?.Invoke(snapshot);
                    if (volume.PrepareSessionMonitoringAsync != null) await volume.PrepareSessionMonitoringAsync(shutdownToken);
                    await volumeService.ApplySessionVolumesSimpleAsync(
                        snapshot,
                        targetDeviceId,
                        mute.RecordingDeviceId,
                        () => !shutdownToken.IsCancellationRequested && !isDisposed() && shouldContinue?.Invoke() != false,
                        applyOutputVolume: volume.RestoreOutputVolume,
                        applyInputVolume: volume.RestoreInputVolume,
                        canRestoreOutputVolume: volume.CanRestoreOutputVolume,
                        maxOutputVolumePercent: volume.MaxOutputVolumePercent,
                        stereoBalancePercent: volume.StereoBalancePercent,
                        excludedProcessIdentities: volume.ExcludedProcessIdentities);
                }
            }
            finally
            {
                if ((volume.MaxOutputVolumePercent.HasValue || (volume.StereoBalancePercent is int bal && bal != 0))
                    && !shutdownToken.IsCancellationRequested
                    && !isDisposed()
                    && shouldContinue?.Invoke() != false)
                {
                    try
                    {
                        ApplyOutputPoliciesForPostSwitch(logger, targetDeviceId, volume.MaxOutputVolumePercent, volume.StereoBalancePercent, opId);
                    }
                    catch (Exception ex)
                    {
                        logger.Warning("AudioDeviceService", () => $"switch-output-policy-failed | opId={opId} error={ex.GetType().Name}", nameof(ExecuteAsync), ex);
                    }
                }
            }
        }

        private static Task ExecuteMutePassAsync(PostSwitchExecutionRequest request, CancellationToken shutdownToken)
        {
            PostSwitchMuteOptions mute = request.Mute;
            bool? recordingMute = mute.Deafen ? true : mute.PreserveEndpointMute ? null : mute.MuteInput;
            bool? playbackMute = mute.Deafen ? true : mute.PreserveEndpointMute ? null : mute.MuteOutput;
            if (mute.RunMuteApplyWorkAsync != null && !mute.Deafen && mute.CanRestorePlaybackMute?.Invoke() == false) playbackMute = null;
            if (mute.ResolveMuteOverride != null)
            {
                recordingMute = mute.ResolveMuteOverride(false, recordingMute);
                playbackMute = mute.ResolveMuteOverride(true, playbackMute);
            }
            if (mute.IsPlaybackMuteIntentCurrent?.Invoke() == false) playbackMute = null;
            if (mute.RunMuteApplyWorkAsync != null)
            {
                return mute.RunMuteApplyWorkAsync(recordingMute, playbackMute, mute.Deafen, shutdownToken);
            }

            ApplyMuteSettingsForPostSwitch(
                request.Logger,
                request.VolumeService,
                request.OpId,
                request.TargetDeviceId,
                request.InputDetectionRole,
                recordingMute,
                playbackMute,
                mute.Deafen,
                request.ShouldContinue,
                mute.RecordingDeviceId,
                mute.CommunicationsDeviceId,
                mute.ResolveMuteOverride,
                mute.CanRestorePlaybackMute,
                mute.IsPlaybackMuteIntentCurrent,
                shutdownToken);
            return Task.CompletedTask;
        }

        private static void ApplyOutputPoliciesForPostSwitch(Logger logger, string targetDeviceId, decimal? maxVolumePercent, int? stereoBalancePercent, string opId)
        {
            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(PostSwitchCoordinator));
            using var localEnumerator = new MMDeviceEnumerator();
            using MMDevice? device = localEnumerator.GetDevice(targetDeviceId);
            if (device == null || !AudioDeviceHelper.TryGetEndpointVolume(logger, device, out var endpointVolume, "post-switch:output-policy"))
            {
                return;
            }

            uint? speakerMask = stereoBalancePercent is int sb && sb != 0
                ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device)
                : null;
            if (maxVolumePercent is decimal cap)
            {
                float currentPercent = Math.Clamp(endpointVolume.MasterVolumeLevelScalar * 100f, 0f, 100f);
                float capPercent = (float)OutputVolumeCapPolicy.NormalizeCap(cap)!.Value;
                if (currentPercent > capPercent + 0.05f)
                {
                    EndpointVolumeOperations.TryApplyEndpointVolume(endpointVolume, capPercent, muteAtZero: false, unmuteAboveZero: false, out _, cap, stereoBalancePercent, speakerMask);
                    logger.Debug("AudioDeviceService", () => $"switch-output-volume-capped | opId={opId} from={currentPercent:F1} cap={capPercent:F1}");
                    return;
                }
            }

            if (stereoBalancePercent is int balance && balance != 0
                && OutputStereoBalancePolicy.TryApplyStereoBalance(endpointVolume, balance, physicalSpeakerMask: speakerMask))
            {
                logger.Debug("AudioDeviceService", () => $"switch-output-stereo-balance-applied | opId={opId} balance={balance}");
            }
        }

        private static void ApplyMuteSettingsForPostSwitch(
            Logger logger,
            VolumeControlService volumeService,
            string opId,
            string targetDeviceId,
            NRole inputDetectionRole,
            bool? muteInput,
            bool? muteOutput,
            bool deafen,
            Func<bool>? shouldContinue,
            string? recordingDeviceId,
            string? communicationsDeviceId,
            Func<bool, bool?, bool?>? resolveMuteOverride,
            Func<bool>? canRestorePlaybackMute,
            Func<bool>? isPlaybackMuteIntentCurrent,
            CancellationToken shutdownToken)
        {
            shutdownToken.ThrowIfCancellationRequested();
            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(PostSwitchCoordinator));

            MMDevice? bgPlaybackDevice = null;
            MMDevice? bgRecordingDevice = null;

            using var localEnumerator = new MMDeviceEnumerator();

            try
            {
                bgPlaybackDevice = localEnumerator.GetDevice(targetDeviceId);
                try
                {
                    if (!string.IsNullOrEmpty(recordingDeviceId))
                    {
                        using MMDevice currentRecording = localEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, inputDetectionRole);
                        if (string.Equals(currentRecording.ID, recordingDeviceId, StringComparison.OrdinalIgnoreCase))
                            bgRecordingDevice = localEnumerator.GetDevice(recordingDeviceId);
                    }
                }
                catch (Exception captureEx)
                {
                    if (logger.IsEnabled(LogLevel.Trace))
                    {
                        logger.Trace("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.PostSkipRecordingEndpoint} | opId={opId} role={inputDetectionRole} reason={captureEx.GetType().Name}");
                    }
                }

                if (shouldContinue?.Invoke() == false)
                {
                    return;
                }

                volumeService.ApplyMuteSettingsDirect(muteInput, muteOutput, deafen, bgPlaybackDevice, bgRecordingDevice, localEnumerator, communicationsDeviceId, shouldContinue, resolveMuteOverride, canRestorePlaybackMute, isPlaybackMuteIntentCurrent);
            }
            finally
            {
                bgPlaybackDevice?.Dispose();
                bgRecordingDevice?.Dispose();
            }
        }
    }
}
