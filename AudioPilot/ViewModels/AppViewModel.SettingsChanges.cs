using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    internal static SettingsFeedbackTabs GetChangedDeviceSaveTabs(Settings? before, Settings after)
    {
        if (before == null) return SettingsFeedbackTabs.None;
        SettingsFeedbackTabs tabs = SettingsFeedbackTabs.None;
        if (!AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(before.DeviceSwitching.Output.CycleDevices, after.DeviceSwitching.Output.CycleDevices)
            || !AreHotkeyStringsEquivalent(before.DeviceSwitching.Output.SwitchHotkey, after.DeviceSwitching.Output.SwitchHotkey)
            || before.DeviceSwitching.Output.HotkeysEnabled != after.DeviceSwitching.Output.HotkeysEnabled)
            tabs |= SettingsFeedbackTabs.Output;
        if (!AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(before.DeviceSwitching.Input.CycleDevices, after.DeviceSwitching.Input.CycleDevices)
            || !AreHotkeyStringsEquivalent(before.DeviceSwitching.Input.SwitchHotkey, after.DeviceSwitching.Input.SwitchHotkey)
            || before.DeviceSwitching.Input.HotkeysEnabled != after.DeviceSwitching.Input.HotkeysEnabled)
            tabs |= SettingsFeedbackTabs.Input;
        return tabs;
    }

    private IEnumerable<string> EnumerateDeviceSettingChanges(Settings saved, bool output)
    {
        if (!AppSettingsWorkflowCoordinator.AreCycleListsEquivalent(output ? OutputCycleDevices : InputCycleDevices,
            output ? saved.DeviceSwitching.Output.CycleDevices : saved.DeviceSwitching.Input.CycleDevices)) yield return "Device order";
        if (!AreHotkeyStringsEquivalent(output ? Hotkey.ToHotkeyString() : InputHotkey.ToHotkeyString(),
            output ? saved.DeviceSwitching.Output.SwitchHotkey : saved.DeviceSwitching.Input.SwitchHotkey)) yield return "Switching hotkey";
        if ((output ? OutputHotkeysEnabled : InputHotkeysEnabled) != (output ? saved.DeviceSwitching.Output.HotkeysEnabled : saved.DeviceSwitching.Input.HotkeysEnabled)) yield return "Hotkeys enabled";
        if (PreserveAudioLevels != saved.DeviceSwitching.PreserveAudioLevels) yield return "Preserve audio levels";
        if (KeepMuteStateWhenSwitching != saved.DeviceSwitching.KeepMuteStateWhenSwitching) yield return "Preserve mute state";
        if (OverlayEnabled != saved.Overlay.Enabled) yield return "Overlay enabled";
        if (OverlayPosition != saved.Overlay.Position) yield return "Overlay position";
        if (!double.TryParse(OverlayDurationSecondsText, out double seconds) || Math.Abs(seconds - saved.Overlay.DurationSeconds) > 0.001) yield return "Overlay duration";
    }

    private IEnumerable<string> EnumerateRoutineChanges(Settings saved)
    {
        var current = Routines.OfType<AudioRoutine>().ToList();
        var previous = saved.Routines.Items?.OfType<AudioRoutine>().ToList() ?? [];
        var currentIds = current.Select(routine => routine.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var savedIds = previous.Select(routine => routine.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (currentIds.Except(savedIds, StringComparer.OrdinalIgnoreCase).Any()) yield return "Added routines";
        if (savedIds.Except(currentIds, StringComparer.OrdinalIgnoreCase).Any()) yield return "Removed routines";
        var common = current.Where(routine => savedIds.Contains(routine.Id)).ToList();
        var previousCommon = previous.Where(routine => currentIds.Contains(routine.Id)).ToList();
        if (!common.Select(routine => routine.Id).SequenceEqual(previousCommon.Select(routine => routine.Id), StringComparer.OrdinalIgnoreCase)) yield return "Routine order";
        var savedById = previous.GroupBy(routine => routine.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        if (!AreRoutineListsEquivalent(common, common.Select(routine => savedById[routine.Id]))) yield return "Routine options";
    }
}
