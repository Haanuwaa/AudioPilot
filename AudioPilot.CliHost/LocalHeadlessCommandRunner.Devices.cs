using System.Diagnostics;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Helpers;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.CliHost
{
    internal sealed partial class LocalHeadlessCommandRunner
    {
        public Task<CliExecutionResult> SwitchToDeviceAsync(CliCommand command)
        {
            bool output = command.Action == CliAction.SwitchOutputToDevice;
            Settings settings = LoadSettings();
            return CliDirectDeviceSwitch.ExecuteAsync(command,
                () =>
                {
                    AudioService.KeepMuteStateWhenSwitching = settings.DeviceSwitching.KeepMuteStateWhenSwitching;
                    return output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos();
                },
                () => GetCurrentDeviceId(output),
                async target =>
                {
                    string opId = $"cli-direct:{Guid.NewGuid():N}";
                    bool success;
                    if (output)
                    {
                        bool muteInput = command.MuteInput;
                        bool muteOutput = command.MuteOutput;
                        bool deafen = command.Deafen;
                        (success, _) = _audioOverrides?.SwitchAudioDeviceAsync != null
                            ? _audioOverrides.SwitchAudioDeviceAsync(target.Id, muteInput, muteOutput, deafen, settings.DeviceSwitching.PreserveAudioLevels, opId)
                            : await AudioService.SwitchAudioDeviceAsync(target.Id, muteInput, muteOutput, deafen, settings.DeviceSwitching.PreserveAudioLevels, opId: opId);
                    }
                    else
                    {
                        (success, _) = _audioOverrides?.SwitchInputDeviceToAsync != null
                            ? _audioOverrides.SwitchInputDeviceToAsync(target.Id, target.Name, opId)
                            : await AudioService.SwitchInputDeviceToAsync(target.Id, target.Name, settings.DeviceSwitching.PreserveAudioLevels, showOverlay: null, opId: opId);
                    }

                    RecordCliActionHistory(ExecutionHistoryKind.Switch, output ? "switch-output-device" : "switch-input-device", success, skipped: false,
                        success ? $"Device set to '{target.Name}'." : "Direct device switch failed.", success ? null : "Direct device switch failed.",
                        outputDeviceName: output ? target.Name : null, inputDeviceName: output ? null : target.Name);
                    return success;
                });
        }

        public string GetDeviceList(bool output, bool jsonOutput, bool redactOutput) =>
            CliDeviceQueryOperation.GetDeviceList(output, output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(), jsonOutput, redactOutput);

        public string GetMidiPortList(IReadOnlyList<string> ports, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            return CliDeviceQueryOperation.GetMidiPortList(
                ports,
                settings.Midi,
                jsonOutput,
                redactOutput);
        }

        public (bool Found, string Output) GetDevice(bool output, string selector, bool jsonOutput, bool redactOutput) =>
            CliDeviceQueryOperation.GetDevice(output, output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(), selector, jsonOutput, redactOutput);

        public (bool Found, string Output) FindDevices(bool output, string query, bool jsonOutput, bool redactOutput) =>
            CliDeviceQueryOperation.FindDevices(output, output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(), query, jsonOutput, redactOutput);

        public Task<CliExecutionResult> CheckReferencesAsync(bool jsonOutput, bool redactOutput) =>
            CliReferenceCheck.RunAsync(LoadSettings(), output =>
            {
                var read = output ? _audioOverrides?.GetActiveOutputDeviceInfos : _audioOverrides?.GetActiveInputDeviceInfos;
                return read != null ? read() : AudioService.ReadActiveDeviceInventory(output);
            }, jsonOutput, redactOutput, GetLifetimeToken());

        public string GetFallbackStatus(bool jsonOutput, bool redactOutput) =>
            CliOutputFormatter.FormatFallbackStatus(LoadSettings().DeviceSwitching, null, jsonOutput, redactOutput);

        public string GetCycle(bool output, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            IReadOnlyList<CycleDevice> cycle = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
            return CliDeviceQueryOperation.GetCycle(output, cycle, jsonOutput, redactOutput);
        }

        public (bool IsValid, string Output) GetCycleValidation(bool output, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            IReadOnlyList<CycleDevice> cycleDevices = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
            return CliDeviceQueryOperation.GetCycleValidation(
                output,
                cycleDevices,
                output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(),
                jsonOutput,
                redactOutput);
        }

        public (bool CanSwitch, string Output) GetCycleTest(bool output, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            IReadOnlyList<CycleDevice> cycleDevices = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
            return CliDeviceQueryOperation.GetCycleTest(
                output,
                cycleDevices,
                output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(),
                HasDefaultInputDevice(),
                jsonOutput,
                redactOutput);
        }

        public (bool Success, string Output) AddCycleDevice(bool output, string deviceId, bool jsonOutput, bool redactOutput)
        {
            return UpdateCycle(output, "add", deviceId, null, jsonOutput, redactOutput);
        }

        public (bool Success, string Output) RemoveCycleDevice(bool output, string deviceId, bool jsonOutput, bool redactOutput)
        {
            return UpdateCycle(output, "remove", deviceId, null, jsonOutput, redactOutput);
        }

        public (bool Success, string Output) ReorderCycle(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput)
        {
            return UpdateCycle(output, "reorder", null, deviceIds, jsonOutput, redactOutput);
        }

        public Task<(bool Success, string Output)> SetOutputCycleCapAsync(string deviceId, string capValue, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(UpdateCycle(output: true, "set-cap", deviceId, null, jsonOutput, redactOutput, capValue));

        public Task<(bool Success, string Output)> SetOutputCycleBalanceAsync(string deviceId, string balanceValue, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(UpdateCycle(output: true, "set-balance", deviceId, null, jsonOutput, redactOutput, balanceValue));

        public (bool CanSwitch, string Output) PreviewSwitch(bool output, bool reverse, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            IReadOnlyList<CycleDevice> cycleDevices = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
            return CliDeviceQueryOperation.PreviewSwitch(
                output,
                cycleDevices,
                output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(),
                HasDefaultInputDevice(),
                () => GetCurrentDeviceId(output),
                reverse,
                jsonOutput,
                redactOutput);
        }

        public string? GetCurrentDeviceId(bool output)
        {
            try
            {
                if (output)
                {
                    if (_audioOverrides?.GetCurrentOutputDeviceId != null)
                    {
                        return _audioOverrides.GetCurrentOutputDeviceId();
                    }

                    using var device = AudioService.GetDefaultPlaybackDevice();
                    return device?.ID;
                }

                if (_audioOverrides?.GetCurrentInputDeviceId != null)
                {
                    return _audioOverrides.GetCurrentInputDeviceId();
                }

                using var input = AudioService.GetDefaultRecordingDevice();
                return input?.ID;
            }
            catch
            {
                return null;
            }
        }

        public async Task<(bool Found, string Output)> WaitForDeviceAsync(string deviceId, int timeoutMs, bool outputOnly, bool inputOnly, bool jsonOutput, bool redactOutput)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool found = await WaitForConditionAsync(
                () => IsDeviceAvailable(deviceId, outputOnly, inputOnly),
                timeoutMs,
                RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs,
                usePollingFallbackWhenOverridesPresent: true);

            return (found, CliOutputFormatter.FormatDeviceWaitResult(deviceId, found, outputOnly ? "output" : inputOnly ? "input" : "any", sw.ElapsedMilliseconds, timeoutMs, jsonOutput, redactOutput));
        }

        private bool IsDeviceAvailable(string deviceId, bool outputOnly, bool inputOnly) =>
            (outputOnly || !inputOnly) && GetActiveOutputDeviceInfos().Any(device => string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase))
            || (inputOnly || !outputOnly) && GetActiveInputDeviceInfos().Any(device => string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase));

        /// <summary>Waits for endpoint readiness after a driver accepts reconnect, rather than treating request acceptance as availability.</summary>
        internal async Task<bool> WaitForReconnectReadinessAsync(
            Func<bool> isReady, BluetoothReconnectAttemptResult result, string opId, CancellationToken cancellationToken = default)
        {
            if (!result.Attempted) return false;
            int timeoutMs = result.ShouldWaitForReadiness
                ? RuntimeTuningConfig.BluetoothReconnectSuccessStabilizeWindowMs
                : RuntimeTuningConfig.BluetoothReconnectPostAttemptRecheckDelayMs;
            var clock = Stopwatch.StartNew();
            bool ready = await WaitForConditionAsync(isReady, timeoutMs,
                RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs,
                usePollingFallbackWhenOverridesPresent: true,
                callerCancellationToken: cancellationToken);
            _logger.Info("BluetoothReconnect", () => $"bluetooth-reconnect-cli-readiness | opId={opId} requestAccepted={result.RequestAccepted} connected={result.Connected} ready={ready} elapsedMs={clock.ElapsedMilliseconds} timeoutMs={timeoutMs}");
            return ready;
        }

        private async Task<bool> WaitForConditionAsync(
            Func<bool> condition,
            int timeoutMs,
            int pollingFallbackDelayMs,
            bool usePollingFallbackWhenOverridesPresent,
            CancellationToken callerCancellationToken = default)
        {
            CancellationToken lifetimeToken;
            try
            {
                lifetimeToken = _lifetimeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }

            using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken, callerCancellationToken);
            CancellationToken cancellationToken = linkedCts.Token;

            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (condition())
            {
                return true;
            }

            if (timeoutMs <= 0)
            {
                return false;
            }

            if (CanSubscribeToDeviceStateChanged())
            {
                using var signal = new SemaphoreSlim(0, 1);
                using IDisposable signalSubscription = SubscribeDeviceStateChanged(() =>
                {
                    try
                    {
                        signal.Release();
                    }
                    catch (SemaphoreFullException)
                    {
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                });
                if (condition())
                {
                    return true;
                }

                var signalWaitStopwatch = System.Diagnostics.Stopwatch.StartNew();
                while (!condition())
                {
                    int remainingMs = timeoutMs - (int)signalWaitStopwatch.ElapsedMilliseconds;
                    if (remainingMs <= 0)
                    {
                        return false;
                    }

                    try
                    {
                        int recheckMs = Math.Min(remainingMs, Math.Max(1, pollingFallbackDelayMs));
                        await signal.WaitAsync(TimeSpan.FromMilliseconds(recheckMs), cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                }

                return true;
            }

            if (_audioOverrides != null && !usePollingFallbackWhenOverridesPresent)
            {
                return false;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (condition())
                {
                    return true;
                }

                int nextDelayMs = CliWaitTiming.ResolveRemainingDelayMs(sw.ElapsedMilliseconds, timeoutMs, pollingFallbackDelayMs);
                if (nextDelayMs <= 0)
                {
                    return false;
                }

                try
                {
                    await DelayAsync(nextDelayMs).WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }

        private Task DelayAsync(int delayMs)
        {
            return _audioOverrides?.DelayAsync?.Invoke(delayMs) ?? Task.Delay(delayMs);
        }

        private bool CanSubscribeToDeviceStateChanged()
        {
            if (_audioOverrides?.SubscribeDeviceStateChanged != null)
            {
                return true;
            }

            if (_audioOverrides != null)
            {
                return false;
            }

            return true;
        }

        private IDisposable SubscribeDeviceStateChanged(Action onChanged)
        {
            if (_audioOverrides?.SubscribeDeviceStateChanged != null)
            {
                return _audioOverrides.SubscribeDeviceStateChanged(onChanged);
            }

            AudioDeviceService audioService = AudioService;
            audioService.DeviceStateChanged += onChanged;
            return new DelegateDisposable(() => audioService.DeviceStateChanged -= onChanged);
        }

        private (bool Success, string Output) UpdateCycle(
            bool output,
            string action,
            string? deviceId,
            IReadOnlyList<string>? orderedDeviceIds,
            bool jsonOutput,
            bool redactOutput,
            string? policyValue = null)
        {
            try
            {
                Settings previous = LoadSettings();
                Settings settings = previous.Clone();
                List<CycleDevice> cycleDevices = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
                bool applyPolicy = output && action is "set-cap" or "set-balance" or "remove";
                List<CycleDevice> activeDevices = output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos();
                string kind = output ? "output" : "input";
                var result = CliCycleManager.ApplyMutation(cycleDevices, activeDevices, kind, action, deviceId, orderedDeviceIds, jsonOutput, redactOutput, policyValue);
                if (!result.Success)
                {
                    return result;
                }

                SettingsService.SaveSettings(settings);
                _commandSettings = settings;
                if (applyPolicy && (_audioOverrides == null || _audioOverrides.ApplyOutputPolicy != null))
                {
                    try
                    {
                        var audio = _commandAudio ??= GetConfiguredAudioService(previous);
                        audio.ConfigureOutputVolumeCaps(settings.DeviceSwitching.Output.CycleDevices);
                        if (_audioOverrides?.ApplyOutputPolicy is { } apply) apply(audio);
                        else if (audio.ApplyActiveOutputPolicies($"cli:{action}").Failed > 0)
                            return (false, CliCycleManager.FormatMutationFailure(action, "Saved. Some device settings could not be applied. Check the current volume.", jsonOutput, redactOutput));
                    }
                    catch (Exception ex)
                    {
                        LogAudioOperationFailure(nameof(UpdateCycle), $"cli-{action}-apply-live-failed", ex);
                        return (false, CliCycleManager.FormatMutationFailure(action, "Saved. Live application failed. Check the current volume.", jsonOutput, redactOutput));
                    }
                }

                return result;
            }
            catch
            {
                return (false, CliCycleManager.FormatMutationFailure(action, "Failed to persist cycle changes.", jsonOutput, redactOutput));
            }
        }

        public ValueTask<bool> SwitchOutputAsync(bool muteInput, bool muteOutput, bool deafen, bool reverse) =>
            SwitchCycleAsync(output: true, muteInput, muteOutput, deafen, reverse, nameof(SwitchOutputAsync));

        public ValueTask<bool> SwitchInputAsync(bool reverse) =>
            SwitchCycleAsync(output: false, muteInput: false, muteOutput: false, deafen: false, reverse, nameof(SwitchInputAsync));

        private async ValueTask<bool> SwitchCycleAsync(bool output, bool muteInput, bool muteOutput, bool deafen, bool reverse, string operationName)
        {
            string? beforeDeviceName = TryGetCurrentDefaultDeviceName(output);
            Settings settings = LoadSettings();
            AudioService.KeepMuteStateWhenSwitching = settings.DeviceSwitching.KeepMuteStateWhenSwitching;
            IReadOnlyList<CycleDevice> rawCycle = output ? settings.DeviceSwitching.Output.CycleDevices : settings.DeviceSwitching.Input.CycleDevices;
            List<CycleDevice> configuredCycle =
            [
                .. rawCycle
                    .Where(device => device != null && !string.IsNullOrWhiteSpace(device.Id))
                    .Select(device => device.Clone())
            ];

            if (configuredCycle.Count == 0)
            {
                return false;
            }

            string kind = output ? "output" : "input";
            string label = output ? "Output" : "Input";
            string action = output
                ? (reverse ? "switch-output-reverse" : "switch-output")
                : (reverse ? "switch-input-reverse" : "switch-input");

            List<MMDevice> activeDevices = [];
            MMDevice? currentDevice = null;

            try
            {
                activeDevices = [.. (output ? AudioService.GetActivePlaybackDevices() : AudioService.GetActiveCaptureDevices()).Cast<MMDevice>()];
                var activeIds = new HashSet<string>(activeDevices.Select(device => device.ID), StringComparer.OrdinalIgnoreCase);
                List<CycleDevice> availableIdentities = [.. activeDevices.Select(device => new CycleDevice
                {
                    Id = device.ID,
                    Name = device.FriendlyName,
                    StableId = AudioEndpointIdentity.TryGetStableId(device),
                })];
                var snapshot = AppSwitchCycleStateResolver.BuildCycleSnapshotState(configuredCycle, availableIdentities);
                List<CycleDevice> connectedCycle = snapshot.ConnectedCycle;
                List<CycleDevice> skippedCycle = snapshot.SkippedDevices;

                if (connectedCycle.Count <= 1)
                {
                    BluetoothReconnectOptions reconnectOptions = BluetoothReconnectOptions.FromSettings(settings);
                    BluetoothReconnectAttemptResult reconnectResult = await BluetoothReconnectCoordinator.TryReconnectDetailedAsync(
                        skippedCycle,
                        activeIds,
                        output ? BluetoothReconnectDeviceKind.Output : BluetoothReconnectDeviceKind.Input,
                        reconnectOptions,
                        opId: "cli");

                    if (reconnectResult.Attempted)
                    {
                        await WaitForReconnectReadinessAsync(
                            () => AppSwitchCycleStateResolver.BuildCycleSnapshotState(
                                configuredCycle,
                                output ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos()).ConnectedCycle.Count > 1,
                            reconnectResult,
                            $"cli-{kind}");
                        RefreshActiveCycleDevices(output, ref activeDevices, ref connectedCycle, configuredCycle);
                    }
                }

                if (connectedCycle.Count <= 1)
                {
                    return false;
                }

                currentDevice = output ? AudioService.GetDefaultPlaybackDevice() : AudioService.GetDefaultRecordingDevice();
                if (currentDevice == null)
                {
                    return false;
                }

                int currentIndex = connectedCycle.FindIndex(d => d.Id.Equals(currentDevice.ID, StringComparison.OrdinalIgnoreCase));
                int targetIndex = AppSwitchCycleStateResolver.ResolveCycleTargetIndex(currentIndex, connectedCycle.Count, reverse);
                if (targetIndex < 0)
                {
                    return false;
                }

                CycleDevice targetDevice = connectedCycle[targetIndex];
                (bool success, _) = output
                    ? await AudioService.SwitchAudioDeviceAsync(targetDevice.Id, muteInput, muteOutput, deafen, settings.DeviceSwitching.PreserveAudioLevels, opId: "cli")
                    : await AudioService.SwitchInputDeviceToAsync(targetDevice.Id, targetDevice.Name, settings.DeviceSwitching.PreserveAudioLevels, showOverlay: null, opId: "cli");

                string? afterDeviceName = TryGetCurrentDefaultDeviceName(output);
                RecordCliActionHistory(
                    ExecutionHistoryKind.Switch,
                    action,
                    success,
                    skipped: false,
                    success ? $"{label} switch completed{(string.IsNullOrWhiteSpace(afterDeviceName) ? string.Empty : $" to '{afterDeviceName}'")}." : $"{label} switch failed or was rejected.",
                    success ? null : $"{label} switch failed or was rejected.",
                    target: beforeDeviceName,
                    outputDeviceName: output ? afterDeviceName : null,
                    inputDeviceName: output ? null : afterDeviceName);
                return success;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(operationName, $"cli-switch-{kind}-failed", ex);
                RecordCliActionHistory(
                    ExecutionHistoryKind.Switch,
                    action,
                    success: false,
                    skipped: false,
                    summary: $"{label} switch failed or was rejected.",
                    reason: $"{label} switch threw an exception.",
                    target: beforeDeviceName);
                return false;
            }
            finally
            {
                DisposeForCleanup(currentDevice, operationName, $"switch-{kind}-current-device");
                foreach (var device in activeDevices)
                {
                    DisposeForCleanup(device, operationName, $"switch-{kind}-active-device");
                }
            }
        }

        private List<CycleDevice> GetActiveOutputDeviceInfos()
        {
            if (_audioOverrides?.GetActiveOutputDeviceInfos != null)
            {
                return _audioOverrides.GetActiveOutputDeviceInfos();
            }

            return GetActiveDeviceInfos(AudioService.GetActivePlaybackDevices);
        }

        private List<CycleDevice> GetActiveInputDeviceInfos()
        {
            if (_audioOverrides?.GetActiveInputDeviceInfos != null)
            {
                return _audioOverrides.GetActiveInputDeviceInfos();
            }

            return GetActiveDeviceInfos(AudioService.GetActiveCaptureDevices);
        }

        private static List<CycleDevice> GetActiveDeviceInfos(Func<MMDeviceCollection> getDevices)
        {
            using MMDeviceCollection devices = getDevices();
            List<CycleDevice> results = [];
            foreach (MMDevice device in devices)
            {
                try
                {
                    results.Add(new CycleDevice
                    {
                        Id = device.ID,
                        Name = device.FriendlyName,
                        StableId = AudioEndpointIdentity.TryGetStableId(device),
                    });
                }
                finally
                {
                    DisposeForCleanup(device, nameof(GetActiveDeviceInfos), "active-device-info-collection");
                }
            }

            return results;
        }

        private string? TryGetCurrentDefaultDeviceName(bool output)
        {
            try
            {
                if (output && _audioOverrides?.GetDefaultPlaybackDeviceSnapshot != null)
                {
                    return _audioOverrides.GetDefaultPlaybackDeviceSnapshot().DeviceName;
                }

                using var device = output ? AudioService.GetDefaultPlaybackDevice() : AudioService.GetDefaultRecordingDevice();
                return device?.FriendlyName;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(TryGetCurrentDefaultDeviceName), output ? "cli-get-current-output-device-failed" : "cli-get-current-input-device-failed", ex);
                return null;
            }
        }

        private void RefreshActiveCycleDevices(
            bool output,
            ref List<MMDevice> activeDevices,
            ref List<CycleDevice> connectedCycle,
            IReadOnlyList<CycleDevice> configuredCycle)
        {
            DisposeDevices(activeDevices);
            activeDevices.Clear();
            activeDevices = [.. (output ? AudioService.GetActivePlaybackDevices() : AudioService.GetActiveCaptureDevices()).Cast<MMDevice>()];
            connectedCycle = AppSwitchCycleStateResolver.BuildCycleSnapshotState(configuredCycle,
                [.. activeDevices.Select(device => new CycleDevice
                {
                    Id = device.ID,
                    Name = device.FriendlyName,
                    StableId = AudioEndpointIdentity.TryGetStableId(device),
                })]).ConnectedCycle;
        }

        private static void DisposeDevices(IEnumerable<MMDevice> activeDevices)
        {
            foreach (MMDevice device in activeDevices)
            {
                DisposeForCleanup(device, nameof(DisposeDevices), "active-device-refresh");
            }
        }
    }
}
