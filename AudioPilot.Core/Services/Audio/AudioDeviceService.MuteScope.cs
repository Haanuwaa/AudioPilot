using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal enum ScopeMute { Unavailable, Unmuted, Muted, Partial }

internal readonly record struct MuteObservation(bool? Primary, ScopeMute State)
{
    internal bool? Muted => State == ScopeMute.Unavailable ? null : State == ScopeMute.Muted;
    internal static ScopeMute Combine(bool muted, bool unmuted, bool failed) =>
        failed ? ScopeMute.Unavailable : muted ? unmuted ? ScopeMute.Partial : ScopeMute.Muted
        : unmuted ? ScopeMute.Unmuted : ScopeMute.Unavailable;

    internal string Label => State switch
    {
        ScopeMute.Muted => "muted",
        ScopeMute.Unmuted => "unmuted",
        ScopeMute.Partial => "partial",
        _ => "unavailable"
    };

    internal static MuteObservation Single(bool value) => new(value, value ? ScopeMute.Muted : ScopeMute.Unmuted);
}

internal sealed class MutePolicy(Role[] outputs, Role[] inputs, bool allOutputs, bool allInputs)
{
    private readonly Role[] _allOutputs = Complete(outputs);
    private readonly Role[] _allInputs = Complete(inputs);

    private static Role[] Complete(Role[] roles) => roles.Length == 3 ? roles
        : [.. roles.Union([Role.Multimedia, Role.Communications, Role.Console])];

    internal Role[] Roles(bool playback, bool deafen = false) => playback
        ? deafen || allOutputs ? _allOutputs : outputs
        : deafen || allInputs ? _allInputs : inputs;
}

public partial class AudioDeviceService
{
    private volatile MutePolicy _mutePolicy = new(DefaultOutputRoles, DefaultInputRoles, false, true);
    private readonly DeafenSession _deafenSession = new();

    private List<MMDevice?> GetMuteDevices(bool playback, bool deafen, out bool failed) =>
        _endpointQueryHelper.GetMuteDevices(playback ? DataFlow.Render : DataFlow.Capture,
            _mutePolicy.Roles(playback, deafen), out failed);

    internal ScopeMute ReadScopeMute(bool playback) => ReadMuteObservation(playback).State;

    internal bool ConfirmExplicitMute(bool playback)
    {
        if (TryGetMuteStateOverrideForTests(out bool output, out bool input)) return playback ? output : input;
        var devices = GetMuteDevices(playback, false, out bool failed);
        try
        {
            if (ObserveDevices(devices, playback, failed).State != ScopeMute.Muted) return false;
            // Claim the exact endpoints we verified, even though no write is needed.
            RecordEndpointMuteIntent(playback);
            CancelPendingUnmutes(devices);
            return true;
        }
        finally { foreach (var device in devices) device?.Dispose(); }
    }

    private void CancelPendingUnmutes(List<MMDevice?> devices)
    {
        foreach (var device in devices)
        {
            if (device == null) continue;
            // Losing one endpoint must not stop the mute on the other defaults.
            try { RoutineEndpointMuteService.CancelPendingUnmute(device.ID); }
            catch (Exception ex) { _logger.Debug("AudioDeviceService", () => $"mute-identity-unavailable | error={ex.GetType().Name}"); }
        }
    }

    internal MuteObservation ReadMuteObservation(bool playback, bool deafen = false, Action<MMDevice>? observePrimary = null)
    {
        if (TryGetMuteStateOverrideForTests(out bool output, out bool input))
            return MuteObservation.Single(playback ? output : input);
        var devices = GetMuteDevices(playback, deafen, out bool failed);
        try { return ObserveDevices(devices, playback, failed, observePrimary); }
        finally { foreach (var device in devices) device?.Dispose(); }
    }

    private MuteObservation ObserveDevices(List<MMDevice?> devices, bool playback, bool failed, Action<MMDevice>? observePrimary = null)
    {
        bool muted = false, unmuted = false;
        bool? primary = null;
        foreach (var device in devices)
        {
            if (device == null) continue;
            try
            {
                bool state = device.AudioEndpointVolume.Mute;
                muted |= state;
                unmuted |= !state;
                if (ReferenceEquals(device, devices[0]))
                {
                    primary = state;
                    observePrimary?.Invoke(device);
                }
            }
            catch (Exception ex)
            {
                failed = true;
                _logger.Debug("AudioDeviceService", () => $"mute-read-failed | playback={playback} error={ex.GetType().Name}");
            }
        }
        return new(primary, MuteObservation.Combine(muted, unmuted, failed));
    }

    internal MuteOperationResult ToggleScopeMute(bool playback, MuteEditCapture? capture, out bool mute)
    {
        if (TryGetMuteStateOverrideForTests(out bool output, out bool input))
        {
            mute = !(playback ? output : input);
            return playback ? SetPlaybackMute(mute, capture) : SetMicrophoneMute(mute);
        }
        return ApplyScopeMute(playback, null, capture, out mute);
    }

    private MuteOperationResult ApplyScopeMute(bool playback, bool mute, MuteEditCapture? capture) =>
        ApplyScopeMute(playback, mute, capture, out _);

    private MuteOperationResult ApplyScopeMute(bool playback, bool? requested, MuteEditCapture? capture, out bool mute)
    {
        mute = requested ?? true;
        if (_disposed) return default;
        var devices = GetMuteDevices(playback, false, out bool failed);
        try
        {
            if (requested == null)
            {
                // A role can change during a toggle. Only write to the endpoints we actually read.
                if (ObserveDevices(devices, playback, failed).Muted is not bool current) return default;
                mute = !current;
                RecordEndpointMuteIntent(playback);
            }
            if (mute) CancelPendingUnmutes(devices);
            else
            {
                if (failed) return new(1, 0, 1);
                // Preflight every default before unmuting any member of the group.
                if (playback && devices.Exists(device => device != null && ExceedsOutputCap(device))) return new(1, 0, 1);
            }
            var result = _volumeService.ApplyMuteToDevices([.. devices.OfType<MMDevice>()], mute,
                playback ? "playback" : "recording", playback ? nameof(SetPlaybackMute) : nameof(SetMicrophoneMute), capture);
            return failed ? MuteOperationResult.Combine(result, new(1, 0, 1)) : result;
        }
        finally { foreach (var device in devices) device?.Dispose(); }
    }

    internal bool HasDeafenSession => _deafenSession.Active;

    internal MuteOperationResult ApplyDeafen(bool playback, bool enabled)
    {
        if (_disposed) return default;
        if (TryGetMuteStateOverrideForTests(out bool output, out bool input))
            return _deafenSession.ApplyTest(playback, enabled, playback ? output : input,
                playback ? SetPlaybackMute : SetMicrophoneMute);

        var devices = GetMuteDevices(playback, true, out bool failed);
        try
        {
            var result = _deafenSession.Apply(playback, enabled, devices.OfType<MMDevice>().Select(d => d.ID),
                id => RoutineEndpointMuteService.Apply(this, _logger, playback, id, true, true, "deafen",
                    (output, muted) => muted ? null : RestoreGuard(output, id)),
                id => devices.Find(d => d?.ID == id)?.AudioEndpointVolume.Mute == true);
            return failed ? MuteOperationResult.Combine(result, new(1, 0, 1)) : result;
        }
        finally { foreach (var device in devices) device?.Dispose(); }

        string? RestoreGuard(bool output, string id)
        {
            if (_disposed || ResolveSwitchMuteOverride?.Invoke(output, false) != false) return "blocked";
            using var device = output ? TryGetPlaybackDeviceById(id) : TryGetCaptureDeviceById(id);
            if (device?.State != DeviceState.Active) return "disconnected";
            return output && ExceedsOutputCap(device) ? "volume-cap" : null;
        }
    }

    internal bool ExceedsOutputCap(MMDevice device) => GetOutputVolumeCap(device) is decimal cap &&
        !OutputVolumeCapPolicy.IsSafeToUnmute(device.AudioEndpointVolume.MasterVolumeLevelScalar, cap);
}
