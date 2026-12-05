using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Coordinators
{
    internal readonly record struct SaveEditState(
        string CurrentOutputHotkey,
        string CurrentInputHotkey,
        bool OutputEdited,
        bool InputEdited,
        bool OutputCleared,
        bool InputCleared);

    internal readonly record struct ApplySettingsBuildInput(
        string OutputReverseSwitchHotkey,
        bool OutputHotkeysEnabled,
        string InputReverseSwitchHotkey,
        bool InputHotkeysEnabled,
        IReadOnlyList<string> OutputSwitchRoles,
        IReadOnlyList<string> InputSwitchRoles,
        bool AutoSaveEnabled,
        bool PlayAppSounds,
        bool RunAtStartup,
        string ToggleAppVisibilityHotkey,
        string ShowCurrentTrackHotkey,
        string PlayPauseHotkey,
        string NextTrackHotkey,
        string PreviousTrackHotkey,
        string MuteMicHotkey,
        string MuteSoundHotkey,
        string DeafenHotkey,
        string ListenToInputHotkey,
        string MasterVolumeUpHotkey,
        string MasterVolumeDownHotkey,
        string MicVolumeUpHotkey,
        string MicVolumeDownHotkey,
        decimal MasterVolumeStepPercent,
        decimal MicVolumeStepPercent,
        string ListenMonitorOutputDeviceId,
        string ListenMonitorOutputDeviceName,
        IReadOnlyList<CycleDevice> AvailableOutputDevices,
        bool PreserveAudioLevels,
        bool BluetoothReconnectEnabled,
        DeviceReferenceFileMode DeviceReferenceFileMode,
        bool OverlayEnabled,
        AppTheme Theme,
        string LogLevel,
        bool RedactLogContent,
        bool AutoScrollToMixerOnRestore,
        OverlayPosition OverlayPosition,
        double OverlayDurationSeconds,
        bool UseScheduledStartup = false,
        bool CheckForUpdates = false,
        string SeekForwardHotkey = "",
        string SeekBackwardHotkey = "",
        decimal SeekStepSeconds = MediaSeekStep.DefaultSeconds,
        string ShowAudioStatusHotkey = "",
        string ForegroundVolumeUpHotkey = "",
        string ForegroundVolumeDownHotkey = "",
        string ForegroundMuteHotkey = "",
        string PushToTalkHotkey = "",
        string HoldToMuteHotkey = "",
        decimal ForegroundVolumeStepPercent = VolumePercent.DefaultStep,
        bool PushToTalkEnabled = false,
        bool KeepMuteStateWhenSwitching = true,
        string QuickDevicePickerHotkey = "",
        string? ListenMonitorOutputDeviceStableId = null,
        bool SuppressDeviceStartupWarnings = false,
        string VolumeMixerHotkey = "",
        StartupTrayBehavior StartInTray = StartupTrayBehavior.WindowsStartupOnly,
        CloseButtonBehavior CloseButtonBehavior = CloseButtonBehavior.Exit,
        TrayLeftClickAction TrayLeftClickAction = TrayLeftClickAction.ToggleWindow,
        TrayLeftClickAction TrayDoubleClickAction = TrayLeftClickAction.None,
        MinimizeButtonBehavior MinimizeButtonBehavior = MinimizeButtonBehavior.HideToTray,
        OverlayMonitorMode OverlayMonitorMode = OverlayMonitorMode.Cursor,
        bool ShowDeviceHotplugOverlays = true);

    internal readonly record struct SaveSettingsBuildInput(
        IReadOnlyList<CycleDevice> OutputCycleDevices,
        IReadOnlyList<CycleDevice> InputCycleDevices,
        IReadOnlyList<CycleDevice> AvailableOutputDevices,
        IReadOnlyList<CycleDevice> AvailableInputDevices,
        SaveEditState EditState,
        string CurrentOutputReverseHotkey,
        string CurrentInputReverseHotkey,
        bool OutputHotkeysEnabled,
        bool InputHotkeysEnabled,
        bool RunAtStartup,
        bool PreserveAudioLevels,
        bool OverlayEnabled,
        OverlayPosition OverlayPosition,
        double OverlayDurationSeconds,
        bool RedactLogContent,
        bool KeepMuteStateWhenSwitching = true);

    internal static class AppSettingsWorkflowCoordinator
    {
        internal static Settings CloneSettings(Settings? source)
        {
            var defaults = new Settings();
            if (source == null)
            {
                return defaults;
            }

            return new Settings
            {
                SchemaVersion = source.SchemaVersion,
                App = AppSettings.Clone(source.App),
                Startup = StartupSettings.Clone(source.Startup),
                Updates = UpdateSettings.Clone(source.Updates),
                Diagnostics = DiagnosticsSettings.Clone(source.Diagnostics),
                DeviceSwitching = DeviceSwitchingSettings.Clone(source.DeviceSwitching),
                Hotkeys = HotkeysSettings.Clone(source.Hotkeys),
                Routines = RoutinesSettings.Clone(source.Routines),
                Overlay = OverlaySettings.Clone(source.Overlay),
                AdvancedTuning = AdvancedTuningSettings.Clone(source.AdvancedTuning),
            };
        }

        internal static SaveEditState BuildSaveEditState(
            IEnumerable<CycleDevice> outputCycleDevices,
            IEnumerable<CycleDevice> inputCycleDevices,
            string currentOutputHotkey,
            string currentInputHotkey,
            bool outputHotkeysEnabled,
            bool inputHotkeysEnabled,
            Settings? cachedSettings)
        {
            bool outputEdited =
                !AreCycleListsEquivalent(outputCycleDevices, cachedSettings?.DeviceSwitching.Output.CycleDevices) ||
                !string.Equals(currentOutputHotkey, cachedSettings?.DeviceSwitching.Output.SwitchHotkey ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                outputHotkeysEnabled != (cachedSettings?.DeviceSwitching.Output.HotkeysEnabled ?? true);

            bool inputEdited =
                !AreCycleListsEquivalent(inputCycleDevices, cachedSettings?.DeviceSwitching.Input.CycleDevices) ||
                !string.Equals(currentInputHotkey, cachedSettings?.DeviceSwitching.Input.SwitchHotkey ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                inputHotkeysEnabled != (cachedSettings?.DeviceSwitching.Input.HotkeysEnabled ?? true);

            bool hadSavedOutputDevices = (cachedSettings?.DeviceSwitching.Output.CycleDevices?.Count ?? 0) > 0;
            bool hadSavedInputDevices = (cachedSettings?.DeviceSwitching.Input.CycleDevices?.Count ?? 0) > 0;
            bool outputCleared = outputEdited && !HasAnyValidCycleDevice(outputCycleDevices) && hadSavedOutputDevices;
            bool inputCleared = inputEdited && !HasAnyValidCycleDevice(inputCycleDevices) && hadSavedInputDevices;

            return new SaveEditState(
                currentOutputHotkey,
                currentInputHotkey,
                outputEdited,
                inputEdited,
                outputCleared,
                inputCleared);
        }

        internal static Settings BuildAppliedSettings(Settings? cachedSettings, ApplySettingsBuildInput input)
        {
            Settings newSettings = CloneSettings(cachedSettings);
            newSettings.DeviceSwitching.Output.SwitchRoles = [.. input.OutputSwitchRoles];
            newSettings.DeviceSwitching.Input.SwitchRoles = [.. input.InputSwitchRoles];
            newSettings.App.AutoSaveEnabled = input.AutoSaveEnabled;
            newSettings.Startup.UseTaskScheduler = input.UseScheduledStartup;
            newSettings.Startup.StartInTray = input.StartInTray;
            newSettings.Updates.CheckAutomatically = input.CheckForUpdates;
            newSettings.App.PlayAppSounds = input.PlayAppSounds;
            newSettings.DeviceSwitching.Output.ReverseSwitchHotkey = input.OutputReverseSwitchHotkey;
            newSettings.DeviceSwitching.Output.HotkeysEnabled = input.OutputHotkeysEnabled;
            newSettings.DeviceSwitching.Input.ReverseSwitchHotkey = input.InputReverseSwitchHotkey;
            newSettings.DeviceSwitching.Input.HotkeysEnabled = input.InputHotkeysEnabled;
            newSettings.Startup.Enabled = input.RunAtStartup;
            newSettings.Hotkeys.App.ToggleAppVisibility = input.ToggleAppVisibilityHotkey;
            newSettings.Hotkeys.App.ShowAudioStatus = input.ShowAudioStatusHotkey;
            newSettings.Hotkeys.App.QuickDevicePicker = input.QuickDevicePickerHotkey;
            newSettings.Hotkeys.App.VolumeMixer = input.VolumeMixerHotkey;
            newSettings.Hotkeys.Media.ShowCurrentTrack = input.ShowCurrentTrackHotkey;
            newSettings.Hotkeys.Media.PlayPause = input.PlayPauseHotkey;
            newSettings.Hotkeys.Media.NextTrack = input.NextTrackHotkey;
            newSettings.Hotkeys.Media.PreviousTrack = input.PreviousTrackHotkey;
            newSettings.Hotkeys.Media.SeekForward = input.SeekForwardHotkey;
            newSettings.Hotkeys.Media.SeekBackward = input.SeekBackwardHotkey;
            newSettings.Hotkeys.Media.SeekStepSeconds = input.SeekStepSeconds;
            newSettings.Hotkeys.Mute.Mic = input.MuteMicHotkey;
            newSettings.Hotkeys.Mute.Sound = input.MuteSoundHotkey;
            newSettings.Hotkeys.Mute.Deafen = input.DeafenHotkey;
            newSettings.Hotkeys.Listen.ListenToInput = input.ListenToInputHotkey;
            newSettings.Hotkeys.Volume.MasterUp = input.MasterVolumeUpHotkey;
            newSettings.Hotkeys.Volume.MasterDown = input.MasterVolumeDownHotkey;
            newSettings.Hotkeys.Volume.MicUp = input.MicVolumeUpHotkey;
            newSettings.Hotkeys.Volume.MicDown = input.MicVolumeDownHotkey;
            newSettings.Hotkeys.Volume.ForegroundUp = input.ForegroundVolumeUpHotkey;
            newSettings.Hotkeys.Volume.ForegroundDown = input.ForegroundVolumeDownHotkey;
            newSettings.Hotkeys.Volume.ForegroundMute = input.ForegroundMuteHotkey;
            newSettings.Hotkeys.Mute.PushToTalk = input.PushToTalkHotkey;
            newSettings.Hotkeys.Mute.PushToTalkEnabled = input.PushToTalkEnabled;
            newSettings.Hotkeys.Mute.HoldToMute = input.HoldToMuteHotkey;
            newSettings.Hotkeys.Volume.ForegroundVolumeStepPercent = input.ForegroundVolumeStepPercent;
            newSettings.Hotkeys.Volume.MasterVolumeStepPercent = input.MasterVolumeStepPercent;
            newSettings.Hotkeys.Volume.MicVolumeStepPercent = input.MicVolumeStepPercent;
            CycleDevice resolvedListenMonitorOutput = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
                new CycleDevice
                {
                    Id = input.ListenMonitorOutputDeviceId,
                    Name = input.ListenMonitorOutputDeviceName,
                    StableId = input.ListenMonitorOutputDeviceStableId,
                },
                input.AvailableOutputDevices);
            newSettings.Hotkeys.Listen.MonitorOutputDeviceId = resolvedListenMonitorOutput.Id;
            newSettings.Hotkeys.Listen.MonitorOutputDeviceStableId = string.IsNullOrWhiteSpace(resolvedListenMonitorOutput.Id)
                ? null : resolvedListenMonitorOutput.StableId;
            newSettings.Hotkeys.Listen.MonitorOutputDeviceName = string.IsNullOrWhiteSpace(resolvedListenMonitorOutput.Id)
                ? string.Empty
                : resolvedListenMonitorOutput.Name;
            newSettings.DeviceSwitching.PreserveAudioLevels = input.PreserveAudioLevels;
            newSettings.DeviceSwitching.KeepMuteStateWhenSwitching = input.KeepMuteStateWhenSwitching;
            newSettings.DeviceSwitching.BluetoothReconnectEnabled = input.BluetoothReconnectEnabled;
            newSettings.Diagnostics.DeviceReferenceFileMode = input.DeviceReferenceFileMode;
            newSettings.Overlay.Enabled = input.OverlayEnabled;
            newSettings.App.Theme = input.Theme;
            newSettings.Diagnostics.LogLevel = input.LogLevel;
            newSettings.Diagnostics.RedactLogContent = input.RedactLogContent;
            newSettings.App.AutoScrollToMixerOnRestore = input.AutoScrollToMixerOnRestore;
            newSettings.App.CloseButtonBehavior = input.CloseButtonBehavior;
            newSettings.App.MinimizeButtonBehavior = input.MinimizeButtonBehavior;
            newSettings.App.TrayLeftClickAction = input.TrayLeftClickAction;
            newSettings.App.TrayDoubleClickAction = input.TrayDoubleClickAction;
            newSettings.Startup.SuppressDeviceWarnings = input.SuppressDeviceStartupWarnings;
            newSettings.Overlay.Position = input.OverlayPosition;
            newSettings.Overlay.MonitorMode = input.OverlayMonitorMode;
            newSettings.Overlay.DurationSeconds = input.OverlayDurationSeconds;
            newSettings.Overlay.ShowDeviceHotplugOverlays = input.ShowDeviceHotplugOverlays;
            return newSettings;
        }

        internal static Settings BuildSavedSettings(Settings? cachedSettings, SaveSettingsBuildInput input)
        {
            Settings newSettings = CloneSettings(cachedSettings);
            newSettings.DeviceSwitching.Output.CycleDevices = input.EditState.OutputCleared
                ? []
                : AppViewModelDeviceCycleHelper.ReconcilePersistedCycleDevices(input.OutputCycleDevices, input.AvailableOutputDevices);
            newSettings.DeviceSwitching.Output.SwitchHotkey = input.EditState.CurrentOutputHotkey;
            newSettings.DeviceSwitching.Output.ReverseSwitchHotkey = input.CurrentOutputReverseHotkey;
            newSettings.DeviceSwitching.Output.HotkeysEnabled = input.OutputHotkeysEnabled;
            newSettings.DeviceSwitching.Input.CycleDevices = input.EditState.InputCleared
                ? []
                : AppViewModelDeviceCycleHelper.ReconcilePersistedCycleDevices(input.InputCycleDevices, input.AvailableInputDevices);
            newSettings.DeviceSwitching.Input.SwitchHotkey = input.EditState.CurrentInputHotkey;
            newSettings.DeviceSwitching.Input.ReverseSwitchHotkey = input.CurrentInputReverseHotkey;
            newSettings.DeviceSwitching.Input.HotkeysEnabled = input.InputHotkeysEnabled;
            newSettings.Startup.Enabled = input.RunAtStartup;
            newSettings.DeviceSwitching.PreserveAudioLevels = input.PreserveAudioLevels;
            newSettings.DeviceSwitching.KeepMuteStateWhenSwitching = input.KeepMuteStateWhenSwitching;
            newSettings.Overlay.Enabled = input.OverlayEnabled;
            newSettings.Overlay.Position = input.OverlayPosition;
            newSettings.Overlay.DurationSeconds = input.OverlayDurationSeconds;
            newSettings.Diagnostics.RedactLogContent = input.RedactLogContent;
            return newSettings;
        }

        internal static bool AreCycleListsEquivalent(IEnumerable<CycleDevice>? current, IEnumerable<CycleDevice>? saved)
        {
            var currentList = BuildValidCycleList(current);
            var savedList = BuildValidCycleList(saved);

            if (currentList.Count != savedList.Count)
            {
                return false;
            }

            for (int index = 0; index < currentList.Count; index++)
            {
                if (!string.Equals(currentList[index].Id, savedList[index].Id, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        internal static int CountValidCycleDevices(IEnumerable<CycleDevice>? devices)
        {
            return BuildValidCycleList(devices).Count;
        }

        private static bool HasAnyValidCycleDevice(IEnumerable<CycleDevice> devices)
        {
            foreach (var device in devices)
            {
                if (device != null && !string.IsNullOrWhiteSpace(device.Id))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<CycleDevice> BuildValidCycleList(IEnumerable<CycleDevice>? devices)
        {
            var list = new List<CycleDevice>();
            if (devices == null)
            {
                return list;
            }

            foreach (var device in devices)
            {
                if (device == null || string.IsNullOrWhiteSpace(device.Id))
                {
                    continue;
                }

                list.Add(device);
            }

            return list;
        }

        internal static bool ShouldSkipReset(bool settingsFileExists, bool hasDevicesSelected, bool hasRoutines, bool hasHotkey, bool hasStartup)
        {
            return !settingsFileExists && !hasDevicesSelected && !hasRoutines && !hasHotkey && !hasStartup;
        }

        internal static List<string> BuildResetSummary(bool hasDevicesSelected, bool hasRoutines, bool hasStartup, bool settingsFileExists, bool hasUnsavedChanges = false)
        {
            var summary = new List<string>();

            if (settingsFileExists)
            {
                summary.Add("- Delete saved settings and settings recovery backups");
            }

            if (hasRoutines)
            {
                summary.Add("- Delete all routines");
            }

            if (hasDevicesSelected)
            {
                summary.Add("- Clear configured output and input device lists");
            }

            if (hasUnsavedChanges) summary.Add("- Discard unsaved changes");
            summary.Add("- Restore default app options and hotkeys");

            if (hasStartup)
            {
                summary.Add("- Turn off starting AudioPilot with Windows");
            }

            return summary;
        }
    }
}
