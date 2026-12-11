using System.Diagnostics;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Coordinators
{
    internal delegate Task<List<MMDevice>> RecheckAfterReconnectSuccessAsyncDelegate(
        string opId,
        IReadOnlyList<CycleDevice> configuredCycle,
        string pendingDeviceId,
        string pendingDeviceName,
        List<MMDevice> activeDevices,
        BluetoothReconnectAttemptResult reconnectResult);

    internal readonly record struct SwitchDeviceOperations(
        Func<MMDevice?> GetCurrentDevice,
        Func<CycleDevice, CycleDevice?> TryResolveActiveCycleEntry,
        Func<List<MMDevice>> GetActiveDevices,
        Func<MMDevice, CycleDevice, string, Action, ValueTask<(bool Success, string? DeviceName)>> SwitchDirectAsync,
        Func<string, CycleDevice, string, ValueTask<(bool Success, string? DeviceName)>> SwitchFinalAsync,
        Func<bool, string?, bool> IsSwitchSuccess,
        Func<string, string, (bool Confirmed, string ResolvedDeviceName)> ConfirmCurrentDefaultTarget);

    internal readonly record struct SwitchReconnectOperations(
        Func<string, IReadOnlyList<CycleDevice>, List<MMDevice>, Task<List<MMDevice>>> RecheckAfterReconnectAttemptAsync,
        RecheckAfterReconnectSuccessAsyncDelegate RecheckAfterReconnectSuccessAsync,
        Action<string, IReadOnlyList<CycleDevice>, string, string> ScheduleDeferredAutoSwitch);

    internal readonly record struct SwitchFeedbackCallbacks(
        Action<string, string> OnSwitchSuccess,
        Action<string> OnFinalServiceFailure,
        Action<string> OnReconnectPendingFailure,
        Action<string> OnNoConnectedDevices,
        Action<string> OnMissingCurrentDevice,
        Action<string> OnConfirmedSingleConnectedSuccess,
        Action<string> OnReconnectStarted,
        Action<int, int, string> OnReconnectAttemptProgress);

    internal sealed record SwitchDescriptor(
        BluetoothReconnectDeviceKind ReconnectKind,
        OverlayDeviceKind OverlayDeviceKind,
        string SuccessEventName,
        string FailedEventName,
        string SkipEventName,
        string SkipDisconnectedEventName,
        string PhasesEventName,
        string SuccessOverlayTitle,
        string FailureOverlayTitle,
        string DisposeTraceDeviceKind,
        bool SuppressConnectedOverlayForOutput);

    internal readonly record struct SwitchExecutionCallbacks(
        SwitchDeviceOperations Devices,
        SwitchReconnectOperations Reconnect,
        SwitchFeedbackCallbacks Feedback,
        SwitchDescriptor Descriptor);

    internal sealed partial class AppSwitchCommandCoordinator(
        AudioDeviceService audio,
        OverlayService overlay,
        Logger logger,
        Func<BluetoothReconnectCoordinator> getBluetoothReconnectCoordinator,
        Action<bool, int>? suppressConnectedHotplugOverlay = null,
        TimeProvider? timeProvider = null) : IDisposable
    {
        internal AppSwitchCommandCoordinator(
            AudioDeviceService audio,
            OverlayService overlay,
            Logger logger,
            BluetoothReconnectCoordinator bluetoothReconnectCoordinator,
            Action<bool, int>? suppressConnectedHotplugOverlay = null,
            TimeProvider? timeProvider = null)
            : this(audio, overlay, logger, () => bluetoothReconnectCoordinator, suppressConnectedHotplugOverlay, timeProvider)
        {
        }

        private readonly AudioDeviceService _audio = audio;
        private readonly OverlayService _overlay = overlay;
        private readonly Logger _logger = logger;
        private readonly Func<BluetoothReconnectCoordinator> _getBluetoothReconnectCoordinator = getBluetoothReconnectCoordinator;
        private readonly Action<bool, int> _suppressConnectedHotplugOverlay = suppressConnectedHotplugOverlay ?? ((_, _) => { });
        private readonly AppSwitchRequestCoordinator _requestCoordinator = new(logger, timeProvider);
        private readonly AppSwitchIntentTracker _outputIntentTracker = new(BluetoothReconnectDeviceKind.Output);
        private readonly AppSwitchIntentTracker _inputIntentTracker = new(BluetoothReconnectDeviceKind.Input);
        private readonly AppSwitchReconnectRecoveryCoordinator _reconnectRecoveryCoordinator = new(audio, logger);
        private readonly AppSwitchRetryCoordinator _retryCoordinator = new(logger, timeProvider);
        private readonly AppSwitchDeferredAutoSwitchCoordinator _deferredAutoSwitchCoordinator = new(audio, overlay, logger, suppressConnectedHotplugOverlay ?? ((_, _) => { }));
        private static readonly CancellationToken CanceledLifetimeToken = new(canceled: true);
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly SemaphoreSlim _directOutputGate = new(1, 1);
        private readonly SemaphoreSlim _directInputGate = new(1, 1);
        private int _disposeStarted;

        internal static string ResolvePhaseResult(string currentPhaseResult, bool success, bool deferredAutoSwitchScheduled)
        {
            if (success)
            {
                return "success";
            }

            if (deferredAutoSwitchScheduled)
            {
                return "deferred";
            }

            return currentPhaseResult;
        }

        private sealed class SwitchExecutionState
        {
            public Stopwatch Stopwatch { get; } = Stopwatch.StartNew();
            public double EnumerateDevicesMs { get; set; }
            public double CurrentDeviceLookupMs { get; set; }
            public double CycleResolveMs { get; set; }
            public double ServiceSwitchMs { get; set; }
            public List<MMDevice> ActiveDevices { get; set; } = [];
            public bool ReconnectActivityTracked { get; set; }
        }

        private readonly record struct DirectSwitchOutcome(
            bool Handled,
            bool Success,
            string? PhaseResult);

        private readonly record struct ReconnectRecoveryOutcome(
            bool Attempted,
            bool Succeeded,
            BluetoothReconnectAttemptResult Result,
            CycleDevice? AcceptedTarget,
            SwitchCycleState State);

        private async ValueTask<bool> ExecuteSwitchCoreAsync(
            string opId,
            IReadOnlyList<CycleDevice> configuredCycle,
            bool reverse,
            BluetoothReconnectOptions reconnectOptions,
            Func<bool> isOperationCurrent,
            SwitchExecutionCallbacks callbacks,
            CancellationToken operationCancellationToken)
        {
            var state = new SwitchExecutionState();
            string phaseResult = "failed";
            bool deferredAutoSwitchScheduled = false;
            MMDevice? currentDevice = null;
            SwitchDescriptor descriptor = callbacks.Descriptor;
            AppSwitchIntentTracker intentTracker = descriptor.ReconnectKind == BluetoothReconnectDeviceKind.Output ? _outputIntentTracker : _inputIntentTracker;

            try
            {
                ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);
                currentDevice = callbacks.Devices.GetCurrentDevice();
                state.CurrentDeviceLookupMs = state.Stopwatch.Elapsed.TotalMilliseconds;

                if (currentDevice != null)
                {
                    DirectSwitchOutcome directOutcome = await TryExecuteDirectSwitchAsync(
                        opId,
                        configuredCycle,
                        currentDevice,
                        reverse,
                        isOperationCurrent,
                        callbacks,
                        state,
                        operationCancellationToken);
                    if (directOutcome.Handled)
                    {
                        if (directOutcome.PhaseResult != null) phaseResult = directOutcome.PhaseResult;
                        return directOutcome.Success;
                    }
                }

                SwitchCycleStateResolution initialCycleState = AppSwitchCycleStateResolver.ResolveInitialCycleState(
                    configuredCycle,
                    callbacks.Devices.TryResolveActiveCycleEntry,
                    () =>
                    {
                        state.ActiveDevices = callbacks.Devices.GetActiveDevices();
                        state.EnumerateDevicesMs = state.Stopwatch.Elapsed.TotalMilliseconds;
                        return AppSwitchCycleStateResolver.BuildCycleState(configuredCycle, state.ActiveDevices);
                    });
                Dictionary<string, MMDevice> activeById = initialCycleState.State.ActiveById;
                List<CycleDevice> connectedCycle = initialCycleState.State.ConnectedCycle;
                List<CycleDevice> skippedDevices = initialCycleState.State.SkippedDevices;

                state.CycleResolveMs = Math.Max(state.CycleResolveMs, state.Stopwatch.Elapsed.TotalMilliseconds - state.CurrentDeviceLookupMs);

                bool currentDeviceIsConfiguredCycleDevice = currentDevice != null
                    && AppSwitchCycleStateResolver.ContainsConfiguredDeviceId(configuredCycle, currentDevice.ID);

                if (currentDevice != null
                    && !currentDeviceIsConfiguredCycleDevice
                    && connectedCycle.Count == 1
                    && !connectedCycle[0].Id.Equals(currentDevice.ID, StringComparison.OrdinalIgnoreCase))
                {
                    bool externalSuccess = await ExecuteOutsideCycleSwitchAsync(
                        opId,
                        currentDevice.ID,
                        connectedCycle[0],
                        skippedDevices.Count,
                        isOperationCurrent,
                        callbacks,
                        state,
                        operationCancellationToken);
                    if (externalSuccess) phaseResult = "success";
                    return externalSuccess;
                }

                ReconnectRecoveryOutcome reconnectOutcome = await TryExecuteReconnectRecoveryAsync(
                    opId,
                    configuredCycle,
                    reverse,
                    reconnectOptions,
                    isOperationCurrent,
                    callbacks,
                    intentTracker,
                    initialCycleState.State,
                    state,
                    operationCancellationToken);
                ApplyCycleState(reconnectOutcome.State, out activeById, out connectedCycle, out skippedDevices);

                ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);
                CycleDevice? exactReconnectTarget = reconnectOutcome.AcceptedTarget == null ? null : connectedCycle.FirstOrDefault(
                    device => device.Id.Equals(reconnectOutcome.AcceptedTarget.Id, StringComparison.OrdinalIgnoreCase));

                if (exactReconnectTarget == null && TryHandleSingleConnectedCycle(
                    opId,
                    descriptor.SkipEventName,
                    descriptor.FailedEventName,
                    descriptor.SuccessEventName,
                    descriptor.OverlayDeviceKind,
                    descriptor.SuccessOverlayTitle,
                    descriptor.FailureOverlayTitle,
                    state.ActiveDevices,
                    connectedCycle,
                    skippedDevices,
                    reconnectOutcome.Attempted,
                    reconnectOutcome.Succeeded,
                    reconnectOutcome.AcceptedTarget,
                    callbacks.Feedback.OnReconnectPendingFailure,
                    (pendingId, pendingName) =>
                    {
                        if (!isOperationCurrent())
                        {
                            return;
                        }

                        deferredAutoSwitchScheduled = true;
                        callbacks.Reconnect.ScheduleDeferredAutoSwitch(opId, configuredCycle, pendingId, pendingName);
                    },
                    callbacks.Devices.ConfirmCurrentDefaultTarget,
                    () => callbacks.Feedback.OnConfirmedSingleConnectedSuccess(opId),
                    out bool singleConnectedSuccess))
                {
                    if (singleConnectedSuccess) reconnectOutcome.Result.MarkEndpointReady();
                    phaseResult = ResolvePhaseResult(phaseResult, singleConnectedSuccess, deferredAutoSwitchScheduled);
                    return singleConnectedSuccess;
                }

                if (connectedCycle.Count == 0)
                {
                    callbacks.Feedback.OnNoConnectedDevices(opId);
                    return false;
                }

                currentDevice ??= callbacks.Devices.GetCurrentDevice();
                if (currentDevice == null)
                {
                    callbacks.Feedback.OnMissingCurrentDevice(opId);
                    return false;
                }

                bool finalSuccess = await ExecuteFinalCycleSwitchAsync(
                    opId,
                    currentDevice.ID,
                    connectedCycle,
                    skippedDevices.Count,
                    exactReconnectTarget,
                    reverse,
                    isOperationCurrent,
                    callbacks,
                    state,
                    operationCancellationToken);
                if (finalSuccess) phaseResult = "success";
                return finalSuccess;
            }
            catch (OperationCanceledException) when (operationCancellationToken.IsCancellationRequested || !isOperationCurrent())
            {
                phaseResult = "superseded";
                _logger.Info("AppViewModel", () => $"{descriptor.SkipEventName} | opId={opId} reason=superseded-by-newer-request");
                return false;
            }
            finally
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug(
                        "AppViewModel",
                        () => $"{descriptor.PhasesEventName} | opId={opId} enumerateMs={state.EnumerateDevicesMs:F1} currentLookupMs={state.CurrentDeviceLookupMs:F1} cycleResolveMs={state.CycleResolveMs:F1} serviceSwitchMs={state.ServiceSwitchMs:F1} totalMs={state.Stopwatch.Elapsed.TotalMilliseconds:F1} result={phaseResult}");
                }

                currentDevice?.Dispose();
                DisposeSwitchDevices(state.ActiveDevices, descriptor.DisposeTraceDeviceKind);
                if (state.ReconnectActivityTracked)
                {
                    intentTracker.ClearActiveTarget(descriptor.ReconnectKind, operationCancellationToken);
                    intentTracker.ClearReconnectOverlayDeviceName(descriptor.ReconnectKind, operationCancellationToken);
                }
            }
        }

        private async ValueTask<DirectSwitchOutcome> TryExecuteDirectSwitchAsync(
            string opId,
            IReadOnlyList<CycleDevice> configuredCycle,
            MMDevice currentDevice,
            bool reverse,
            Func<bool> isOperationCurrent,
            SwitchExecutionCallbacks callbacks,
            SwitchExecutionState state,
            CancellationToken operationCancellationToken)
        {
            if (!AppSwitchCycleStateResolver.TryResolveConfiguredTarget(configuredCycle, currentDevice.ID, reverse, out CycleDevice directTargetCandidate))
            {
                return default;
            }

            state.CycleResolveMs = state.Stopwatch.Elapsed.TotalMilliseconds - state.CurrentDeviceLookupMs;
            if (directTargetCandidate.Id.Equals(currentDevice.ID, StringComparison.OrdinalIgnoreCase))
            {
                return default;
            }

            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);
            double directServiceSwitchStartMs = state.Stopwatch.Elapsed.TotalMilliseconds;
            bool assignmentChanged = false;
            var (directSuccess, directDeviceName) = await callbacks.Devices.SwitchDirectAsync(
                currentDevice,
                directTargetCandidate,
                opId,
                () => assignmentChanged = true);
            state.ServiceSwitchMs = state.Stopwatch.Elapsed.TotalMilliseconds - directServiceSwitchStartMs;
            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);

            SwitchDescriptor descriptor = callbacks.Descriptor;
            if (assignmentChanged)
            {
                _logger.Info("AppViewModel", () => $"{descriptor.SkipEventName} | opId={opId} reason=default-assignment-changed");
                return new DirectSwitchOutcome(Handled: true, Success: false, PhaseResult: "superseded");
            }

            if (callbacks.Devices.IsSwitchSuccess(directSuccess, directDeviceName))
            {
                string successDeviceName = ResolveSwitchSuccessDeviceName(directTargetCandidate.Name, directDeviceName);
                _suppressConnectedHotplugOverlay(descriptor.SuppressConnectedOverlayForOutput, RuntimeTuningConfig.HotplugConnectedOverlaySuppressAfterSwitchMs);
                callbacks.Feedback.OnSwitchSuccess(opId, successDeviceName);
                _logger.Info("AppViewModel", () => $"{descriptor.SuccessEventName} | opId={opId} target={LogPrivacy.Device(successDeviceName)}");
                return new DirectSwitchOutcome(Handled: true, Success: true, PhaseResult: "success");
            }

            return default;
        }

        private async ValueTask<bool> ExecuteOutsideCycleSwitchAsync(
            string opId,
            string currentDeviceId,
            CycleDevice externalDefaultTarget,
            int skippedCount,
            Func<bool> isOperationCurrent,
            SwitchExecutionCallbacks callbacks,
            SwitchExecutionState state,
            CancellationToken operationCancellationToken)
        {
            SwitchDescriptor descriptor = callbacks.Descriptor;
            if (skippedCount > 0)
            {
                _logger.Warning("AppViewModel", () => $"{descriptor.SkipDisconnectedEventName} | opId={opId} count={skippedCount} reason=current-outside-cycle");
            }

            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);
            double switchStartMs = state.Stopwatch.Elapsed.TotalMilliseconds;
            var (success, deviceName) = await callbacks.Devices.SwitchFinalAsync(currentDeviceId, externalDefaultTarget, opId);
            state.ServiceSwitchMs = state.Stopwatch.Elapsed.TotalMilliseconds - switchStartMs;
            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);

            if (callbacks.Devices.IsSwitchSuccess(success, deviceName))
            {
                string successDeviceName = ResolveSwitchSuccessDeviceName(externalDefaultTarget.Name, deviceName);
                _suppressConnectedHotplugOverlay(descriptor.SuppressConnectedOverlayForOutput, RuntimeTuningConfig.HotplugConnectedOverlaySuppressAfterSwitchMs);
                callbacks.Feedback.OnSwitchSuccess(opId, successDeviceName);
                _logger.Info("AppViewModel", () => $"{descriptor.SuccessEventName} | opId={opId} reason=current-outside-cycle target={LogPrivacy.Device(successDeviceName)}");
                return true;
            }

            callbacks.Feedback.OnFinalServiceFailure(externalDefaultTarget.Name);
            _logger.Warning("AppViewModel", () => $"{descriptor.FailedEventName} | opId={opId} reason=service-reported-failure currentOutsideCycle=true");
            return false;
        }

        private async ValueTask<ReconnectRecoveryOutcome> TryExecuteReconnectRecoveryAsync(
            string opId,
            IReadOnlyList<CycleDevice> configuredCycle,
            bool reverse,
            BluetoothReconnectOptions reconnectOptions,
            Func<bool> isOperationCurrent,
            SwitchExecutionCallbacks callbacks,
            AppSwitchIntentTracker intentTracker,
            SwitchCycleState cycleState,
            SwitchExecutionState state,
            CancellationToken operationCancellationToken)
        {
            if (cycleState.ConnectedCycle.Count > 1
                || cycleState.SkippedDevices.Count == 0
                || !reconnectOptions.Enabled
                || (reconnectOptions.OnlyLikelyBluetoothEndpoints
                    && !cycleState.SkippedDevices.Any(BluetoothReconnectCoordinator.IsLikelyBluetoothEndpoint)))
            {
                return new ReconnectRecoveryOutcome(false, false, default, null, cycleState);
            }

            SwitchDescriptor descriptor = callbacks.Descriptor;
            CycleDevice primarySkipped = reverse ? cycleState.SkippedDevices[^1] : cycleState.SkippedDevices[0];
            string reconnectTargetName = primarySkipped.Name;
            string reconnectTargetId = primarySkipped.Id;
            IReadOnlyList<CycleDevice> reconnectCycle = reverse && configuredCycle.Count > 1
                ? [.. configuredCycle.Reverse()]
                : configuredCycle;

            BluetoothReconnectAttemptResult reconnectResult = await _getBluetoothReconnectCoordinator().TryReconnectDetailedAsync(
                reconnectCycle,
                new HashSet<string>(cycleState.ActiveById.Keys, StringComparer.OrdinalIgnoreCase),
                descriptor.ReconnectKind,
                reconnectOptions,
                opId,
                onAttemptProgress: (attempt, maxAttempts, attemptDeviceName) =>
                {
                    if (!isOperationCurrent())
                    {
                        return;
                    }

                    if (attempt <= 1)
                    {
                        state.ReconnectActivityTracked = true;
                        intentTracker.SetActiveTarget(descriptor.ReconnectKind, reconnectTargetId, attemptDeviceName, operationCancellationToken);
                        intentTracker.SetReconnectOverlayDeviceName(descriptor.ReconnectKind, attemptDeviceName, operationCancellationToken);
                        callbacks.Feedback.OnReconnectStarted(attemptDeviceName);
                        return;
                    }

                    intentTracker.SetReconnectOverlayDeviceName(descriptor.ReconnectKind, attemptDeviceName, operationCancellationToken);
                    callbacks.Feedback.OnReconnectAttemptProgress(attempt, maxAttempts, attemptDeviceName);
                },
                cancellationToken: operationCancellationToken);
            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);

            CycleDevice? acceptedReconnectTarget = null;
            if (reconnectResult.ShouldWaitForReadiness)
            {
                acceptedReconnectTarget = configuredCycle.FirstOrDefault(
                    device => device.Id.Equals(reconnectResult.AcceptedTargetId, StringComparison.OrdinalIgnoreCase));
                if (acceptedReconnectTarget != null)
                {
                    reconnectTargetId = acceptedReconnectTarget.Id;
                    reconnectTargetName = acceptedReconnectTarget.Name;
                }

                state.ReconnectActivityTracked = true;
                intentTracker.SetActiveTarget(descriptor.ReconnectKind, reconnectTargetId, reconnectTargetName, operationCancellationToken);
                intentTracker.SetReconnectOverlayDeviceName(descriptor.ReconnectKind, reconnectTargetName, operationCancellationToken);

                _suppressConnectedHotplugOverlay(
                    descriptor.SuppressConnectedOverlayForOutput,
                    AppSwitchReconnectRecoveryCoordinator.ResolveReconnectConnectedOverlaySuppressMs(
                        RuntimeTuningConfig.HotplugConnectedOverlaySuppressAfterSwitchMs,
                        RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs,
                        RuntimeTuningConfig.BluetoothReconnectSuccessTimeoutGraceMs,
                        RuntimeTuningConfig.BluetoothReconnectSuccessRecheckIntervalMs));
                state.ActiveDevices = await callbacks.Reconnect.RecheckAfterReconnectSuccessAsync(opId, configuredCycle, reconnectTargetId, reconnectTargetName, state.ActiveDevices, reconnectResult);
                cycleState = AppSwitchCycleStateResolver.BuildCycleState(configuredCycle, state.ActiveDevices);
            }
            else if (reconnectResult.Attempted)
            {
                state.ActiveDevices = await callbacks.Reconnect.RecheckAfterReconnectAttemptAsync(opId, configuredCycle, state.ActiveDevices);
                cycleState = AppSwitchCycleStateResolver.BuildCycleState(configuredCycle, state.ActiveDevices);
            }

            return new ReconnectRecoveryOutcome(
                reconnectResult.Attempted,
                reconnectResult.ShouldWaitForReadiness,
                reconnectResult,
                acceptedReconnectTarget,
                cycleState);
        }

        private async ValueTask<bool> ExecuteFinalCycleSwitchAsync(
            string opId,
            string currentId,
            List<CycleDevice> connectedCycle,
            int skippedCount,
            CycleDevice? exactReconnectTarget,
            bool reverse,
            Func<bool> isOperationCurrent,
            SwitchExecutionCallbacks callbacks,
            SwitchExecutionState state,
            CancellationToken operationCancellationToken)
        {
            SwitchDescriptor descriptor = callbacks.Descriptor;
            int currentIndex = connectedCycle.FindIndex(d => d.Id.Equals(currentId, StringComparison.OrdinalIgnoreCase));
            int targetIndex = AppSwitchCycleStateResolver.ResolveCycleTargetIndex(currentIndex, connectedCycle.Count, reverse);
            CycleDevice targetDevice = exactReconnectTarget ?? connectedCycle[targetIndex];

            if (skippedCount > 0)
            {
                _logger.Warning("AppViewModel", () => $"{descriptor.SkipDisconnectedEventName} | opId={opId} count={skippedCount}");
            }

            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);
            double serviceSwitchStartMs = state.Stopwatch.Elapsed.TotalMilliseconds;
            var (success, deviceName) = await callbacks.Devices.SwitchFinalAsync(currentId, targetDevice, opId);
            state.ServiceSwitchMs = state.Stopwatch.Elapsed.TotalMilliseconds - serviceSwitchStartMs;
            ThrowIfOperationCanceled(isOperationCurrent, operationCancellationToken);

            if (callbacks.Devices.IsSwitchSuccess(success, deviceName))
            {
                string successDeviceName = ResolveSwitchSuccessDeviceName(targetDevice.Name, deviceName);
                _suppressConnectedHotplugOverlay(descriptor.SuppressConnectedOverlayForOutput, RuntimeTuningConfig.HotplugConnectedOverlaySuppressAfterSwitchMs);
                callbacks.Feedback.OnSwitchSuccess(opId, successDeviceName);
                _logger.Info("AppViewModel", () => $"{descriptor.SuccessEventName} | opId={opId} target={LogPrivacy.Device(successDeviceName)}");
                return true;
            }

            callbacks.Feedback.OnFinalServiceFailure(targetDevice.Name);
            _logger.Warning("AppViewModel", () => $"{descriptor.FailedEventName} | opId={opId} reason=service-reported-failure");
            return false;
        }

        private static void ApplyCycleState(
            SwitchCycleState state,
            out Dictionary<string, MMDevice> activeById,
            out List<CycleDevice> connectedCycle,
            out List<CycleDevice> skippedDevices)
        {
            activeById = state.ActiveById;
            connectedCycle = state.ConnectedCycle;
            skippedDevices = state.SkippedDevices;
        }

        private static string ResolveSwitchSuccessDeviceName(string fallbackName, string? resolvedDeviceName)
        {
            return string.IsNullOrWhiteSpace(resolvedDeviceName)
                ? fallbackName
                : resolvedDeviceName;
        }

        private void DisposeSwitchDevices(IEnumerable<MMDevice> activeDevices, string deviceKind)
        {
            foreach (MMDevice device in activeDevices)
            {
                try
                {
                    device.Dispose();
                }
                catch (Exception ex)
                {
                    if (_logger.IsEnabled(LogLevel.Trace))
                    {
                        _logger.Trace("AppViewModel", () => $"Ignored dispose exception for {deviceKind} device: {ex.GetType().Name}");
                    }
                }
            }
        }

        /// <summary>
        /// Cancels lifetime-scoped deferred work and makes disposal idempotent.
        /// </summary>
        /// <remarks>
        /// The coordinator intentionally does not block waiting for deferred auto-switch loops to finish here. Those
        /// loops observe the shared lifetime token and exit on their own so shutdown paths are not forced to wait on
        /// reconnect polling windows.
        /// </remarks>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            {
                return;
            }

            _outputIntentTracker.Dispose();
            _inputIntentTracker.Dispose();
            _lifetimeCts.Cancel();
            _lifetimeCts.Dispose();
        }

        private CancellationToken GetLifetimeCancellationToken()
        {
            if (Volatile.Read(ref _disposeStarted) != 0)
            {
                return CanceledLifetimeToken;
            }

            try
            {
                return _lifetimeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return CanceledLifetimeToken;
            }
        }

        private bool IsLifetimeCancellationRequested()
        {
            if (Volatile.Read(ref _disposeStarted) != 0)
            {
                return true;
            }

            try
            {
                return _lifetimeCts.IsCancellationRequested;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }
}
