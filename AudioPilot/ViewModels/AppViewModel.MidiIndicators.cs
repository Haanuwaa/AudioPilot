using System.Windows;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    internal bool ReadMidiIndicator(MidiIndicator indicator) => indicator.State switch
    {
        MidiIndicatorState.Deafen => Deafen,
        MidiIndicatorState.AutomaticPaused => _routineRuntime.Lifetime.AutomaticPaused,
        MidiIndicatorState.Routine when indicator.RoutineId is string id => _routineRuntime.Lifetime.HasPublishableSession(id),
        _ => false,
    };

    internal void EditMidiIndicators(Window owner)
    {
        SettingsEditor.CancelMidiVolumeLearn();
        var before = SettingsEditor.SettingsMidiIndicatorsDraft;
        var dialog = new MidiIndicatorWindow(Localization, before, SettingsEditor.BuildMidiVolumeMappingModels(),
            CurrentSettings?.Routines.Items ?? []);
        if (DialogWindowHelper.ShowOwnedDialog(dialog, owner) == true && !ShutdownToken.IsCancellationRequested
            && ReferenceEquals(before, SettingsEditor.SettingsMidiIndicatorsDraft))
            SettingsEditor.SettingsMidiIndicatorsDraft = dialog.Indicators;
    }
}
