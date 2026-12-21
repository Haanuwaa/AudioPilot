using AudioPilot.Cli;
using AudioPilot.Models;

namespace AudioPilot.CliHost
{
    internal sealed partial class LocalHeadlessCommandRunner
    {
        public Task<bool> ToggleMuteMicAsync()
        {
            bool? current = TryGetDefaultCaptureMute();
            if (!current.HasValue)
            {
                return Task.FromResult(false);
            }

            return SetMuteMicAsync(!current.Value);
        }

        public Task<bool> SetMuteMicAsync(bool enabled)
        {
            try
            {
                bool success = SetMuteMicCore(enabled);
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "mute-mic-on" : "mute-mic-off", success, skipped: false, success ? $"Microphone mute {(enabled ? "enabled" : "disabled")}." : "Failed to set microphone mute.", success ? null : "Failed to set microphone mute.", target: "mic", enabled: success ? enabled : null);
                return Task.FromResult(success);
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(SetMuteMicAsync), "cli-mute-mic-failed", ex);
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "mute-mic-on" : "mute-mic-off", success: false, skipped: false, summary: "Failed to set microphone mute.", reason: "Failed to set microphone mute.", target: "mic");
                return Task.FromResult(false);
            }
        }

        public Task<bool> ToggleMuteSoundAsync()
        {
            bool? current = TryGetDefaultPlaybackMute();
            if (!current.HasValue)
            {
                return Task.FromResult(false);
            }

            return SetMuteSoundAsync(!current.Value);
        }

        public Task<bool> SetMuteSoundAsync(bool enabled)
        {
            try
            {
                bool success = SetMuteSoundCore(enabled);
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "mute-sound-on" : "mute-sound-off", success, skipped: false, success ? $"Playback mute {(enabled ? "enabled" : "disabled")}." : "Failed to set playback mute.", success ? null : "Failed to set playback mute.", target: "sound", enabled: success ? enabled : null);
                return Task.FromResult(success);
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(SetMuteSoundAsync), "cli-mute-sound-failed", ex);
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "mute-sound-on" : "mute-sound-off", success: false, skipped: false, summary: "Failed to set playback mute.", reason: "Failed to set playback mute.", target: "sound");
                return Task.FromResult(false);
            }
        }

        public Task<bool> ToggleDeafenAsync()
        {
            bool? playbackMuted = TryGetDefaultPlaybackMute();
            bool? micMuted = TryGetDefaultCaptureMute();

            if (!playbackMuted.HasValue || !micMuted.HasValue)
            {
                return Task.FromResult(false);
            }

            bool next = !(playbackMuted.Value && micMuted.Value);
            return SetDeafenAsync(next);
        }

        public Task<bool> SetDeafenAsync(bool enabled)
        {
            try
            {
                bool micSuccess = SetMuteMicCore(enabled);
                bool soundSuccess = SetMuteSoundCore(enabled);
                bool success = micSuccess && soundSuccess;
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "deafen-on" : "deafen-off", success, skipped: false, success ? $"Deafen {(enabled ? "enabled" : "disabled")}." : "Failed to set deafen.", success ? null : "Failed to set deafen.", target: "deafen", enabled: success ? enabled : null);
                return Task.FromResult(success);
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(SetDeafenAsync), "cli-deafen-failed", ex);
                RecordCliActionHistory(ExecutionHistoryKind.Mute, enabled ? "deafen-on" : "deafen-off", success: false, skipped: false, summary: "Failed to set deafen.", reason: "Failed to set deafen.", target: "deafen");
                return Task.FromResult(false);
            }
        }

        /// <summary>
        /// Toggles the Windows "Listen to this device" state for the current default input endpoint.
        /// </summary>
        public bool ToggleListenToInput()
        {
            try
            {
                if (_audioOverrides?.TryToggleListenToInput != null)
                {
                    return _audioOverrides.TryToggleListenToInput();
                }

                HotkeysListenSettings listen = LoadSettings().Hotkeys.Listen;
                return AudioService.ToggleCurrentInputListenState(
                    listen.MonitorOutputDeviceId,
                    listen.MonitorOutputDeviceName,
                    listen.MonitorOutputDeviceStableId).Applied;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(ToggleListenToInput), "cli-listen-toggle-failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Sets the Windows "Listen to this device" state for the current default input endpoint.
        /// </summary>
        /// <remarks>
        /// This call is idempotent for CLI use: if the state is already applied, the operation still succeeds.
        /// </remarks>
        public bool SetListenToInput(bool enabled)
        {
            try
            {
                if (_audioOverrides?.TrySetListenToInput != null)
                {
                    return _audioOverrides.TrySetListenToInput(enabled);
                }

                HotkeysListenSettings listen = LoadSettings().Hotkeys.Listen;
                return AudioService.SetCurrentInputListenState(
                    listen.MonitorOutputDeviceId,
                    listen.MonitorOutputDeviceName,
                    enabled,
                    listen.MonitorOutputDeviceStableId).Applied;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(SetListenToInput), "cli-listen-set-failed", ex);
                return false;
            }
        }

        public (bool Success, string Output) GetVolume(bool playback, string? deviceId, bool jsonOutput, bool redactOutput = false) =>
            ExecuteVolume(playback, deviceId, null, jsonOutput, redactOutput, false);

        public Task<CliExecutionResult> ExecuteAppAudioAsync(CliCommand command) => CliAppAudioOperation.ExecuteAsync(command, GetLifetimeToken());
        public Task<CliExecutionResult> ExecuteAppRoutingAsync(CliCommand command)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
            return CliAppRoutingOperation.ExecuteAsync(command,
                _audioOverrides?.ApplicationRouting ?? new(AudioService.ReadApplicationRoutingAsync, AudioService.ChangeApplicationRoutingAsync, AudioService.CheckApplicationRoutingAsync), GetLifetimeToken());
        }

        public (bool Success, string Output) SetVolume(bool playback, string? deviceId, float percent, bool jsonOutput, bool redactOutput = false, bool relative = false) =>
            ExecuteVolume(playback, deviceId, percent, jsonOutput, redactOutput, relative);

        private (bool Success, string Output) ExecuteVolume(bool playback, string? selector, float? percent, bool json, bool redact, bool relative)
        {
            string kind = playback ? "master" : "mic";
            string failure = percent == null ? "volume-get-failed" : relative ? "volume-adjust-failed" : "volume-set-failed";
            string normalized = selector?.Trim() ?? string.Empty;
            if (!CliVolumeOperation.TryResolve(playback, normalized, () => playback ? GetActiveOutputDeviceInfos() : GetActiveInputDeviceInfos(), out string? id, out string? error))
                return (false, CliOutputFormatter.FormatVolumeError(kind, failure, error ?? "Failed to select volume endpoint.", json, normalized, redact));
            if (relative) id ??= GetCurrentDeviceId(playback);
            return CliVolumeOperation.Execute(playback, id, percent, relative, json, redact,
                (out value, out muted) => TryGetEndpointVolume(playback, id, out value, out muted),
                (value, out applied, out muted) => TrySetEndpointVolume(playback, id, value, out applied, out muted),
                () => HasDefaultEndpoint(playback, id)
                    ? $"Failed to {(percent == null ? "read" : relative ? "adjust" : "set")} {(playback ? "playback" : "recording")} volume."
                    : CliVolumeOperation.BuildUnavailableMessage(playback, id));
        }

        public string GetListenStatus(bool jsonOutput, bool redactOutput)
        {
            (bool? Enabled, string? MonitorTargetOutputDeviceName)? statusSnapshot = _audioOverrides?.GetListenStatusSnapshot?.Invoke();
            if (statusSnapshot.HasValue)
            {
                bool? currentInputListenEnabled = statusSnapshot.Value.Enabled;
                string? listenMonitorTargetOutputDeviceName = statusSnapshot.Value.MonitorTargetOutputDeviceName;
                bool targetUnavailable = false;
                if (!currentInputListenEnabled.HasValue || listenMonitorTargetOutputDeviceName == null)
                {
                    InputListenStatusSnapshot liveStatus = AudioService.GetCurrentInputListenStatus();
                    currentInputListenEnabled ??= liveStatus.Enabled;
                    if (listenMonitorTargetOutputDeviceName == null)
                    {
                        listenMonitorTargetOutputDeviceName = liveStatus.MonitorTargetOutputDeviceName;
                        targetUnavailable = liveStatus.MonitorTargetUnavailable;
                    }
                }

                return CliOutputFormatter.FormatListenStatus(currentInputListenEnabled, listenMonitorTargetOutputDeviceName, jsonOutput, redactOutput, targetUnavailable);
            }

            InputListenStatusSnapshot status = AudioService.GetCurrentInputListenStatus();
            return CliOutputFormatter.FormatListenStatus(status.Enabled, status.MonitorTargetOutputDeviceName, jsonOutput, redactOutput, status.MonitorTargetUnavailable);
        }

        public string? GetMuteStatus(string target, bool jsonOutput)
        {
            bool? enabled = target switch
            {
                "mic" => TryGetDefaultCaptureMute(),
                "sound" => TryGetDefaultPlaybackMute(),
                "deafen" => TryGetDefaultPlaybackMute() is bool sound && TryGetDefaultCaptureMute() is bool mic
                    ? sound && mic : null,
                _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown mute target."),
            };

            return enabled.HasValue ? CliOutputFormatter.FormatMuteStatus(target, enabled.Value, jsonOutput) : null;
        }

        private bool SetMuteMicCore(bool enabled)
        {
            if (_audioOverrides?.TrySetMicrophoneMute != null)
            {
                return _audioOverrides.TrySetMicrophoneMute(enabled);
            }

            return AudioService.SetMicrophoneMute(enabled).FullySucceeded;
        }

        private bool SetMuteSoundCore(bool enabled)
        {
            if (_audioOverrides?.TrySetPlaybackMute != null)
            {
                return _audioOverrides.TrySetPlaybackMute(enabled);
            }

            return AudioService.SetPlaybackMute(enabled).FullySucceeded;
        }

        private bool HasDefaultInputDevice()
        {
            try
            {
                if (_audioOverrides?.HasDefaultInputDevice != null)
                {
                    return _audioOverrides.HasDefaultInputDevice();
                }

                using var device = AudioService.GetDefaultRecordingDevice();
                return device != null;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(HasDefaultInputDevice), "cli-default-input-device-check-failed", ex);
                return false;
            }
        }

        private bool HasDefaultEndpoint(bool playback, string? deviceId)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    if (playback && _audioOverrides?.GetActiveOutputDeviceInfos != null)
                    {
                        return _audioOverrides.GetActiveOutputDeviceInfos().Any(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
                    }

                    if (!playback && _audioOverrides?.GetActiveInputDeviceInfos != null)
                    {
                        return _audioOverrides.GetActiveInputDeviceInfos().Any(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
                    }

                    if (playback)
                    {
                        using var targetDevice = AudioService.TryGetPlaybackDeviceById(deviceId);
                        return targetDevice != null;
                    }

                    using var targetInputDevice = AudioService.TryGetCaptureDeviceById(deviceId);
                    return targetInputDevice != null;
                }

                if (playback)
                {
                    if (_audioOverrides?.GetCurrentOutputDeviceId != null)
                    {
                        return !string.IsNullOrWhiteSpace(_audioOverrides.GetCurrentOutputDeviceId());
                    }

                    using var device = AudioService.GetDefaultPlaybackDevice();
                    return device != null;
                }

                if (_audioOverrides?.HasDefaultInputDevice != null)
                {
                    return _audioOverrides.HasDefaultInputDevice();
                }

                if (_audioOverrides?.GetCurrentInputDeviceId != null)
                {
                    return !string.IsNullOrWhiteSpace(_audioOverrides.GetCurrentInputDeviceId());
                }

                using var inputDevice = AudioService.GetDefaultRecordingDevice();
                return inputDevice != null;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(HasDefaultEndpoint), playback ? "cli-default-playback-endpoint-check-failed" : "cli-default-capture-endpoint-check-failed", ex);
                return false;
            }
        }

        private bool TryGetEndpointVolume(bool playback, string? deviceId, out float percent, out bool muted)
        {
            percent = 0f;
            muted = false;

            try
            {
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    if (playback && _audioOverrides?.GetPlaybackVolumeByDeviceId != null)
                    {
                        var (Success, Percent, Muted) = _audioOverrides.GetPlaybackVolumeByDeviceId(deviceId);
                        percent = Percent;
                        muted = Muted;
                        return Success;
                    }

                    if (!playback && _audioOverrides?.GetCaptureVolumeByDeviceId != null)
                    {
                        var (Success, Percent, Muted) = _audioOverrides.GetCaptureVolumeByDeviceId(deviceId);
                        percent = Percent;
                        muted = Muted;
                        return Success;
                    }

                    if (playback)
                    {
                        using var targetDevice = AudioService.TryGetPlaybackDeviceById(deviceId);
                        return EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, targetDevice, "cli-volume-get:master:device", out percent, out muted);
                    }

                    using var targetInputDevice = AudioService.TryGetCaptureDeviceById(deviceId);
                    return EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, targetInputDevice, "cli-volume-get:mic:device", out percent, out muted);
                }

                if (playback && _audioOverrides?.GetDefaultPlaybackVolume != null)
                {
                    var (Success, Percent, Muted) = _audioOverrides.GetDefaultPlaybackVolume();
                    percent = Percent;
                    muted = Muted;
                    return Success;
                }

                if (!playback && _audioOverrides?.GetDefaultCaptureVolume != null)
                {
                    var (Success, Percent, Muted) = _audioOverrides.GetDefaultCaptureVolume();
                    percent = Percent;
                    muted = Muted;
                    return Success;
                }

                if (playback)
                {
                    using var device = AudioService.GetDefaultPlaybackDevice();
                    return EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, device, "cli-volume-get:master", out percent, out muted);
                }

                using var inputDevice = AudioService.GetDefaultRecordingDevice();
                return EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, inputDevice, "cli-volume-get:mic", out percent, out muted);
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(TryGetEndpointVolume), playback ? "cli-volume-get-playback-failed" : "cli-volume-get-capture-failed", ex);
                return false;
            }
        }

        private bool TrySetEndpointVolume(bool playback, string? deviceId, float targetPercent, out float appliedPercent, out bool muted)
        {
            appliedPercent = 0f;
            muted = false;

            try
            {
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    if (playback && _audioOverrides?.TrySetPlaybackVolumeByDeviceId != null)
                    {
                        var (Success, Percent, Muted) = _audioOverrides.TrySetPlaybackVolumeByDeviceId(deviceId, targetPercent);
                        appliedPercent = Percent;
                        muted = Muted;
                        return Success;
                    }

                    if (!playback && _audioOverrides?.TrySetCaptureVolumeByDeviceId != null)
                    {
                        var (Success, Percent, Muted) = _audioOverrides.TrySetCaptureVolumeByDeviceId(deviceId, targetPercent);
                        appliedPercent = Percent;
                        muted = Muted;
                        return Success;
                    }

                    if (playback)
                    {
                        using var targetDevice = AudioService.TryGetPlaybackDeviceById(deviceId);
                        decimal? cap = AudioService.GetOutputVolumeCap(targetDevice);
                        int? balance = AudioService.GetOutputStereoBalance(targetDevice);
                        if (!EndpointVolumeOperations.TryApplyEndpointVolume(_logger, targetDevice, targetPercent, "cli-volume-set:master:device", muteAtZero: true, unmuteAboveZero: true, out appliedPercent, maxVolumePercent: cap, stereoBalancePercent: balance))
                        {
                            return false;
                        }

                        muted = appliedPercent <= 0f;
                        return true;
                    }

                    using var targetInputDevice = AudioService.TryGetCaptureDeviceById(deviceId);
                    if (!EndpointVolumeOperations.TryApplyEndpointVolume(_logger, targetInputDevice, targetPercent, "cli-volume-set:mic:device", muteAtZero: true, unmuteAboveZero: true, out appliedPercent))
                    {
                        return false;
                    }

                    muted = appliedPercent <= 0f;
                    return true;
                }

                if (playback && _audioOverrides?.TrySetPlaybackVolume != null)
                {
                    var (Success, Percent, Muted) = _audioOverrides.TrySetPlaybackVolume(targetPercent);
                    appliedPercent = Percent;
                    muted = Muted;
                    return Success;
                }

                if (!playback && _audioOverrides?.TrySetCaptureVolume != null)
                {
                    var (Success, Percent, Muted) = _audioOverrides.TrySetCaptureVolume(targetPercent);
                    appliedPercent = Percent;
                    muted = Muted;
                    return Success;
                }

                if (playback)
                {
                    using var device = AudioService.GetDefaultPlaybackDevice();
                    decimal? cap = AudioService.GetOutputVolumeCap(device);
                    int? balance = AudioService.GetOutputStereoBalance(device);
                    if (!EndpointVolumeOperations.TryApplyEndpointVolume(_logger, device, targetPercent, "cli-volume-set:master", muteAtZero: true, unmuteAboveZero: true, out appliedPercent, maxVolumePercent: cap, stereoBalancePercent: balance))
                    {
                        return false;
                    }

                    muted = appliedPercent <= 0f;
                    return true;
                }

                using var inputDevice = AudioService.GetDefaultRecordingDevice();
                if (!EndpointVolumeOperations.TryApplyEndpointVolume(_logger, inputDevice, targetPercent, "cli-volume-set:mic", muteAtZero: true, unmuteAboveZero: true, out appliedPercent))
                {
                    return false;
                }

                muted = appliedPercent <= 0f;
                return true;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(TrySetEndpointVolume), playback ? "cli-volume-set-playback-failed" : "cli-volume-set-capture-failed", ex);
                return false;
            }
        }

        private bool? TryGetDefaultPlaybackMute()
        {
            try
            {
                if (_audioOverrides?.GetDefaultPlaybackMute != null)
                {
                    return _audioOverrides.GetDefaultPlaybackMute();
                }

                using var device = AudioService.GetDefaultPlaybackDevice();
                return device?.AudioEndpointVolume.Mute;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(TryGetDefaultPlaybackMute), "cli-default-playback-mute-read-failed", ex);
                return null;
            }
        }

        private bool? TryGetDefaultCaptureMute()
        {
            try
            {
                if (_audioOverrides?.GetDefaultCaptureMute != null)
                {
                    return _audioOverrides.GetDefaultCaptureMute();
                }

                using var device = AudioService.GetDefaultRecordingDevice();
                return device?.AudioEndpointVolume.Mute;
            }
            catch (Exception ex)
            {
                LogAudioOperationFailure(nameof(TryGetDefaultCaptureMute), "cli-default-capture-mute-read-failed", ex);
                return null;
            }
        }

        private void LogAudioOperationFailure(string operation, string eventName, Exception ex)
        {
            _logger.Debug(
                "LocalHeadlessCommandRunner",
                () => $"{eventName} | exceptionType={ex.GetType().Name}",
                operation);
        }
    }
}
