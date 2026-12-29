using AudioPilot.Constants;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Coordinators
{
    internal sealed partial class AppSwitchCommandCoordinator
    {
        public async ValueTask<bool> SwitchInputAsync(
            IReadOnlyList<CycleDevice> configuredCycle,
            bool reverse,
            bool preserveAudioLevels,
            BluetoothReconnectOptions reconnectOptions,
            Func<bool>? canAdmit = null)
        {
            if (IsLifetimeCancellationRequested() || canAdmit?.Invoke() == false) return false;
            string opId = Guid.NewGuid().ToString("N")[..8];
            using var trace = AudioPilot.Logging.OperationTrace.Attach(AudioPilot.Logging.OperationTrace.CurrentId ?? opId);

            if (configuredCycle.Count == 0)
            {
                _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={opId} reason=empty-cycle");
                return false;
            }

            if (!_requestCoordinator.TryBeginInputSwitchRequest(opId, out AppSwitchRequestRejectionReason rejectionReason))
            {
                if (rejectionReason is AppSwitchRequestRejectionReason.InProgress or AppSwitchRequestRejectionReason.Debounced)
                {
                    if (rejectionReason == AppSwitchRequestRejectionReason.InProgress)
                    {
                        string? reconnectDeviceName = _inputIntentTracker.GetReconnectOverlayDeviceName();
                        if (!string.IsNullOrWhiteSpace(reconnectDeviceName))
                        {
                            _overlay.Show(OverlayDeviceKind.Input, "Reconnecting input device", reconnectDeviceName);
                        }
                        using MMDevice? currentDevice = _audio.GetDefaultRecordingDevice();
                        if (currentDevice != null && _inputIntentTracker.DoesRequestedTargetMatchActiveTarget(configuredCycle, currentDevice.ID, reverse))
                        {
                            return false;
                        }
                    }

                    TryQueueInputCoalescedRetry(configuredCycle, reverse, preserveAudioLevels, reconnectOptions, rejectionReason, opId, canAdmit);
                }

                return false;
            }

            try
            {
                if (IsLifetimeCancellationRequested() || canAdmit?.Invoke() == false) return false;
                return await ExecuteAdmittedInputSwitchAsync(opId, configuredCycle, reverse, preserveAudioLevels, reconnectOptions);
            }
            finally
            {
                _requestCoordinator.EndInputSwitchRequest();
            }
        }

        private ValueTask<bool> ExecuteAdmittedInputSwitchAsync(string opId, IReadOnlyList<CycleDevice> configuredCycle,
            bool reverse, bool preserveAudioLevels, BluetoothReconnectOptions reconnectOptions)
        {
            _overlay.CancelSwitchHint();
            (int intentVersion, CancellationToken token) = _inputIntentTracker.Begin();
            _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Start} | opId={opId} reverse={reverse} preserveAudioLevels={preserveAudioLevels}");
            return ExecuteSwitchCoreAsync(opId, configuredCycle, reverse, reconnectOptions,
                () => _inputIntentTracker.IsCurrent(intentVersion), CreateInputSwitchExecutionCallbacks(preserveAudioLevels, token), token);
        }

        private static readonly SwitchDescriptor InputDescriptor = new(
            ReconnectKind: BluetoothReconnectDeviceKind.Input,
            OverlayDeviceKind: OverlayDeviceKind.Input,
            SuccessEventName: AppConstants.Audio.LogEvents.InputSwitch.Success,
            FailedEventName: AppConstants.Audio.LogEvents.InputSwitch.Failed,
            SkipEventName: AppConstants.Audio.LogEvents.InputSwitch.Skip,
            SkipDisconnectedEventName: AppConstants.Audio.LogEvents.InputSwitch.SkipDisconnected,
            PhasesEventName: AppConstants.Audio.LogEvents.InputSwitch.Phases,
            SuccessOverlayTitle: "Switched input device",
            FailureOverlayTitle: "Failed to switch input device",
            DisposeTraceDeviceKind: "input",
            SuppressConnectedOverlayForOutput: false);

        private SwitchExecutionCallbacks CreateInputSwitchExecutionCallbacks(bool preserveAudioLevels, CancellationToken operationCancellationToken)
        {
            return new SwitchExecutionCallbacks(
                Devices: new SwitchDeviceOperations(
                    GetCurrentDevice: _audio.GetDefaultRecordingDevice,
                    TryResolveActiveCycleEntry: configured => _audio.TryGetActiveRecordingCycleEntry(configured.Id, configured.Name),
                    GetActiveDevices: () => MaterializeDevices(_audio.GetActiveCaptureDevices()),
                    SwitchDirectAsync: (currentDevice, targetDevice, switchOpId, onAssignmentChanged) => _audio.SwitchInputDeviceToAsync(
                        targetDevice.Id,
                        targetDevice.Name,
                        preserveAudioLevels,
                        (kind, title, message) => { if (!operationCancellationToken.IsCancellationRequested && kind != OverlayDeviceKind.Error) _overlay.ShowSwitchResult(_audio, kind, title, message, operationCancellationToken); },
                        switchOpId, onAssignmentChanged: onAssignmentChanged, cancellationToken: operationCancellationToken, currentDefaultDeviceId: currentDevice.ID),
                    SwitchFinalAsync: (currentId, targetDevice, switchOpId) => _audio.SwitchInputDeviceToAsync(
                        targetDevice.Id,
                        targetDevice.Name,
                        preserveAudioLevels,
                        (kind, title, message) => { if (!operationCancellationToken.IsCancellationRequested) _overlay.ShowSwitchResult(_audio, kind, title, message, operationCancellationToken); },
                        switchOpId, cancellationToken: operationCancellationToken, currentDefaultDeviceId: currentId),
                    IsSwitchSuccess: static (success, _) => success,
                    ConfirmCurrentDefaultTarget: (deviceId, deviceName) =>
                    {
                        bool confirmed = TryConfirmCurrentDefaultRecordingTarget(deviceId, deviceName, out string resolvedDeviceName);
                        return (confirmed, resolvedDeviceName);
                    }),
                Reconnect: new SwitchReconnectOperations(
                    RecheckAfterReconnectAttemptAsync: (switchOpId, cycleSnapshot, activeDevices) => RecheckInputDevicesAfterReconnectAttemptAsync(switchOpId, cycleSnapshot, activeDevices, operationCancellationToken),
                    RecheckAfterReconnectSuccessAsync: (switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName, activeDevices, reconnectResult) =>
                        RecheckInputDevicesAfterReconnectSuccessAsync(
                            switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName, activeDevices, reconnectResult, operationCancellationToken),
                    ScheduleDeferredAutoSwitch: (switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName) =>
                        TryScheduleDeferredInputAutoSwitch(switchOpId, cycleSnapshot, pendingDeviceId, pendingDeviceName, preserveAudioLevels, operationCancellationToken)),
                Feedback: new SwitchFeedbackCallbacks(
                    OnSwitchSuccess: static (_, _) => { },
                    OnFinalServiceFailure: static _ => { },
                    OnReconnectPendingFailure: deviceName => _overlay.Show(OverlayDeviceKind.Error, "Failed to reconnect input device", deviceName),
                    OnNoConnectedDevices: _ => _overlay.Show(OverlayDeviceKind.Input, "No connected input devices", "Check your configured input cycle"),
                    OnMissingCurrentDevice: switchOpId => _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.InputSwitch.Failed} | opId={switchOpId} reason=no-default-input"),
                    OnConfirmedSingleConnectedSuccess: static _ => { },
                    OnReconnectStarted: deviceName => _overlay.Show(OverlayDeviceKind.Input, "Reconnecting input device", deviceName),
                    OnReconnectAttemptProgress: (attempt, maxAttempts, attemptDeviceName) => _overlay.Show(OverlayDeviceKind.Input, $"Reconnecting input device (attempt {attempt}/{maxAttempts})", attemptDeviceName)),
                Descriptor: InputDescriptor);
        }

        private void ReplaceActiveCaptureDevices(ref List<MMDevice> activeDevices)
        {
            DisposeDevices(activeDevices);
            activeDevices.Clear();
            activeDevices.AddRange(MaterializeDevices(_audio.GetActiveCaptureDevices()));
        }

        private bool TryConfirmCurrentDefaultRecordingTarget(
            string pendingDeviceId,
            string pendingDeviceName,
            out string resolvedDeviceName)
        {
            resolvedDeviceName = pendingDeviceName;
            MMDevice? currentDevice = null;

            try
            {
                currentDevice = _audio.GetDefaultRecordingDevice();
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

        private async Task<List<MMDevice>> RecheckInputDevicesAfterReconnectAttemptAsync(string opId, IReadOnlyList<CycleDevice> configuredCycle, List<MMDevice> activeDevices, CancellationToken operationCancellationToken)
        {
            return await _reconnectRecoveryCoordinator.RecheckDevicesAfterReconnectAttemptAsync(
                opId,
                kind: "input",
                configuredCycle,
                activeDevices,
                ReplaceActiveCaptureDevices,
                () => operationCancellationToken);
        }

        private async Task<List<MMDevice>> RecheckInputDevicesAfterReconnectSuccessAsync(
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
                kind: "input",
                configuredCycle,
                pendingDeviceId,
                pendingDeviceName,
                activeDevices,
                ReplaceActiveCaptureDevices,
                (deviceId, deviceName) =>
                {
                    bool confirmed = TryConfirmCurrentDefaultRecordingTarget(deviceId, deviceName, out string resolvedDeviceName);
                    return (confirmed, resolvedDeviceName);
                },
                () => operationCancellationToken,
                IsLifetimeCancellationRequested,
                reconnectResult);
        }
    }
}
