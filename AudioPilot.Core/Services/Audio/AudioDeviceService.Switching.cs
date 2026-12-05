using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;
using NDeviceState = NAudio.CoreAudioApi.DeviceState;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Services.Audio
{
    public partial class AudioDeviceService
    {
        public async ValueTask<(bool Success, string? DeviceName)> SwitchAudioDeviceAsync(
            string targetId,
            bool muteMic,
            bool muteSound,
            bool deafen,
            bool preserveAudioLevels,
            bool restoreMasterVolume = true,
            bool restoreMicVolume = true,
            string? opId = null,
            bool preserveEndpointMute = false,
            IReadOnlyList<NRole>? roles = null,
            Action? onAssignmentChanged = null,
            string? currentDefaultDeviceId = null,
            CancellationToken cancellationToken = default)
        {
            using var trace = OperationTrace.Start("switch-output", _logger, OperationTrace.CurrentId ?? opId);
            trace.Complete("failed");
            string op = string.IsNullOrWhiteSpace(opId) ? trace.Id : opId;
            Stopwatch switchStopwatch = Stopwatch.StartNew();

            if (_disposed)
            {
                if (_logger.IsEnabled(LogLevel.Warning))
                    _logger.Warning("AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={op} reason=service-disposed");
                return (false, null);
            }

            if (_sessionService != null)
                _ = _sessionService.StartCleanupTaskAsync();

            ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

            CancellationToken shutdownToken;
            CancellationTokenSource? switchLifetime = null;
            try
            {
                shutdownToken = _backgroundWorkCts.Token;
                switchLifetime = cancellationToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, cancellationToken)
                    : null;
                if (!await _switchExecutionCoordinator.TryEnterOutputAsync(switchLifetime?.Token ?? default))
                {
                    switchLifetime?.Dispose();
                    _logger.Debug("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Skip} | opId={op} reason=in-progress");
                    return (false, null);
                }
            }
            catch (ObjectDisposedException) when (_disposed)
            {
                switchLifetime?.Dispose();
                if (_logger.IsEnabled(LogLevel.Warning))
                    _logger.Warning("AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={op} reason=service-disposed");
                return (false, null);
            }
            catch
            {
                switchLifetime?.Dispose();
                throw;
            }

            using var switchLifetimeScope = switchLifetime;
            CancellationToken switchToken = switchLifetime?.Token ?? shutdownToken;

            long restorationGeneration = 0;
            bool restorationBegun = false;
            bool restorationHandedOff = false;
            Task<SessionVolumeSnapshot>? snapshotTask = null;
            bool snapshotTaskObservedOrHandedOff = false;
            EndpointStatePreservationGuard? stateGuard = null;

            try
            {
                switchToken.ThrowIfCancellationRequested();

                string targetDeviceId;
                string targetDeviceName;

                _enumeratorLock.EnterReadLock();
                try
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    using MMDevice? targetDevice = _enumerator.GetDevice(targetId);

                    if (targetDevice == null)
                    {
                        _logger.Info("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Skip} | opId={op} reason=target-unavailable");
                        return (false, null);
                    }

                    if (targetDevice.State != NDeviceState.Active || targetDevice.DataFlow != DataFlow.Render)
                    {
                        _logger.Info("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Skip} | opId={op} reason=target-not-active-output state={targetDevice.State}");
                        return (false, null);
                    }

                    targetDeviceId = targetDevice.ID;
                    targetDeviceName = targetDevice.FriendlyName;
                }
                finally
                {
                    _enumeratorLock.ExitReadLock();
                }

                if (string.IsNullOrEmpty(targetDeviceId))
                {
                    if (_logger.IsEnabled(LogLevel.Error))
                        _logger.Error("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={op} reason=target-id-empty");
                    return (false, null);
                }

                long outputSwitchRevision = Interlocked.Increment(ref _outputSwitchRevision);
                restorationGeneration = _volumeService.BeginPostSwitchRestoration(preserveAudioLevels);
                restorationBegun = true;

                var outputRoles = roles?.ToArray() ?? GetConfiguredOutputRolesSnapshot();
                var inputRoles = GetConfiguredInputRolesSnapshot();
                var outputDetectionRole = ResolveDetectionRole(outputRoles, NRole.Multimedia);
                var inputDetectionRole = ResolveDetectionRole(inputRoles, NRole.Console);
                bool keepMuteState = KeepMuteStateWhenSwitching && !preserveEndpointMute;
                string? recordingDeviceId = null;
                string? communicationsDeviceId = outputRoles.Contains(NRole.Communications)
                    ? targetDeviceId
                    : null;
                try
                {
                    if ((preserveAudioLevels && restoreMicVolume) || deafen
                        || (!preserveEndpointMute && (muteMic || muteSound || keepMuteState)))
                        recordingDeviceId = DeviceRoleSwitchEngine.ReadDefaultDeviceId(GetDefaultRecordingDeviceId, inputDetectionRole);
                    if (deafen || muteSound)
                        communicationsDeviceId ??= DeviceRoleSwitchEngine.ReadDefaultDeviceId(GetDefaultPlaybackDeviceId, NRole.Communications);
                }
                catch (Exception ex)
                {
                    _logger.Debug("AudioDeviceService", () => $"post-switch-mute-target-unavailable | opId={op} reason={ex.GetType().Name}");
                }

                if (_logger.IsEnabled(LogLevel.Info))
                    _logger.Info("AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Start} | opId={op} muteMic={muteMic} muteSound={muteSound} deafen={deafen} preserveAudioLevels={preserveAudioLevels} keepMuteState={keepMuteState}");

                string? sourcePlaybackDeviceId = preserveAudioLevels || keepMuteState
                    ? !string.IsNullOrWhiteSpace(currentDefaultDeviceId)
                        ? currentDefaultDeviceId
                        : DeviceRoleSwitchEngine.ReadDefaultDeviceId(GetDefaultPlaybackDeviceId, outputDetectionRole)
                    : null;
                long playbackMuteRevision = Interlocked.Read(ref _playbackMuteRevision);
                long microphoneMuteRevision = Interlocked.Read(ref _microphoneMuteRevision);
                bool needStateGuard = (preserveAudioLevels && restoreMasterVolume) || keepMuteState || muteSound || deafen;
                bool? sourceMuted = null;
                if (needStateGuard || keepMuteState)
                {
                    (stateGuard, sourceMuted) = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                    {
                        _ = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? workerEnumerator);
                        EndpointStatePreservationGuard? capturedGuard = needStateGuard
                            ? EndpointStatePreservationGuard.Capture(targetDeviceId, _logger, workerEnumerator)
                            : null;
                        bool? capturedSourceMuted = keepMuteState
                            ? _volumeService.CaptureEndpointMuteForDeviceId(sourcePlaybackDeviceId, workerEnumerator)
                            : null;
                        return (capturedGuard, capturedSourceMuted);
                    }, switchToken);
                }
                bool? playbackMute = PostSwitchCoordinator.ResolveSwitchMuteState(keepMuteState, sourceMuted, muteSound);
                if (preserveAudioLevels)
                {
                    if (string.IsNullOrWhiteSpace(sourcePlaybackDeviceId))
                    {
                        _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.SnapshotCaptured} | opId={op} result=skipped reason=source-unavailable role={outputDetectionRole}");
                    }
                    else
                    {
                        string capturedSourcePlaybackDeviceId = sourcePlaybackDeviceId;
                        snapshotTask = QueueVolumeSnapshotCapture(() =>
                        {
                            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(SwitchAudioDeviceAsync));
                            return _volumeService.CapturePlaybackSessionVolumesForDeviceId(capturedSourcePlaybackDeviceId);
                        });
                    }
                }

                SessionVolumeSnapshot? snapshot = null;
                if (snapshotTask is { IsCompletedSuccessfully: true })
                {
                    snapshot = snapshotTask.Result;
                    snapshotTaskObservedOrHandedOff = true;
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        int sessionCount = snapshot.ByPid.Count + snapshot.ByName.Count;
                        _logger.Debug("AudioDeviceService",
                            () => $"{AppConstants.Audio.LogEvents.OutputSwitch.SnapshotCaptured} | opId={op} sessionCount={sessionCount}");
                    }
                }

                double preRoleSwitchMs = switchStopwatch.Elapsed.TotalMilliseconds;
                bool snapshotReadyBeforeSwitch = snapshotTask?.IsCompletedSuccessfully ?? false;
                double roleSwitchStartMs = switchStopwatch.Elapsed.TotalMilliseconds;

                bool switched = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
                    targetDeviceId,
                    outputRoles,
                    ApplyConfiguredRole,
                    GetDefaultPlaybackDeviceId,
                    _logger,
                    op,
                    nameof(SwitchAudioDeviceAsync),
                    onAssignmentChanged,
                    applyRolesBatch: ApplyConfiguredRoles,
                    createDefaultReaderScope: CreateRenderDefaultReaderScope,
                    cancellationToken: switchToken);

                double roleSwitchDurationMs = switchStopwatch.Elapsed.TotalMilliseconds - roleSwitchStartMs;
                double setupDurationMs = preRoleSwitchMs;

                if (!switched)
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.Debug(
                            "AudioDeviceService",
                            () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Phases} | opId={op} snapshotReadyBeforeSwitch={snapshotReadyBeforeSwitch} setupMs={setupDurationMs:F1} roleSwitchMs={roleSwitchDurationMs:F1} finalizeMs=0.0 totalMs={switchStopwatch.Elapsed.TotalMilliseconds:F1} result=verify-failed");
                    }

                    if (_logger.IsEnabled(LogLevel.Warning))
                        _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={op} reason=verify-failed-after-retries");
                    return (false, null);
                }

                if (_logger.IsEnabled(LogLevel.Info))
                    _logger.Info("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Confirmed} | opId={op}");

                var capturedSnapshot = snapshot;
                var capturedSnapshotTask = snapshotTask;
                var capturedTargetDeviceId = targetDeviceId;
                var capturedPreserveAudioLevels = preserveAudioLevels;
                bool? capturedMuteMic = muteMic ? true : null;
                var capturedMuteSound = playbackMute;
                var capturedDeafen = deafen;
                var capturedInputDetectionRole = inputDetectionRole;

                bool postSwitchQueued = false;
                EndpointStatePreservationGuard? capturedStateGuard = stateGuard;
                stateGuard = null;
                bool? ResolvePostSwitchMute(bool playback, bool? muted)
                {
                    if (!playback && microphoneMuteRevision != Interlocked.Read(ref _microphoneMuteRevision)) muted = null;
                    var resolve = ResolveSwitchMuteOverride;
                    return resolve != null ? resolve(playback, muted) : muted;
                }
                Task postSwitchCompletion = PostSwitchCoordinator.RunTrackedAsync(async shutdownToken =>
                {
                    bool snapshotRegistered = false;
                    try
                    {
                        ComThreadingHelper.ThrowIfComInitializationFailed(nameof(SwitchAudioDeviceAsync));
                        using var verificationEnumerator = new MMDeviceEnumerator();
                        string? ReadOutputRole(NRole role)
                        {
                            using MMDevice device = verificationEnumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
                            return device.ID;
                        }
                        bool ShouldContinue() => !_disposed && !shutdownToken.IsCancellationRequested
                            && outputSwitchRevision == Volatile.Read(ref _outputSwitchRevision)
                            && outputRoles.All(role => string.Equals(DeviceRoleSwitchEngine.ReadDefaultDeviceId(ReadOutputRole, role), capturedTargetDeviceId, StringComparison.OrdinalIgnoreCase));
                        await PostSwitchCoordinator.ExecuteAsync(
                            () => _disposed,
                            _logger,
                            _volumeService,
                            op,
                            capturedTargetDeviceId,
                            capturedInputDetectionRole,
                            capturedMuteMic,
                            capturedMuteSound,
                            capturedDeafen,
                            capturedPreserveAudioLevels,
                            restoreMasterVolume,
                            restoreMicVolume,
                            capturedSnapshot,
                            shutdownToken,
                            shouldContinue: ShouldContinue,
                            recordingDeviceId: recordingDeviceId,
                            communicationsDeviceId: deafen || muteSound || ResolveSwitchMuteOverride != null ? communicationsDeviceId : null,
                            preserveEndpointMute: preserveEndpointMute,
                            resolveMuteOverride: ResolvePostSwitchMute,
                            canRestoreMasterVolume: () => capturedStateGuard?.CanRestore() ?? false,
                            canRestorePlaybackMute: () => capturedStateGuard?.CanRestoreMute() ?? false,
                            isPlaybackMuteIntentCurrent: () => playbackMuteRevision == Interlocked.Read(ref _playbackMuteRevision)
                                || ResolveSwitchMuteOverride?.Invoke(true, null) == true,
                            snapshotTask: capturedSnapshotTask,
                            registerSnapshot: snapshot => snapshotRegistered = _volumeService.RegisterPostSwitchSnapshot(snapshot, capturedTargetDeviceId, restorationGeneration),
                            prepareSessionMonitoringAsync: _sessionMonitoringFacade.PreparePlaybackRestorationAsync);
                    }
                    catch (Exception ex)
                    {
                        if (_logger.IsEnabled(LogLevel.Warning))
                            _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.PostFailed} | opId={op}", nameof(SwitchAudioDeviceAsync), ex);
                    }
                    finally
                    {
                        if (!snapshotRegistered) _volumeService.EndPostSwitchRestoration(restorationGeneration);
                    }
                }, work => postSwitchQueued = TryRunBackgroundWork(work, nameof(SwitchAudioDeviceAsync)), shutdownToken, capturedStateGuard);
                restorationHandedOff = postSwitchQueued;

                if (capturedSnapshotTask != null && capturedSnapshot == null)
                {
                    snapshotTaskObservedOrHandedOff = postSwitchQueued;
                }
                if (AwaitPostSwitchCompletion) await postSwitchCompletion;
                else ObserveDetachedTask(postSwitchCompletion, $"{nameof(SwitchAudioDeviceAsync)}:post-switch");

                double finalizeDurationMs = switchStopwatch.Elapsed.TotalMilliseconds - (preRoleSwitchMs + roleSwitchDurationMs);

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug(
                        "AudioDeviceService",
                        () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Phases} | opId={op} snapshotReadyBeforeSwitch={snapshotReadyBeforeSwitch} setupMs={setupDurationMs:F1} roleSwitchMs={roleSwitchDurationMs:F1} finalizeMs={finalizeDurationMs:F1} totalMs={switchStopwatch.Elapsed.TotalMilliseconds:F1} result=success");
                }

                if (_logger.IsEnabled(LogLevel.Info))
                    _logger.Info("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Success} | opId={op} target={LogPrivacy.Device(targetDeviceName)} durationMs={switchStopwatch.Elapsed.TotalMilliseconds:F1} preserveAudioLevels={preserveAudioLevels}");
                trace.Complete();
                return (true, targetDeviceName);
            }
            catch (OperationCanceledException) when (_disposed || switchToken.IsCancellationRequested)
            {
                trace.Complete("cancelled");
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Skip} | opId={op} reason=switch-canceled");
                }

                return (false, null);
            }
            catch (COMException ex)
            {
                AudioDeviceHelper.LogComException(_logger, nameof(SwitchAudioDeviceAsync), ex);
                return (false, null);
            }
            catch (Exception ex)
            {
                AudioDeviceHelper.LogException(_logger, nameof(SwitchAudioDeviceAsync), ex);
                return (false, null);
            }
            finally
            {
                if (restorationBegun && !restorationHandedOff) _volumeService.EndPostSwitchRestoration(restorationGeneration);
                if (snapshotTask != null && !snapshotTaskObservedOrHandedOff)
                {
                    ObserveDetachedTask(snapshotTask, $"{nameof(SwitchAudioDeviceAsync)}:snapshot");
                }

                try { stateGuard?.Dispose(); }
                finally { CompleteOutputSwitchAttempt(); }
            }
        }

        private static (IDisposable Scope, Func<NRole, string?> ReadDefault) CreateRenderDefaultReaderScope()
            => CreateDefaultReaderScope(DataFlow.Render);

        private static (IDisposable Scope, Func<NRole, string?> ReadDefault) CreateCaptureDefaultReaderScope()
            => CreateDefaultReaderScope(DataFlow.Capture);

        private static (IDisposable Scope, Func<NRole, string?> ReadDefault) CreateDefaultReaderScope(DataFlow flow)
        {
            var enumerator = new MMDeviceEnumerator();
            string? ReadDefault(NRole role)
            {
                using MMDevice device = enumerator.GetDefaultAudioEndpoint(flow, role);
                return device.ID;
            }

            return (enumerator, ReadDefault);
        }

        private void CompleteOutputSwitchAttempt()
        {
            _switchExecutionCoordinator.ReleaseOutput();

            QueueOutputSwitchCompletionSessionMonitoringUpdate();
        }

        private void QueueOutputSwitchCompletionSessionMonitoringUpdate()
        {
            RunBackgroundWork(
                _ =>
                {
                    _outputSwitchCompletionSessionMonitoringUpdate();
                    return Task.CompletedTask;
                },
                nameof(UpdateSessionMonitoring));
        }

        internal ValueTask<ProcessAudioDeviceSwitchResult> SwitchApplicationOutputDeviceDetailedAsync(
            uint processId,
            string targetDeviceId,
            string targetDeviceName,
            string? opId = null,
            bool detectChange = false)
        {
            _ = targetDeviceName;

            return SwitchApplicationDeviceDetailedAsync(
                processId,
                targetDeviceId,
                DataFlow.Render,
                TryGetPlaybackDeviceById,
                GetConfiguredOutputRolesSnapshot,
                "app-process-output",
                nameof(SwitchApplicationOutputDeviceAsync),
                opId, detectChange);
        }

        public async ValueTask<(bool Success, string? DeviceName)> SwitchApplicationOutputDeviceAsync(
            uint processId,
            string targetDeviceId,
            string targetDeviceName,
            string? opId = null)
        {
            ProcessAudioDeviceSwitchResult result = await SwitchApplicationOutputDeviceDetailedAsync(processId, targetDeviceId, targetDeviceName, opId);
            return (result.Success, result.DeviceName);
        }

        internal ValueTask<ProcessAudioDeviceSwitchResult> SwitchApplicationInputDeviceDetailedAsync(
            uint processId,
            string targetDeviceId,
            string targetDeviceName,
            string? opId = null,
            bool detectChange = false)
        {
            _ = targetDeviceName;

            return SwitchApplicationDeviceDetailedAsync(
                processId,
                targetDeviceId,
                DataFlow.Capture,
                TryGetCaptureDeviceById,
                GetConfiguredInputRolesSnapshot,
                "app-process-input",
                nameof(SwitchApplicationInputDeviceAsync),
                opId, detectChange);
        }

        public async ValueTask<(bool Success, string? DeviceName)> SwitchApplicationInputDeviceAsync(
            uint processId,
            string targetDeviceId,
            string targetDeviceName,
            string? opId = null)
        {
            ProcessAudioDeviceSwitchResult result = await SwitchApplicationInputDeviceDetailedAsync(processId, targetDeviceId, targetDeviceName, opId);
            return (result.Success, result.DeviceName);
        }

        private ValueTask<ProcessAudioDeviceSwitchResult> SwitchApplicationDeviceDetailedAsync(
            uint processId,
            string targetDeviceId,
            DataFlow flow,
            Func<string, MMDevice?> resolveTargetDevice,
            Func<NRole[]> getRoles,
            string logScope,
            string operationName,
            string? opId,
            bool detectChange)
        {
            string op = string.IsNullOrWhiteSpace(opId) ? "none" : opId;

            if (_disposed || processId == 0 || string.IsNullOrWhiteSpace(targetDeviceId))
            {
                return ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Failed, null));
            }

            MMDevice? targetDevice = null;
            try
            {
                targetDevice = resolveTargetDevice(targetDeviceId);
                if (targetDevice == null || targetDevice.State != NDeviceState.Active)
                {
                    _logger.Info("AudioDeviceService", () => $"{logScope}-skip | opId={op} reason=target-not-active targetId={LogPrivacy.Id(targetDeviceId)}");
                    return ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Failed, null));
                }

                ProcessAudioDeviceSwitchResult result = _processRoutingHelper.ApplyProcessDeviceRouting(
                    processId,
                    flow,
                    targetDevice.ID,
                    targetDevice.FriendlyName,
                    getRoles,
                    logScope,
                    operationName,
                    op,
                    (scope, currentOp) => ShouldLogDeferredProcessAudio(scope, currentOp, out int occurrence) ? occurrence : null,
                    ResetDeferredProcessAudioLogCount,
                    detectChange);

                NotifyApplicationRoutingChanged(flow);
                return ValueTask.FromResult(result);
            }
            catch (Exception ex)
            {
                _logger.Error("AudioDeviceService", () => $"{logScope}-failed | opId={op}", operationName, ex);
                return ValueTask.FromResult(new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.Failed, null));
            }
            finally
            {
                targetDevice?.Dispose();
            }
        }

        internal bool TryResetApplicationDeviceRouting(uint processId, bool resetOutput, bool resetInput, string? opId = null)
        {
            string op = string.IsNullOrWhiteSpace(opId) ? "none" : opId;
            if (_disposed || processId == 0 || (!resetOutput && !resetInput))
            {
                return false;
            }

            bool success = true;

            if (resetOutput)
            {
                success &= TryResetApplicationDeviceRoutingFlow(processId, DataFlow.Render, GetConfiguredOutputRolesSnapshot(), "app-process-output-reset", op);
            }

            if (resetInput)
            {
                success &= TryResetApplicationDeviceRoutingFlow(processId, DataFlow.Capture, GetConfiguredInputRolesSnapshot(), "app-process-input-reset", op);
            }

            return success;
        }

        internal PerAppAudioRoutingResetResult ResetAllPerAppAudioRouting()
        {
            return ResetAllPerAppAudioRoutingAsync().GetAwaiter().GetResult();
        }

        internal Task<PerAppAudioRoutingResetResult> ResetAllPerAppAudioRoutingAsync(CancellationToken cancellationToken = default)
        {
            lock (_disposeSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                var completion = new TaskCompletionSource<PerAppAudioRoutingResetResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool queued = TryRunBackgroundWork(shutdownToken =>
                {
                    try
                    {
                        shutdownToken.ThrowIfCancellationRequested();
                        cancellationToken.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        var result = _perAppAudioRoutingResetter.TryResetAll();
                        NotifyApplicationRoutingChanged(DataFlow.All);
                        completion.TrySetResult(result);
                    }
                    catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    return Task.CompletedTask;
                }, nameof(ResetAllPerAppAudioRoutingAsync));

                if (!queued) completion.TrySetResult(new PerAppAudioRoutingResetResult(Success: false, HadAssignments: false));
                return completion.Task;
            }
        }

        private bool TryResetApplicationDeviceRoutingFlow(uint processId, DataFlow flow, IReadOnlyList<NRole> roles, string logScope, string op)
        {
            bool result = _processRoutingHelper.TryResetProcessDeviceRouting(processId, flow, roles, logScope, op, nameof(TryResetApplicationDeviceRouting));
            NotifyApplicationRoutingChanged(flow);
            return result;
        }

        public async ValueTask<(bool Success, string? DeviceName)> SwitchInputDeviceToAsync(
            string targetDeviceId,
            string targetDeviceName,
            bool preserveAudioLevels,
            Action<OverlayDeviceKind, string, string>? showOverlay,
            string? opId = null,
            IReadOnlyList<NRole>? roles = null,
            bool preserveEndpointMute = false,
            Action? onAssignmentChanged = null,
            string? currentDefaultDeviceId = null,
            CancellationToken cancellationToken = default)
        {
            using var trace = OperationTrace.Start("switch-input", _logger, OperationTrace.CurrentId ?? opId);
            trace.Complete("failed");
            string op = string.IsNullOrWhiteSpace(opId) ? trace.Id : opId;

            if (_disposed)
            {
                _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op} reason=service-disposed");
                return (false, null);
            }

            CancellationToken shutdownToken;
            CancellationTokenSource? switchLifetime = null;
            try
            {
                shutdownToken = _backgroundWorkCts.Token;
                switchLifetime = cancellationToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, cancellationToken)
                    : null;
                if (!await _switchExecutionCoordinator.TryEnterInputAsync(switchLifetime?.Token ?? default))
                {
                    switchLifetime?.Dispose();
                    _logger.Debug("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Skip} | opId={op} reason=in-progress");
                    return (false, null);
                }
            }
            catch (ObjectDisposedException) when (_disposed)
            {
                switchLifetime?.Dispose();
                _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op} reason=service-disposed");
                return (false, null);
            }
            catch
            {
                switchLifetime?.Dispose();
                throw;
            }

            using var switchLifetimeScope = switchLifetime;
            CancellationToken switchToken = switchLifetime?.Token ?? shutdownToken;

            Task<SessionVolumeSnapshot>? snapshotTask = null;
            bool snapshotTaskObservedOrHandedOff = false;
            long inputSwitchRevision = Interlocked.Increment(ref _inputSwitchRevision);
            EndpointStatePreservationGuard? stateGuard = null;

            try
            {
                switchToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(targetDeviceId))
                {
                    _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op} reason=target-empty");
                    return (false, null);
                }

                MMDevice? targetDevice = null;

                try
                {
                    targetDevice = TryGetCaptureDeviceById(targetDeviceId);
                    if (targetDevice == null || targetDevice.State != NDeviceState.Active)
                    {
                        _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op} reason=target-not-active targetId={LogPrivacy.Id(targetDeviceId)}");
                        showOverlay?.Invoke(OverlayDeviceKind.Error, "Failed to switch input device", targetDeviceName);
                        return (false, null);
                    }

                    string targetName = targetDevice.FriendlyName;
                    var inputRoles = roles?.ToArray() ?? GetConfiguredInputRolesSnapshot();
                    NRole inputDetectionRole = ResolveDetectionRole(inputRoles, NRole.Console);
                    bool keepMuteState = KeepMuteStateWhenSwitching && !preserveEndpointMute;
                    long microphoneMuteRevision = Interlocked.Read(ref _microphoneMuteRevision);
                    string? sourceRecordingDeviceId = null;
                    if (preserveAudioLevels || keepMuteState)
                    {
                        if (!string.IsNullOrWhiteSpace(currentDefaultDeviceId))
                        {
                            sourceRecordingDeviceId = currentDefaultDeviceId;
                        }
                        else
                        {
                            using MMDevice? currentDefault = GetDefaultRecordingDevice(inputDetectionRole);
                            sourceRecordingDeviceId = currentDefault?.ID
                                ?? DeviceRoleSwitchEngine.ReadDefaultDeviceId(GetDefaultRecordingDeviceId, inputDetectionRole);
                        }
                    }
                    bool? inputMute = null;
                    if (keepMuteState || preserveAudioLevels || ResolveSwitchMuteOverride != null)
                    {
                        (inputMute, stateGuard) = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                        {
                            _ = ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? workerEnumerator);
                            bool? capturedMute = keepMuteState
                                ? _volumeService.CaptureEndpointMuteForDeviceId(sourceRecordingDeviceId, workerEnumerator)
                                : null;
                            if (ResolveSwitchMuteOverride != null) capturedMute = ResolveSwitchMuteOverride(false, capturedMute);
                            EndpointStatePreservationGuard? capturedGuard = preserveAudioLevels || capturedMute.HasValue
                                ? EndpointStatePreservationGuard.Capture(targetDeviceId, _logger, workerEnumerator)
                                : null;
                            return (capturedMute, capturedGuard);
                        }, switchToken);
                    }
                    if (preserveAudioLevels)
                    {
                        if (!string.IsNullOrWhiteSpace(sourceRecordingDeviceId))
                        {
                            string capturedSourceRecordingDeviceId = sourceRecordingDeviceId;
                            snapshotTask = QueueVolumeSnapshotCapture(() =>
                            {
                                ComThreadingHelper.ThrowIfComInitializationFailed(nameof(SwitchInputDeviceToAsync));
                                return _volumeService.CaptureRecordingEndpointVolumeForDeviceId(capturedSourceRecordingDeviceId);
                            });
                        }
                    }

                    bool success = await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
                        targetDeviceId,
                        targetName,
                        inputRoles,
                        ApplyConfiguredRole,
                        GetDefaultRecordingDeviceId,
                        _logger,
                        op,
                        nameof(SwitchInputDeviceToAsync),
                        emitVerifyRetryWarning: false,
                        traceComRetry: true,
                        onAssignmentChanged,
                        applyRolesBatch: ApplyConfiguredRoles,
                        createDefaultReaderScope: CreateCaptureDefaultReaderScope,
                        cancellationToken: switchToken);

                    if (success)
                    {
                        if (snapshotTask != null || inputMute.HasValue || ResolveSwitchMuteOverride?.Invoke(false, null) == true)
                        {
                            bool postSwitchQueued = false;
                            EndpointStatePreservationGuard? capturedStateGuard = stateGuard;
                            stateGuard = null;
                            Task postSwitchCompletion = PostSwitchCoordinator.RunTrackedAsync(async shutdownToken =>
                            {
                                ComThreadingHelper.ThrowIfComInitializationFailed(nameof(SwitchInputDeviceToAsync));
                                using var verificationEnumerator = new MMDeviceEnumerator();
                                string? ReadInputRole(NRole role)
                                {
                                    using MMDevice device = verificationEnumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                                    return device.ID;
                                }
                                try
                                {
                                    await PostSwitchCoordinator.RestoreInputStateAsync(
                                        snapshotTask,
                                        targetDeviceId,
                                        (id, level, muted) => ApplyRestoredInputState(id, level, muted,
                                            () => capturedStateGuard?.CanRestoreMute() ?? false,
                                            () => microphoneMuteRevision == Interlocked.Read(ref _microphoneMuteRevision)),
                                        () => !_disposed && inputSwitchRevision == Volatile.Read(ref _inputSwitchRevision)
                                            && inputRoles.All(role => string.Equals(DeviceRoleSwitchEngine.ReadDefaultDeviceId(ReadInputRole, role), targetDeviceId, StringComparison.OrdinalIgnoreCase)),
                                        shutdownToken,
                                        inputMute,
                                        () => capturedStateGuard?.CanRestore() ?? false,
                                        () => microphoneMuteRevision == Interlocked.Read(ref _microphoneMuteRevision)
                                            && (capturedStateGuard?.CanRestoreMute() ?? false),
                                        ResolveSwitchMuteOverride);
                                }
                                catch (Exception ex)
                                {
                                    if (_logger.IsEnabled(LogLevel.Warning))
                                        _logger.Warning("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.PostFailed} | opId={op}", nameof(SwitchInputDeviceToAsync), ex);
                                }
                            }, work => postSwitchQueued = TryRunBackgroundWork(work, nameof(SwitchInputDeviceToAsync)), shutdownToken, capturedStateGuard);
                            snapshotTaskObservedOrHandedOff = postSwitchQueued;
                            if (AwaitPostSwitchCompletion) await postSwitchCompletion;
                            else ObserveDetachedTask(postSwitchCompletion, $"{nameof(SwitchInputDeviceToAsync)}:post-switch");
                        }

                        _logger.Info("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Success} | opId={op} target={LogPrivacy.Device(targetName)} preserveAudioLevels={preserveAudioLevels} keepMuteState={keepMuteState}");
                        showOverlay?.Invoke(OverlayDeviceKind.Input, "Switched input device", targetName);
                        trace.Complete();
                        return (true, targetName);
                    }

                    _logger.Error("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op} reason=verify-failed-after-retries attempts={RuntimeTuningConfig.SwitchMaxRetries}");
                    showOverlay?.Invoke(OverlayDeviceKind.Error, "Failed to switch input device", "");
                    return (false, null);
                }
                finally
                {
                    targetDevice?.Dispose();
                }
            }
            catch (OperationCanceledException) when (_disposed || switchToken.IsCancellationRequested)
            {
                trace.Complete("cancelled");
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Skip} | opId={op} reason=switch-canceled");
                }

                return (false, null);
            }
            catch (Exception ex)
            {
                _logger.Error("AudioDeviceService", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={op}", nameof(SwitchInputDeviceToAsync), ex);
                showOverlay?.Invoke(OverlayDeviceKind.Error, "Failed to switch input device", "");
                return (false, null);
            }
            finally
            {
                if (snapshotTask != null && !snapshotTaskObservedOrHandedOff)
                {
                    ObserveDetachedTask(snapshotTask, $"{nameof(SwitchInputDeviceToAsync)}:snapshot");
                }

                try { stateGuard?.Dispose(); }
                finally { _switchExecutionCoordinator.ReleaseInput(); }
            }
        }

        private void ApplyRestoredInputState(string targetDeviceId, float? volumePercent, bool? muted,
            Func<bool>? canRestoreMute = null, Func<bool>? isMuteIntentCurrent = null)
        {
            ComThreadingHelper.ThrowIfComInitializationFailed(nameof(ApplyRestoredInputState));
            using MMDevice? targetDevice = TryGetCaptureDeviceById(targetDeviceId);
            if (targetDevice == null || targetDevice.State != NDeviceState.Active ||
                !AudioDeviceHelper.TryGetEndpointVolume(_logger, targetDevice, out AudioEndpointVolume? volume, nameof(ApplyRestoredInputState)))
            {
                throw new InvalidOperationException("The switched input endpoint is unavailable for state restoration.");
            }

            if (muted.HasValue)
            {
                if (canRestoreMute?.Invoke() == false || isMuteIntentCurrent?.Invoke() == false) muted = null;
            }
            if (ResolveSwitchMuteOverride != null) muted = ResolveSwitchMuteOverride(false, muted);
            if (muted.HasValue) volume.Mute = muted.Value;
            if (volumePercent.HasValue) volume.MasterVolumeLevelScalar = volumePercent.Value / 100f;
        }

        /// <summary>Keeps native capture owned until it finishes, even when its restoration waiter is canceled.</summary>
        internal Task<SessionVolumeSnapshot> QueueVolumeSnapshotCapture(Func<SessionVolumeSnapshot> capture)
        {
            lock (_disposeSync)
            {
                var completion = new TaskCompletionSource<SessionVolumeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool queued = TryRunBackgroundWork(token =>
                {
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        ObjectDisposedException.ThrowIf(_disposed, this);
                        completion.TrySetResult(capture());
                    }
                    catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                        _ = completion.Task.Exception;
                    }
                    return Task.CompletedTask;
                }, nameof(QueueVolumeSnapshotCapture));
                if (!queued)
                {
                    completion.TrySetException(new InvalidOperationException("Audio level capture could not be queued."));
                    _ = completion.Task.Exception;
                }
                return completion.Task;
            }
        }
    }
}
