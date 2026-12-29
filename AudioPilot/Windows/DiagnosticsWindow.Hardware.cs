using System.Windows;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot;

internal sealed record HardwareStatus(HotkeyRuntimeSnapshot Hotkeys, MidiSettings Policy, bool FeedbackUnavailable);

public partial class DiagnosticsWindow
{
    internal Func<HardwareStatus>? ReadHardware { get; set; }
    internal Func<Task>? RetryMidiInput { get; set; }

    private void ControllerDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || ReadHardware == null) return;
        var details = new ControllerDetailsWindow(_localization, ReadHardware) { RetryMidiInput = RetryMidiInput };
        DialogWindowHelper.ShowOwnedDialog(details, this);
    }
}
