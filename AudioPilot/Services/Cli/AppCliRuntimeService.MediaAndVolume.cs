using AudioPilot.Cli;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Cli;

internal sealed partial class AppCliRuntimeService
{
    internal async Task<CliExecutionResult> ExecuteApplicationRoutingAsync(
        CliCommand command,
        CancellationToken cancellationToken,
        ApplicationRoutingOperations? routing = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if (_callbacks.Host.IsUnavailable()) throw new OperationCanceledException(linked.Token);
        return await CliAppRoutingOperation.ExecuteAsync(
            command,
            routing ?? new(_audio.ReadApplicationRoutingAsync, _audio.ChangeApplicationRoutingAsync,
                _audio.CheckApplicationRoutingAsync, _audio.CheckDeviceRoutingAsync),
            linked.Token,
            _callbacks.Audio.RunManualApplicationRoutingAsync);
    }

    internal Task RefreshAsync() => _callbacks.Host.RefreshDevicesAsync();

    internal void MediaPlayPause() => AudioCommandCoordinator.MediaPlayPause();
    internal void MediaNextTrack() => AudioCommandCoordinator.MediaNextTrack();
    internal void MediaPreviousTrack() => AudioCommandCoordinator.MediaPreviousTrack();

    internal Task<MediaSeekResult> MediaSeekAsync(bool backward, decimal? seconds, CancellationToken cancellationToken = default) =>
        AudioCommandCoordinator.MediaSeekAsync(backward, seconds, cancellationToken: cancellationToken);

    internal Task<MediaPlaybackResult> MediaSetPlayingAsync(bool playing, CancellationToken cancellationToken = default) =>
        AudioCommandCoordinator.MediaSetPlayingAsync(playing, cancellationToken);

    internal void ShowCurrentTrack() => AudioCommandCoordinator.ShowCurrentTrack();

    internal async Task<string> GetMediaStatusAsync(bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, cancellationToken);
        MediaOverlaySessionSnapshot snapshot = await AudioCommandCoordinator.GetCurrentMediaSnapshotAsync(throwOnCaptureFailure: true, linked.Token);
        return CliOutputFormatter.FormatMediaStatus(snapshot, jsonOutput, redactOutput);
    }

    internal Task<bool> ToggleMuteInputAsync(CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync("mute-input-toggle", "input", !_callbacks.Audio.GetMuteState("input"), cancellationToken);

    internal Task<bool> SetMuteInputAsync(bool enabled, CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync(enabled ? "mute-input-on" : "mute-input-off", "input", enabled, cancellationToken);

    internal Task<bool> ToggleMuteOutputAsync(CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync("mute-output-toggle", "output", !_callbacks.Audio.GetMuteState("output"), cancellationToken);

    internal Task<bool> SetMuteOutputAsync(bool enabled, CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync(enabled ? "mute-output-on" : "mute-output-off", "output", enabled, cancellationToken);

    internal Task<bool> ToggleDeafenAsync(CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync("deafen-toggle", "deafen", !_callbacks.Audio.GetMuteState("deafen"), cancellationToken);

    internal Task<bool> SetDeafenAsync(bool enabled, CancellationToken cancellationToken = default) =>
        _callbacks.Audio.ApplyCliMuteAsync(enabled ? "deafen-on" : "deafen-off", "deafen", enabled, cancellationToken);

    internal bool ToggleListenToInput() => AudioCommandCoordinator.ToggleListenToInput();

    internal bool SetListenToInput(bool enabled) => AudioCommandCoordinator.SetListenToInput(enabled);

    internal string GetMuteStatus(string target, bool jsonOutput) =>
        CliOutputFormatter.FormatMuteStatus(target, _callbacks.Audio.GetMuteState(target), jsonOutput);

    internal (bool Success, string Output) GetVolume(bool playback, string? deviceId, bool jsonOutput, bool redactOutput = false) =>
        ExecuteVolume(playback, deviceId, null, jsonOutput, redactOutput, false);

    internal (bool Success, string Output) SetVolume(bool playback, string? deviceId, float percent, bool jsonOutput, bool redactOutput = false, bool relative = false) =>
        ExecuteVolume(playback, deviceId, percent, jsonOutput, redactOutput, relative);

    internal string GetListenStatus(bool jsonOutput, bool redactOutput = false)
    {
        InputListenStatusSnapshot status = _audio.GetCurrentInputListenStatus();
        return CliOutputFormatter.FormatListenStatus(status.Enabled, status.MonitorTargetOutputDeviceName, jsonOutput, redactOutput, status.MonitorTargetUnavailable);
    }

    // Share the audio worker with microphone holds so preserving mute cannot overwrite a newer hold transition.
    internal (bool Success, float Percent, bool Muted) ApplyEndpointVolume(MMDevice device, bool playback, float percent) =>
        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            if (!AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var endpoint, "cli-volume")) return (false, 0f, false);
            bool deafen = _callbacks.Audio.GetMuteState("deafen");
            bool preserveMute = deafen || (!playback && _callbacks.Audio.IsMicrophoneHoldControlling());
            decimal? cap = playback ? _audio.GetOutputVolumeCap(device) : null;
            int? balance = playback ? _audio.GetOutputStereoBalance(device) : null;
            uint? speakerMask = playback && balance is int sb && sb != 0
                ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device)
                : null;
            bool applied = EndpointVolumeOperations.TryApplyEndpointVolume(endpoint, percent, !preserveMute, !preserveMute, out float appliedPercent, maxVolumePercent: cap, stereoBalancePercent: balance, physicalSpeakerMask: speakerMask);
            if (deafen && !endpoint.Mute) endpoint.Mute = true;
            return (applied, appliedPercent, endpoint.Mute);
        });

    private (bool Success, string Output) ExecuteVolume(bool playback, string? selector, float? percent, bool json, bool redact, bool relative)
    {
        string failure = percent == null ? "volume-get-failed" : relative ? "volume-adjust-failed" : "volume-set-failed";
        string action = percent == null ? "read" : relative ? "adjust" : "set";
        return ExecuteVolumeAction(
            playback,
            selector,
            json,
            redact,
            failure,
            action,
            $"cli-{failure}",
            nameof(ExecuteVolume),
            (kind, description, id, device) => CliVolumeOperation.Execute(
                playback,
                relative ? device.ID : id,
                percent,
                relative,
                json,
                redact,
                (out value, out muted) => EndpointVolumeOperations.TryGetEndpointVolumeState(_logger, device, $"cli-volume:{kind}", out value, out muted),
                (value, out applied, out muted) =>
                {
                    var (success, appliedPercent, isMuted) = ApplyEndpointVolume(device, playback, value);
                    applied = appliedPercent;
                    muted = isMuted;
                    return success;
                },
                () => $"Failed to {action} {description} volume.",
                (applied, muted) =>
                {
                    if ((!relative && string.IsNullOrWhiteSpace(id)) || IsCurrentDefaultVolumeEndpoint(playback, device))
                        _callbacks.Audio.ProjectEndpointVolumeState(playback ? AudioMixerMode.Output : AudioMixerMode.Input, device.ID, applied, muted);
                }));
    }

    private (bool Success, string Output) ExecuteVolumeAction(
        bool playback,
        string? deviceId,
        bool jsonOutput,
        bool redactOutput,
        string failureDiagCode,
        string actionDescription,
        string logOperationName,
        string callerName,
        Func<string, string, string?, MMDevice, (bool Success, string Output)> execute)
    {
        string kind = playback ? "output" : "input";
        string targetDescription = CliVolumeOperation.DirectionLabel(playback, jsonOutput);
        string normalizedDeviceId = string.IsNullOrWhiteSpace(deviceId) ? string.Empty : deviceId.Trim();
        if (!CliVolumeOperation.TryResolve(playback, normalizedDeviceId, () => playback ? _callbacks.Devices.GetActiveOutputDevices() : _callbacks.Devices.GetActiveInputDevices(), out string? resolvedDeviceId, out string? selectorError))
        {
            return (false, CliOutputFormatter.FormatVolumeError(kind, failureDiagCode, selectorError ?? $"Failed to {actionDescription} {targetDescription} volume.", jsonOutput, normalizedDeviceId, redactOutput));
        }

        try
        {
            using var device = GetVolumeEndpoint(playback, resolvedDeviceId);
            if (device == null)
            {
                return (false, CliOutputFormatter.FormatVolumeError(kind, failureDiagCode, CliVolumeOperation.BuildUnavailableMessage(playback, resolvedDeviceId, jsonOutput), jsonOutput, resolvedDeviceId, redactOutput));
            }

            return execute(kind, targetDescription, resolvedDeviceId, device);
        }
        catch (Exception ex)
        {
            _logger.Warning("AppViewModel", $"{logOperationName}:{targetDescription}", callerName, ex);
            return (false, CliOutputFormatter.FormatVolumeError(kind, failureDiagCode, $"Failed to {actionDescription} {targetDescription} volume.", jsonOutput, resolvedDeviceId, redactOutput));
        }
    }

    private MMDevice? GetVolumeEndpoint(bool playback, string? resolvedDeviceId)
    {
        return playback
            ? string.IsNullOrWhiteSpace(resolvedDeviceId)
                ? _audio.TryGetDefaultPlaybackDevice()
                : _audio.TryGetPlaybackDeviceById(resolvedDeviceId)
            : string.IsNullOrWhiteSpace(resolvedDeviceId)
                ? _audio.GetDefaultRecordingDevice()
                : _audio.TryGetCaptureDeviceById(resolvedDeviceId);
    }

    private bool IsCurrentDefaultVolumeEndpoint(bool playback, MMDevice selectedDevice)
    {
        try
        {
            using MMDevice? defaultDevice = playback
                ? _audio.TryGetDefaultPlaybackDevice()
                : _audio.GetDefaultRecordingDevice();
            return defaultDevice != null
                && string.Equals(defaultDevice.ID, selectedDevice.ID, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(Logging.LogLevel.Trace))
            {
                _logger.Trace("AppViewModel", () => $"cli-volume-default-match-failed | playback={playback} error={ex.GetType().Name}");
            }

            return false;
        }
    }
}
