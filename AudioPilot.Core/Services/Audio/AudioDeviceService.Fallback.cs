using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio;

public partial class AudioDeviceService
{
    internal event Action<bool, IReadOnlyList<Role>?>? ExplicitRoleSwitch;

    internal void NotifyExplicitRoleSwitch(bool output, IReadOnlyList<Role>? roles) =>
        ExplicitRoleSwitch?.Invoke(output, roles);

    internal DeviceFallbackBackend CreateFallbackBackend() => new(
        ReadActiveDeviceInventory, ReadDefaultRole, IsCaptureBusy, AssignFallbackRole);

    private static string? ReadDefaultRole(bool output, Role role) => DeviceRoleSwitchEngine.ReadDefaultDeviceId(
        output ? GetDefaultPlaybackDeviceId : GetDefaultRecordingDeviceId, role);

    // Check activity only when a switch would otherwise occur. Read no session names or audio samples.
    private bool IsCaptureBusy()
    {
        using MMDeviceCollection devices = GetActiveCaptureDevices();
        int count = devices.Count;
        for (int i = 0; i < count; i++)
        {
            using MMDevice device = devices[i];
            using AudioSessionManager manager = device.AudioSessionManager;
            using SessionCollection sessions = manager.Sessions;
            int sessionCount = sessions.Count;
            for (int j = 0; j < sessionCount; j++)
            {
                using AudioSessionControl session = sessions[j];
                if (session.State == AudioSessionState.AudioSessionStateActive) return true;
            }
        }
        return false;
    }

    // A voluntary fallback must never queue behind or retry over an explicit switch.
    // Use one role write, without Bluetooth preflight, volume restoration or an implicit unmute.
    private bool? AssignFallbackRole(bool output, Role role, string expected, string target, Func<bool> stillCurrent)
    {
        if (_disposed || !(output ? _switchExecutionCoordinator.TryEnterOutput() : _switchExecutionCoordinator.TryEnterInput()))
            return null;
        try
        {
            using MMDevice? device = output ? TryGetPlaybackDeviceById(target) : TryGetCaptureDeviceById(target);
            if (device?.State != NAudio.CoreAudioApi.DeviceState.Active
                || !string.Equals(ReadDefaultRole(output, role), expected, StringComparison.OrdinalIgnoreCase)
                || _disposed || !stillCurrent()) return null;
            Interlocked.Increment(ref output ? ref _outputSwitchRevision : ref _inputSwitchRevision);
            ApplyConfiguredRole(target, role);
            return string.Equals(ReadDefaultRole(output, role), target, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (output) _switchExecutionCoordinator.ReleaseOutput();
            else _switchExecutionCoordinator.ReleaseInput();
        }
    }
}
