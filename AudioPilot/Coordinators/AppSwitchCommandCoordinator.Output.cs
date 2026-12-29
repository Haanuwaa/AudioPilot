using AudioPilot.Constants;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Coordinators
{
    internal sealed partial class AppSwitchCommandCoordinator
    {
        public async ValueTask<bool> SwitchOutputAsync(
            IReadOnlyList<CycleDevice> configuredCycle,
            bool muteInput,
            bool muteOutput,
            bool deafen,
            bool preserveAudioLevels,
            bool reverse,
            BluetoothReconnectOptions reconnectOptions,
            Action<string> schedulePostSwitchRefresh,
            Action showOutputCycleMissingWarning,
            Action showOutputSwitchFailureWarning,
            Func<bool>? canAdmit = null)
        {
            if (IsLifetimeCancellationRequested() || canAdmit?.Invoke() == false) return false;
            string opId = Guid.NewGuid().ToString("N")[..8];
            using var trace = AudioPilot.Logging.OperationTrace.Attach(AudioPilot.Logging.OperationTrace.CurrentId ?? opId);

            if (configuredCycle.Count == 0)
            {
                _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={opId} reason=empty-cycle");
                showOutputCycleMissingWarning();
                return false;
            }

            if (!_requestCoordinator.TryBeginOutputSwitchRequest(opId, out AppSwitchRequestRejectionReason rejectionReason))
            {
                if (rejectionReason is AppSwitchRequestRejectionReason.InProgress or AppSwitchRequestRejectionReason.Debounced)
                {
                    if (rejectionReason == AppSwitchRequestRejectionReason.InProgress)
                    {
                        string? reconnectDeviceName = _outputIntentTracker.GetReconnectOverlayDeviceName();
                        if (!string.IsNullOrWhiteSpace(reconnectDeviceName))
                        {
                            _overlay.Show(OverlayDeviceKind.Output, "Reconnecting output device", reconnectDeviceName);
                        }
                        using MMDevice? currentDevice = _audio.TryGetDefaultPlaybackDevice();
                        if (currentDevice != null && _outputIntentTracker.DoesRequestedTargetMatchActiveTarget(configuredCycle, currentDevice.ID, reverse))
                        {
                            return false;
                        }
                    }

                    TryQueueOutputCoalescedRetry(
                        configuredCycle,
                        muteInput,
                        muteOutput,
                        deafen,
                        preserveAudioLevels,
                        reverse,
                        reconnectOptions,
                        schedulePostSwitchRefresh,
                        showOutputSwitchFailureWarning,
                        rejectionReason,
                        opId, canAdmit);
                }

                return false;
            }

            try
            {
                if (IsLifetimeCancellationRequested() || canAdmit?.Invoke() == false) return false;
                return await ExecuteAdmittedOutputSwitchAsync(opId, configuredCycle, muteInput, muteOutput, deafen,
                    preserveAudioLevels, reverse, reconnectOptions, schedulePostSwitchRefresh, showOutputSwitchFailureWarning);
            }
            finally
            {
                _requestCoordinator.EndOutputSwitchRequest();
            }
        }

        private ValueTask<bool> ExecuteAdmittedOutputSwitchAsync(string opId, IReadOnlyList<CycleDevice> configuredCycle,
            bool muteInput, bool muteOutput, bool deafen, bool preserveAudioLevels, bool reverse, BluetoothReconnectOptions reconnectOptions,
            Action<string> schedulePostSwitchRefresh, Action showOutputSwitchFailureWarning)
        {
            _overlay.CancelSwitchHint();
            (int intentVersion, CancellationToken token) = _outputIntentTracker.Begin();
            _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Start} | opId={opId} muteInput={muteInput} muteOutput={muteOutput} deafen={deafen} preserveAudioLevels={preserveAudioLevels} reverse={reverse}");
            return ExecuteSwitchCoreAsync(opId, configuredCycle, reverse, reconnectOptions,
                () => _outputIntentTracker.IsCurrent(intentVersion), CreateOutputSwitchExecutionCallbacks(muteInput, muteOutput, deafen,
                    preserveAudioLevels, schedulePostSwitchRefresh, showOutputSwitchFailureWarning, token), token);
        }

        private static readonly SwitchDescriptor OutputDescriptor = new(
            ReconnectKind: BluetoothReconnectDeviceKind.Output,
            OverlayDeviceKind: OverlayDeviceKind.Output,
            SuccessEventName: AppConstants.Audio.LogEvents.OutputSwitch.Success,
            FailedEventName: AppConstants.Audio.LogEvents.OutputSwitch.Failed,
            SkipEventName: AppConstants.Audio.LogEvents.OutputSwitch.Skip,
            SkipDisconnectedEventName: AppConstants.Audio.LogEvents.OutputSwitch.SkipDisconnected,
            PhasesEventName: AppConstants.Audio.LogEvents.OutputSwitch.Phases,
            SuccessOverlayTitle: "Switched output device",
            FailureOverlayTitle: "Failed to switch output device",
            DisposeTraceDeviceKind: "output",
            SuppressConnectedOverlayForOutput: true);

        private SwitchExecutionCallbacks CreateOutputSwitchExecutionCallbacks(
            bool muteInput,
            bool muteOutput,
            bool deafen,
            bool preserveAudioLevels,
            Action<string> schedulePostSwitchRefresh,
            Action showOutputSwitchFailureWarning,
            CancellationToken operationCancellationToken)
        {
            return new SwitchExecutionCallbacks(
                Devices: new SwitchDeviceOperations(
                    GetCurrentDevice: () => _audio.TryGetDefaultPlaybackDevice(),
                    TryResolveActiveCycleEntry: configured => _audio.TryGetActivePlaybackCycleEntry(configured.Id, configured.Name),
                    GetActiveDevices: () => MaterializeDevices(_audio.GetActivePlaybackDevices()),
                    SwitchDirectAsync: (currentDevice, targetDevice, switchOpId, onAssignmentChanged) => _audio.SwitchAudioDeviceAsync(targetDevice.Id,
                        muteInput, muteOutput, deafen, preserveAudioLevels, opId: switchOpId, onAssignmentChanged: onAssignmentChanged,
                        cancellationToken: operationCancellationToken, currentDefaultDeviceId: currentDevice.ID),
                    SwitchFinalAsync: (currentId, targetDevice, switchOpId) => _audio.SwitchAudioDeviceAsync(targetDevice.Id, muteInput, muteOutput, deafen, preserveAudioLevels, opId: switchOpId, cancellationToken: operationCancellationToken, currentDefaultDeviceId: currentId),
                    IsSwitchSuccess: static (success, deviceName) => success && !string.IsNullOrWhiteSpace(deviceName),
                    ConfirmCurrentDefaultTarget: (deviceId, deviceName) =>
                    {
                        bool confirmed = TryConfirmCurrentDefaultPlaybackTarget(deviceId, deviceName, out string resolvedDeviceName);
                        return (confirmed, resolvedDeviceName);
                    }),
                Reconnect: new SwitchReconnectOperations(
                    RecheckAfterReconnectAttemptAsync: (switchOpId, cycleSnapshot, activeDevices) => RecheckOutputDevicesAfterReconnectAttemptAsync(switchOpId, cycleSnapshot, activeDevices, operationCancellationToken),
                    RecheckAfterReconnectSuccessAsync: (switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName, activeDevices, reconnectResult) =>
                        RecheckOutputDevicesAfterReconnectSuccessAsync(
                            switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName, activeDevices, reconnectResult, operationCancellationToken),
                    ScheduleDeferredAutoSwitch: (switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName) =>
                        TryScheduleDeferredOutputAutoSwitch(
                            switchOpId,
                            cycleSnapshot,
                            pendingDeviceId,
                            pendingDeviceName,
                            muteInput,
                            muteOutput,
                            deafen,
                            preserveAudioLevels,
                            schedulePostSwitchRefresh,
                            showOutputSwitchFailureWarning,
                            operationCancellationToken)),
                Feedback: new SwitchFeedbackCallbacks(
                    OnSwitchSuccess: (switchOpId, deviceName) =>
                    {
                        _overlay.ShowSwitchResult(_audio, OverlayDeviceKind.Output, "Switched output device", deviceName, operationCancellationToken);
                        schedulePostSwitchRefresh(switchOpId);
                    },
                    OnFinalServiceFailure: deviceName =>
                    {
                        _overlay.Show(OverlayDeviceKind.Error, "Failed to switch output device", deviceName);
                        showOutputSwitchFailureWarning();
                    },
                    OnReconnectPendingFailure: deviceName =>
                    {
                        _overlay.Show(OverlayDeviceKind.Error, "Failed to reconnect output device", deviceName);
                        showOutputSwitchFailureWarning();
                    },
                    OnNoConnectedDevices: switchOpId =>
                    {
                        _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={switchOpId} reason=all-configured-disconnected");
                        _overlay.Show(OverlayDeviceKind.Output, "No connected output devices", "Check your configured output cycle");
                    },
                    OnMissingCurrentDevice: switchOpId =>
                    {
                        _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.OutputSwitch.Failed} | opId={switchOpId} reason=no-default-output");
                    },
                    OnConfirmedSingleConnectedSuccess: schedulePostSwitchRefresh,
                    OnReconnectStarted: deviceName => _overlay.Show(OverlayDeviceKind.Output, "Reconnecting output device", deviceName),
                    OnReconnectAttemptProgress: (attempt, maxAttempts, attemptDeviceName) => _overlay.Show(OverlayDeviceKind.Output, $"Reconnecting output device (attempt {attempt}/{maxAttempts})", attemptDeviceName)),
                Descriptor: OutputDescriptor);
        }

        private void ReplaceActivePlaybackDevices(ref List<MMDevice> activeDevices)
        {
            DisposeDevices(activeDevices);
            activeDevices.Clear();
            activeDevices.AddRange(MaterializeDevices(_audio.GetActivePlaybackDevices()));
        }

        private bool TryConfirmCurrentDefaultPlaybackTarget(
            string pendingDeviceId,
            string pendingDeviceName,
            out string resolvedDeviceName)
        {
            resolvedDeviceName = pendingDeviceName;
            MMDevice? currentDevice = null;

            try
            {
                currentDevice = _audio.TryGetDefaultPlaybackDevice();
                if (currentDevice == null)
                {
                    return false;
                }

                string currentDeviceName = AppSwitchCycleStateResolver.TryGetFriendlyName(currentDevice, pendingDeviceName);
                if (!AppSwitchReconnectRecoveryCoordinator.DoesCurrentDefaultMatchPendingTarget(currentDevice.ID, pendingDeviceId, AudioEndpointIdentity.TryGetContainerId))
                {
                    return false;
                }

                resolvedDeviceName = string.IsNullOrWhiteSpace(currentDeviceName) ? pendingDeviceName : currentDeviceName;
                return true;
            }
            finally
            {
                currentDevice?.Dispose();
            }
        }

        private async Task<List<MMDevice>> RecheckOutputDevicesAfterReconnectAttemptAsync(string opId, IReadOnlyList<CycleDevice> configuredCycle, List<MMDevice> activeDevices, CancellationToken operationCancellationToken)
        {
            return await _reconnectRecoveryCoordinator.RecheckDevicesAfterReconnectAttemptAsync(
                opId,
                kind: "output",
                configuredCycle,
                activeDevices,
                ReplaceActivePlaybackDevices,
                () => operationCancellationToken);
        }

        private async Task<List<MMDevice>> RecheckOutputDevicesAfterReconnectSuccessAsync(
            string opId,
            IReadOnlyList<CycleDevice> configuredCycle,
            string pendingDeviceId,
            string pendingDeviceName,
            List<MMDevice> activeDevices,
            BluetoothReconnectAttemptResult reconnectResult,
            CancellationToken operationCancellationToken)
        {
            return await _reconnectRecoveryCoordinator.RecheckDevicesAfterReconnectSuccessAsync(
                opId,
                kind: "output",
                configuredCycle,
                pendingDeviceId,
                pendingDeviceName,
                activeDevices,
                ReplaceActivePlaybackDevices,
                (deviceId, deviceName) =>
                {
                    bool confirmed = TryConfirmCurrentDefaultPlaybackTarget(deviceId, deviceName, out string resolvedDeviceName);
                    return (confirmed, resolvedDeviceName);
                },
                () => operationCancellationToken,
                IsLifetimeCancellationRequested,
                reconnectResult);
        }
    }
}
