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

    internal sealed record ApplyAppBuildInput(
        bool AutoSaveEnabled,
        bool PlayAppSounds,
        AppTheme Theme,
        bool AutoScrollToMixerOnRestore,
        CloseButtonBehavior CloseButtonBehavior = CloseButtonBehavior.Exit,
        MinimizeButtonBehavior MinimizeButtonBehavior = MinimizeButtonBehavior.HideToTray,
        TrayLeftClickAction TrayLeftClickAction = TrayLeftClickAction.ToggleWindow,
        TrayLeftClickAction TrayDoubleClickAction = TrayLeftClickAction.None,
        TrayLeftClickAction TrayMiddleClickAction = TrayLeftClickAction.None,
        bool ShowTrayInputStatus = false);

    internal sealed record ApplyStartupBuildInput(
        bool RunAtStartup,
        bool UseScheduledStartup = false,
        StartupTrayBehavior StartInTray = StartupTrayBehavior.WindowsStartupOnly,
        bool SuppressDeviceStartupWarnings = false);

    internal sealed record ApplyDeviceSwitchingBuildInput(
        string OutputReverseSwitchHotkey,
        bool OutputHotkeysEnabled,
        string InputReverseSwitchHotkey,
        bool InputHotkeysEnabled,
        IReadOnlyList<string> OutputSwitchRoles,
        IReadOnlyList<string> InputSwitchRoles,
        bool PreserveAudioLevels,
        bool KeepMuteStateWhenSwitching = true,
        bool BluetoothReconnectEnabled = true,
        bool FallbackOutput = false,
        bool FallbackInput = false,
        bool FallbackCommunications = false,
        bool FallbackReturn = false,
        bool FallbackSkipRecording = true,
        bool OutputMuteAllDefaults = false,
        bool InputMuteAllDefaults = true);

    internal sealed record ApplyHotkeysBuildInput
    {
        public string ToggleAppVisibility { get; init; } = string.Empty;
        public string ShowAudioStatus { get; init; } = string.Empty;
        public string QuickDevicePicker { get; init; } = string.Empty;
        public string VolumeMixer { get; init; } = string.Empty;
        public string ShowCurrentTrack { get; init; } = string.Empty;
        public string CyclePlayer { get; init; } = string.Empty;
        public string NowPlaying { get; init; } = string.Empty;
        public string CycleSeekStep { get; init; } = string.Empty;
        public string PlayPause { get; init; } = string.Empty;
        public string NextTrack { get; init; } = string.Empty;
        public string PreviousTrack { get; init; } = string.Empty;
        public string SeekForward { get; init; } = string.Empty;
        public string SeekBackward { get; init; } = string.Empty;
        public string PreferredPlayer { get; init; } = string.Empty;
        public bool AllowPlayerFallback { get; init; }
        public decimal SeekStepSeconds { get; init; } = MediaSeekStep.DefaultSeconds;
        public string SeekCycleSteps { get; init; } = MediaSeekStep.DefaultCycle;
        public string MuteInput { get; init; } = string.Empty;
        public string MuteOutput { get; init; } = string.Empty;
        public string Deafen { get; init; } = string.Empty;
        public string PushToTalk { get; init; } = string.Empty;
        public bool PushToTalkEnabled { get; init; }
        public string HoldToMute { get; init; } = string.Empty;
        public string ListenToInput { get; init; } = string.Empty;
        public string ListenMonitorOutputDeviceId { get; init; } = string.Empty;
        public string ListenMonitorOutputDeviceName { get; init; } = string.Empty;
        public string? ListenMonitorOutputDeviceStableId { get; init; }
        public string OutputVolumeUp { get; init; } = string.Empty;
        public string OutputVolumeDown { get; init; } = string.Empty;
        public string InputVolumeUp { get; init; } = string.Empty;
        public string InputVolumeDown { get; init; } = string.Empty;
        public List<SpecificAppHotkeys>? SpecificApps { get; init; }
        public string ForegroundVolumeUp { get; init; } = string.Empty;
        public string ForegroundVolumeDown { get; init; } = string.Empty;
        public string ForegroundMute { get; init; } = string.Empty;
        public decimal OutputVolumeStepPercent { get; init; } = VolumePercent.DefaultStep;
        public decimal InputVolumeStepPercent { get; init; } = VolumePercent.DefaultStep;
        public decimal ForegroundVolumeStepPercent { get; init; } = VolumePercent.DefaultStep;
        public IReadOnlyList<MidiVolumeMapping>? MidiVolumeControls { get; init; }
        public IReadOnlyList<MidiIndicator>? MidiIndicators { get; init; }
        public IReadOnlyList<string>? MidiIncludedPorts { get; init; }
        public IReadOnlyList<string>? MidiExcludedPorts { get; init; }
    }

    internal sealed record ApplyOverlayBuildInput(
        bool Enabled,
        OverlayPosition Position,
        double DurationSeconds,
        OverlayMonitorMode MonitorMode = OverlayMonitorMode.Cursor,
        bool ShowDeviceHotplugOverlays = true,
        bool CheckRoutingAfterSwitch = false,
        bool HideMediaDetails = false);

    internal sealed record ApplyDiagnosticsBuildInput(
        string LogLevel,
        bool RedactLogContent,
        DeviceReferenceFileMode DeviceReferenceFileMode);

    internal sealed record ApplySettingsBuildInput(
        ApplyAppBuildInput App,
        ApplyStartupBuildInput Startup,
        ApplyDeviceSwitchingBuildInput DeviceSwitching,
        ApplyHotkeysBuildInput Hotkeys,
        ApplyOverlayBuildInput Overlay,
        ApplyDiagnosticsBuildInput Diagnostics,
        IReadOnlyList<CycleDevice> AvailableOutputDevices,
        bool CheckForUpdates = false,
        string? DefaultScheduleTimeZoneId = null);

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
        internal static Settings CloneSettings(Settings? source) => source?.Clone() ?? new Settings();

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

        private static void ApplyRoleSelection(List<string> roles, IReadOnlyList<string> selected)
        {
            // The pills edit membership only. Keep the primary role from an imported
            // configuration when the user applies an unrelated settings change.
            if (roles.Count == selected.Count && selected.All(role => roles.Contains(role, StringComparer.OrdinalIgnoreCase)))
                return;
            roles.Clear();
            roles.AddRange(selected);
        }

        internal static Settings BuildAppliedSettings(Settings? cachedSettings, ApplySettingsBuildInput input)
        {
            Settings newSettings = CloneSettings(cachedSettings);
            ApplyRoleSelection(newSettings.DeviceSwitching.Output.SwitchRoles, input.DeviceSwitching.OutputSwitchRoles);
            ApplyRoleSelection(newSettings.DeviceSwitching.Input.SwitchRoles, input.DeviceSwitching.InputSwitchRoles);
            newSettings.DeviceSwitching.Output.MuteAllDefaults = input.DeviceSwitching.OutputMuteAllDefaults;
            newSettings.DeviceSwitching.Input.MuteAllDefaults = input.DeviceSwitching.InputMuteAllDefaults;
            newSettings.DeviceSwitching.Output.ReverseSwitchHotkey = input.DeviceSwitching.OutputReverseSwitchHotkey;
            newSettings.DeviceSwitching.Output.HotkeysEnabled = input.DeviceSwitching.OutputHotkeysEnabled;
            newSettings.DeviceSwitching.Input.ReverseSwitchHotkey = input.DeviceSwitching.InputReverseSwitchHotkey;
            newSettings.DeviceSwitching.Input.HotkeysEnabled = input.DeviceSwitching.InputHotkeysEnabled;
            newSettings.DeviceSwitching.PreserveAudioLevels = input.DeviceSwitching.PreserveAudioLevels;
            newSettings.DeviceSwitching.KeepMuteStateWhenSwitching = input.DeviceSwitching.KeepMuteStateWhenSwitching;
            newSettings.DeviceSwitching.BluetoothReconnectEnabled = input.DeviceSwitching.BluetoothReconnectEnabled;
            newSettings.DeviceSwitching.Fallback.Output = input.DeviceSwitching.FallbackOutput;
            newSettings.DeviceSwitching.Fallback.Input = input.DeviceSwitching.FallbackInput;
            newSettings.DeviceSwitching.Fallback.IncludeCommunications = input.DeviceSwitching.FallbackCommunications;
            newSettings.DeviceSwitching.Fallback.ReturnOnReconnect = input.DeviceSwitching.FallbackReturn;
            newSettings.DeviceSwitching.Fallback.SkipWhileRecording = input.DeviceSwitching.FallbackSkipRecording;

            newSettings.App.AutoSaveEnabled = input.App.AutoSaveEnabled;
            newSettings.App.PlayAppSounds = input.App.PlayAppSounds;
            newSettings.App.Theme = input.App.Theme;
            newSettings.App.AutoScrollToMixerOnRestore = input.App.AutoScrollToMixerOnRestore;
            newSettings.App.CloseButtonBehavior = input.App.CloseButtonBehavior;
            newSettings.App.MinimizeButtonBehavior = input.App.MinimizeButtonBehavior;
            newSettings.App.TrayLeftClickAction = input.App.TrayLeftClickAction;
            newSettings.App.TrayDoubleClickAction = input.App.TrayDoubleClickAction;
            newSettings.App.TrayMiddleClickAction = input.App.TrayMiddleClickAction;
            newSettings.App.ShowTrayInputStatus = input.App.ShowTrayInputStatus;

            newSettings.Startup.Enabled = input.Startup.RunAtStartup;
            newSettings.Startup.UseTaskScheduler = input.Startup.UseScheduledStartup;
            newSettings.Startup.StartInTray = input.Startup.StartInTray;
            newSettings.Startup.SuppressDeviceWarnings = input.Startup.SuppressDeviceStartupWarnings;

            newSettings.Updates.CheckAutomatically = input.CheckForUpdates;

            ApplyHotkeysBuildInput hotkeys = input.Hotkeys;
            newSettings.Hotkeys.App.ToggleAppVisibility = hotkeys.ToggleAppVisibility;
            newSettings.Hotkeys.App.ShowAudioStatus = hotkeys.ShowAudioStatus;
            newSettings.Hotkeys.App.QuickDevicePicker = hotkeys.QuickDevicePicker;
            newSettings.Hotkeys.App.VolumeMixer = hotkeys.VolumeMixer;
            newSettings.Hotkeys.Media.ShowCurrentTrack = hotkeys.ShowCurrentTrack;
            newSettings.Hotkeys.Media.CyclePlayer = hotkeys.CyclePlayer;
            newSettings.Hotkeys.Media.NowPlaying = hotkeys.NowPlaying;
            newSettings.Hotkeys.Media.CycleSeekStep = hotkeys.CycleSeekStep;
            newSettings.Hotkeys.Media.PlayPause = hotkeys.PlayPause;
            newSettings.Hotkeys.Media.NextTrack = hotkeys.NextTrack;
            newSettings.Hotkeys.Media.PreviousTrack = hotkeys.PreviousTrack;
            newSettings.Hotkeys.Media.SeekForward = hotkeys.SeekForward;
            newSettings.Hotkeys.Media.SeekBackward = hotkeys.SeekBackward;
            newSettings.Hotkeys.Media.PreferredPlayer = hotkeys.PreferredPlayer;
            newSettings.Hotkeys.Media.AllowPlayerFallback = hotkeys.AllowPlayerFallback;
            newSettings.Hotkeys.Media.SeekStepSeconds = hotkeys.SeekStepSeconds;
            newSettings.Hotkeys.Media.SeekCycleSteps = hotkeys.SeekCycleSteps;
            newSettings.Hotkeys.Mute.Input = hotkeys.MuteInput;
            newSettings.Hotkeys.Mute.Output = hotkeys.MuteOutput;
            newSettings.Hotkeys.Mute.Deafen = hotkeys.Deafen;
            newSettings.Hotkeys.Mute.PushToTalk = hotkeys.PushToTalk;
            newSettings.Hotkeys.Mute.PushToTalkEnabled = hotkeys.PushToTalkEnabled;
            newSettings.Hotkeys.Mute.HoldToMute = hotkeys.HoldToMute;
            newSettings.Hotkeys.Listen.ListenToInput = hotkeys.ListenToInput;
            newSettings.Hotkeys.Volume.OutputUp = hotkeys.OutputVolumeUp;
            newSettings.Hotkeys.Volume.OutputDown = hotkeys.OutputVolumeDown;
            newSettings.Hotkeys.Volume.InputUp = hotkeys.InputVolumeUp;
            newSettings.Hotkeys.Volume.InputDown = hotkeys.InputVolumeDown;
            newSettings.Hotkeys.Volume.SpecificApps = hotkeys.SpecificApps is { Count: > 0 } apps ? [.. apps] : null;
            newSettings.Hotkeys.Volume.ForegroundUp = hotkeys.ForegroundVolumeUp;
            newSettings.Hotkeys.Volume.ForegroundDown = hotkeys.ForegroundVolumeDown;
            newSettings.Hotkeys.Volume.ForegroundMute = hotkeys.ForegroundMute;
            newSettings.Hotkeys.Volume.ForegroundVolumeStepPercent = hotkeys.ForegroundVolumeStepPercent;
            newSettings.Hotkeys.Volume.OutputVolumeStepPercent = hotkeys.OutputVolumeStepPercent;
            newSettings.Hotkeys.Volume.InputVolumeStepPercent = hotkeys.InputVolumeStepPercent;
            if (hotkeys.MidiVolumeControls != null)
            {
                newSettings.Midi.VolumeControls = [.. hotkeys.MidiVolumeControls.Where(static m => m != null).Select(static m => m.Clone())];
            }
            if (hotkeys.MidiIndicators != null)
                newSettings.Midi.Indicators = hotkeys.MidiIndicators.Count == 0 ? null : [.. hotkeys.MidiIndicators];
            if (hotkeys.MidiIncludedPorts != null)
            {
                newSettings.Midi.IncludedPorts = MidiPortFilter.NormalizePatterns(hotkeys.MidiIncludedPorts);
            }
            if (hotkeys.MidiExcludedPorts != null)
            {
                newSettings.Midi.ExcludedPorts = MidiPortFilter.NormalizePatterns(hotkeys.MidiExcludedPorts);
            }
            if (input.DefaultScheduleTimeZoneId != null)
            {
                newSettings.Routines.DefaultTimeZoneId = input.DefaultScheduleTimeZoneId.Trim();
            }
            CycleDevice resolvedListenMonitorOutput = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
                new CycleDevice
                {
                    Id = hotkeys.ListenMonitorOutputDeviceId,
                    Name = hotkeys.ListenMonitorOutputDeviceName,
                    StableId = hotkeys.ListenMonitorOutputDeviceStableId,
                },
                input.AvailableOutputDevices);
            newSettings.Hotkeys.Listen.MonitorOutputDeviceId = resolvedListenMonitorOutput.Id;
            newSettings.Hotkeys.Listen.MonitorOutputDeviceStableId = string.IsNullOrWhiteSpace(resolvedListenMonitorOutput.Id)
                ? null : resolvedListenMonitorOutput.StableId;
            newSettings.Hotkeys.Listen.MonitorOutputDeviceName = string.IsNullOrWhiteSpace(resolvedListenMonitorOutput.Id)
                ? string.Empty
                : resolvedListenMonitorOutput.Name;

            newSettings.Diagnostics.DeviceReferenceFileMode = input.Diagnostics.DeviceReferenceFileMode;
            newSettings.Diagnostics.LogLevel = input.Diagnostics.LogLevel;
            newSettings.Diagnostics.RedactLogContent = input.Diagnostics.RedactLogContent;

            newSettings.Overlay.Enabled = input.Overlay.Enabled;
            newSettings.Overlay.Position = input.Overlay.Position;
            newSettings.Overlay.MonitorMode = input.Overlay.MonitorMode;
            newSettings.Overlay.DurationSeconds = input.Overlay.DurationSeconds;
            newSettings.Overlay.ShowDeviceHotplugOverlays = input.Overlay.ShowDeviceHotplugOverlays;
            newSettings.Overlay.CheckRoutingAfterSwitch = input.Overlay.CheckRoutingAfterSwitch;
            newSettings.Overlay.HideMediaDetails = input.Overlay.HideMediaDetails;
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
            using var left = ValidDevices(current).GetEnumerator();
            using var right = ValidDevices(saved).GetEnumerator();
            while (left.MoveNext())
            {
                if (!right.MoveNext()
                    || !string.Equals(left.Current.Id, right.Current.Id, StringComparison.OrdinalIgnoreCase)
                    || left.Current.MaxVolumePercent != right.Current.MaxVolumePercent
                    || left.Current.StereoBalancePercent != right.Current.StereoBalancePercent)
                {
                    return false;
                }
            }

            return !right.MoveNext();
        }

        internal static int CountValidCycleDevices(IEnumerable<CycleDevice>? devices) => ValidDevices(devices).Count();

        private static bool HasAnyValidCycleDevice(IEnumerable<CycleDevice> devices) => ValidDevices(devices).Any();

        private static IEnumerable<CycleDevice> ValidDevices(IEnumerable<CycleDevice>? devices)
        {
            if (devices == null) yield break;
            foreach (CycleDevice device in devices)
            {
                if (device != null && !string.IsNullOrWhiteSpace(device.Id)) yield return device;
            }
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
