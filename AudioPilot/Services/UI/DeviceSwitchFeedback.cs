namespace AudioPilot.Services.UI;

internal enum SwitchHint
{
    CommunicationsExcluded,
    Playback,
    Recording
}

internal static class DeviceSwitchFeedback
{
    internal static void ShowSwitchResult(this OverlayService overlay, AudioDeviceService audio,
        OverlayDeviceKind kind, string header, string deviceName, CancellationToken token = default)
    {
        if (kind is not (OverlayDeviceKind.Output or OverlayDeviceKind.Input))
        {
            overlay.Show(kind, header, deviceName);
            return;
        }

        bool output = kind == OverlayDeviceKind.Output;
        var scope = ManualSwitchReceipt.TakeScope(output);
        overlay.ShowSwitch(kind, header, deviceName, scope.CommunicationsExcluded,
            overlay.CanCheckAfterSwitch(kind) && scope is { PreviousDevice: { } previous, Destination: { } target }
                ? CreateCheck(audio, output, previous, target)
                : null, token);
    }

    private static Func<CancellationToken, Task<bool>> CreateCheck(AudioDeviceService audio, bool output, string previous, string target) =>
        cancellation => audio.HasStreamOnPreviousDeviceAsync(output, previous, target, cancellation);
}
