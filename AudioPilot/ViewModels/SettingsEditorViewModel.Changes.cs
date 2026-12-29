using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public sealed partial class SettingsEditorViewModel
{
    internal void SyncMirroredLiveState(bool? runAtStartup = null, AppTheme? theme = null)
    {
        using (_callbacks.SuppressAutoSave())
        {
            if (runAtStartup.HasValue && SettingsRunAtStartupDraft != runAtStartup.Value)
            {
                SettingsRunAtStartupDraft = runAtStartup.Value;
            }

            if (theme.HasValue && SettingsThemeDraft != theme.Value)
            {
                SettingsThemeDraft = theme.Value;
            }
        }
    }

    internal void SyncFromCurrentState(Settings? previous = null)
    {
        // Only clean fields follow a CLI write; raw invalid drafts and selections remain editable.
        T Sync<T>(T current, T saved, T next, bool hotkey = false)
        {
            if (previous == null) return next;
            bool clean = hotkey ? AreHotkeyStringsEquivalent(current as string, saved as string) : EqualityComparer<T>.Default.Equals(current, saved);
            return !clean || EqualityComparer<T>.Default.Equals(saved, next) ? current : next;
        }

        Settings? cached = _callbacks.GetCachedSettings();
        var live = _callbacks.GetLiveMirroredState();
        _callbacks.NotifyPushToTalkModeChanged(cached?.Hotkeys.Mute.PushToTalkEnabled ?? false);
        _callbacks.SetUpdatesEnabled(cached?.Updates.CheckAutomatically ?? false);
        using (_callbacks.SuppressAutoSave())
        {
            SettingsAutoSaveEnabledDraft = Sync(SettingsAutoSaveEnabledDraft, previous?.App.AutoSaveEnabled ?? false, cached?.App.AutoSaveEnabled ?? false);
            SettingsPlayAppSoundsDraft = Sync(SettingsPlayAppSoundsDraft, previous?.App.PlayAppSounds ?? true, cached?.App.PlayAppSounds ?? true);
            SettingsRunAtStartupDraft = Sync(SettingsRunAtStartupDraft, previous?.Startup.Enabled ?? false, _callbacks.GetLiveRunAtStartup());
            SettingsUseScheduledStartupDraft = Sync(SettingsUseScheduledStartupDraft, previous?.Startup.UseTaskScheduler ?? false, cached?.Startup.UseTaskScheduler ?? false);
            SettingsStartInTrayDraft = Sync(SettingsStartInTrayDraft, previous?.Startup.StartInTray ?? StartupTrayBehavior.WindowsStartupOnly, cached?.Startup.StartInTray ?? StartupTrayBehavior.WindowsStartupOnly);
            SettingsCheckForUpdatesDraft = Sync(SettingsCheckForUpdatesDraft, previous?.Updates.CheckAutomatically ?? false, cached?.Updates.CheckAutomatically ?? false);
            SettingsThemeDraft = Sync(SettingsThemeDraft, previous?.App.Theme ?? AppTheme.System, _callbacks.GetLiveTheme());
            SettingsPreserveAudioLevelsDraft = Sync(SettingsPreserveAudioLevelsDraft, previous?.DeviceSwitching.PreserveAudioLevels ?? true, live.PreserveAudioLevels);
            SettingsKeepMuteStateWhenSwitchingDraft = Sync(SettingsKeepMuteStateWhenSwitchingDraft, previous?.DeviceSwitching.KeepMuteStateWhenSwitching ?? true, live.KeepMuteStateWhenSwitching);
            SettingsAutoScrollToMixerOnRestoreDraft = Sync(SettingsAutoScrollToMixerOnRestoreDraft, previous?.App.AutoScrollToMixerOnRestore ?? true, cached?.App.AutoScrollToMixerOnRestore ?? true);
            SettingsCloseButtonBehaviorDraft = Sync(SettingsCloseButtonBehaviorDraft, previous?.App.CloseButtonBehavior ?? CloseButtonBehavior.Exit, cached?.App.CloseButtonBehavior ?? CloseButtonBehavior.Exit);
            SettingsMinimizeButtonBehaviorDraft = Sync(SettingsMinimizeButtonBehaviorDraft, previous?.App.MinimizeButtonBehavior ?? MinimizeButtonBehavior.HideToTray, cached?.App.MinimizeButtonBehavior ?? MinimizeButtonBehavior.HideToTray);
            SettingsTrayLeftClickActionDraft = Sync(SettingsTrayLeftClickActionDraft, previous?.App.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow, cached?.App.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow);
            SettingsTrayDoubleClickActionDraft = Sync(SettingsTrayDoubleClickActionDraft, previous?.App.TrayDoubleClickAction ?? TrayLeftClickAction.None, cached?.App.TrayDoubleClickAction ?? TrayLeftClickAction.None);
            SettingsTrayMiddleClickActionDraft = Sync(SettingsTrayMiddleClickActionDraft, previous?.App.TrayMiddleClickAction ?? TrayLeftClickAction.None, cached?.App.TrayMiddleClickAction ?? TrayLeftClickAction.None);
            SettingsShowTrayInputStatusDraft = Sync(SettingsShowTrayInputStatusDraft, previous?.App.ShowTrayInputStatus ?? false, cached?.App.ShowTrayInputStatus ?? false);
            SettingsSuppressDeviceStartupWarningsDraft = Sync(SettingsSuppressDeviceStartupWarningsDraft, previous?.Startup.SuppressDeviceWarnings ?? false, cached?.Startup.SuppressDeviceWarnings ?? false);
            SettingsOverlayEnabledDraft = Sync(SettingsOverlayEnabledDraft, previous?.Overlay.Enabled ?? true, live.OverlayEnabled);
            SettingsOverlayHotplugEnabledDraft = Sync(SettingsOverlayHotplugEnabledDraft, previous?.Overlay.ShowDeviceHotplugOverlays ?? true, cached?.Overlay.ShowDeviceHotplugOverlays ?? true);
            SettingsCheckRoutingAfterSwitchDraft = Sync(SettingsCheckRoutingAfterSwitchDraft, previous?.Overlay.CheckRoutingAfterSwitch ?? false, cached?.Overlay.CheckRoutingAfterSwitch ?? false);
            SettingsHideMediaDetailsDraft = Sync(SettingsHideMediaDetailsDraft, previous?.Overlay.HideMediaDetails ?? false, cached?.Overlay.HideMediaDetails ?? false);
            SettingsOverlayMonitorModeDraft = Sync(SettingsOverlayMonitorModeDraft, previous?.Overlay.MonitorMode ?? OverlayMonitorMode.Cursor, cached?.Overlay.MonitorMode ?? OverlayMonitorMode.Cursor);
            SettingsBluetoothReconnectEnabledDraft = Sync(SettingsBluetoothReconnectEnabledDraft, previous?.DeviceSwitching.BluetoothReconnectEnabled ?? true, cached?.DeviceSwitching.BluetoothReconnectEnabled ?? true);
            SettingsFallbackOutputDraft = Sync(SettingsFallbackOutputDraft, previous?.DeviceSwitching.Fallback.Output ?? false, cached?.DeviceSwitching.Fallback.Output ?? false);
            SettingsFallbackInputDraft = Sync(SettingsFallbackInputDraft, previous?.DeviceSwitching.Fallback.Input ?? false, cached?.DeviceSwitching.Fallback.Input ?? false);
            SettingsFallbackCommunicationsDraft = Sync(SettingsFallbackCommunicationsDraft, previous?.DeviceSwitching.Fallback.IncludeCommunications ?? false, cached?.DeviceSwitching.Fallback.IncludeCommunications ?? false);
            SettingsFallbackReturnDraft = Sync(SettingsFallbackReturnDraft, previous?.DeviceSwitching.Fallback.ReturnOnReconnect ?? false, cached?.DeviceSwitching.Fallback.ReturnOnReconnect ?? false);
            SettingsFallbackSkipRecordingDraft = Sync(SettingsFallbackSkipRecordingDraft, previous?.DeviceSwitching.Fallback.SkipWhileRecording ?? true, cached?.DeviceSwitching.Fallback.SkipWhileRecording ?? true);
            SettingsDeviceReferenceFileModeDraft = Sync(SettingsDeviceReferenceFileModeDraft, previous?.Diagnostics.DeviceReferenceFileMode ?? DeviceReferenceFileMode.Off, cached?.Diagnostics.DeviceReferenceFileMode ?? DeviceReferenceFileMode.Off);
            SettingsLogLevelDraft = Sync(SettingsLogLevelDraft, Logger.ParseLogLevel(previous?.Diagnostics.LogLevel), Logger.ParseLogLevel(cached?.Diagnostics.LogLevel));
            SettingsRedactLogContentDraft = Sync(SettingsRedactLogContentDraft, previous?.Diagnostics.RedactLogContent ?? true, cached?.Diagnostics.RedactLogContent ?? true);
            SettingsToggleAppVisibilityHotkeyDraft = Sync(SettingsToggleAppVisibilityHotkeyDraft, previous?.Hotkeys.App.ToggleAppVisibility ?? AppConstants.Hotkeys.DefaultToggleAppVisibility, cached?.Hotkeys.App.ToggleAppVisibility ?? AppConstants.Hotkeys.DefaultToggleAppVisibility, hotkey: true);
            SettingsShowAudioStatusHotkeyDraft = Sync(SettingsShowAudioStatusHotkeyDraft, previous?.Hotkeys.App.ShowAudioStatus ?? string.Empty, cached?.Hotkeys.App.ShowAudioStatus ?? string.Empty, hotkey: true);
            SettingsQuickDevicePickerHotkeyDraft = Sync(SettingsQuickDevicePickerHotkeyDraft, previous?.Hotkeys.App.QuickDevicePicker ?? string.Empty, cached?.Hotkeys.App.QuickDevicePicker ?? string.Empty, hotkey: true);
            SettingsVolumeMixerHotkeyDraft = Sync(SettingsVolumeMixerHotkeyDraft, previous?.Hotkeys.App.VolumeMixer ?? string.Empty, cached?.Hotkeys.App.VolumeMixer ?? string.Empty, hotkey: true);
            SettingsShowCurrentTrackHotkeyDraft = Sync(SettingsShowCurrentTrackHotkeyDraft, previous?.Hotkeys.Media.ShowCurrentTrack ?? string.Empty, cached?.Hotkeys.Media.ShowCurrentTrack ?? string.Empty, hotkey: true);
            SettingsCyclePlayerHotkeyDraft = Sync(SettingsCyclePlayerHotkeyDraft, previous?.Hotkeys.Media.CyclePlayer ?? string.Empty, cached?.Hotkeys.Media.CyclePlayer ?? string.Empty, hotkey: true);
            SettingsNowPlayingHotkeyDraft = Sync(SettingsNowPlayingHotkeyDraft, previous?.Hotkeys.Media.NowPlaying ?? string.Empty, cached?.Hotkeys.Media.NowPlaying ?? string.Empty, hotkey: true);
            SettingsCycleSeekStepHotkeyDraft = Sync(SettingsCycleSeekStepHotkeyDraft, previous?.Hotkeys.Media.CycleSeekStep ?? string.Empty, cached?.Hotkeys.Media.CycleSeekStep ?? string.Empty, hotkey: true);
            SettingsPlayPauseHotkeyDraft = Sync(SettingsPlayPauseHotkeyDraft, previous?.Hotkeys.Media.PlayPause ?? string.Empty, cached?.Hotkeys.Media.PlayPause ?? string.Empty, hotkey: true);
            SettingsNextTrackHotkeyDraft = Sync(SettingsNextTrackHotkeyDraft, previous?.Hotkeys.Media.NextTrack ?? string.Empty, cached?.Hotkeys.Media.NextTrack ?? string.Empty, hotkey: true);
            SettingsPreviousTrackHotkeyDraft = Sync(SettingsPreviousTrackHotkeyDraft, previous?.Hotkeys.Media.PreviousTrack ?? string.Empty, cached?.Hotkeys.Media.PreviousTrack ?? string.Empty, hotkey: true);
            SettingsSeekForwardHotkeyDraft = Sync(SettingsSeekForwardHotkeyDraft, previous?.Hotkeys.Media.SeekForward ?? string.Empty, cached?.Hotkeys.Media.SeekForward ?? string.Empty, hotkey: true);
            SettingsSeekBackwardHotkeyDraft = Sync(SettingsSeekBackwardHotkeyDraft, previous?.Hotkeys.Media.SeekBackward ?? string.Empty, cached?.Hotkeys.Media.SeekBackward ?? string.Empty, hotkey: true);
            SettingsMuteInputHotkeyDraft = Sync(SettingsMuteInputHotkeyDraft, previous?.Hotkeys.Mute.Input ?? string.Empty, cached?.Hotkeys.Mute.Input ?? string.Empty, hotkey: true);
            SettingsMuteOutputHotkeyDraft = Sync(SettingsMuteOutputHotkeyDraft, previous?.Hotkeys.Mute.Output ?? string.Empty, cached?.Hotkeys.Mute.Output ?? string.Empty, hotkey: true);
            SettingsDeafenHotkeyDraft = Sync(SettingsDeafenHotkeyDraft, previous?.Hotkeys.Mute.Deafen ?? string.Empty, cached?.Hotkeys.Mute.Deafen ?? string.Empty, hotkey: true);
            SettingsListenToInputHotkeyDraft = Sync(SettingsListenToInputHotkeyDraft, previous?.Hotkeys.Listen.ListenToInput ?? string.Empty, cached?.Hotkeys.Listen.ListenToInput ?? string.Empty, hotkey: true);
            SettingsOutputVolumeUpHotkeyDraft = Sync(SettingsOutputVolumeUpHotkeyDraft, previous?.Hotkeys.Volume.OutputUp ?? string.Empty, cached?.Hotkeys.Volume.OutputUp ?? string.Empty, hotkey: true);
            SettingsOutputVolumeDownHotkeyDraft = Sync(SettingsOutputVolumeDownHotkeyDraft, previous?.Hotkeys.Volume.OutputDown ?? string.Empty, cached?.Hotkeys.Volume.OutputDown ?? string.Empty, hotkey: true);
            SettingsInputVolumeUpHotkeyDraft = Sync(SettingsInputVolumeUpHotkeyDraft, previous?.Hotkeys.Volume.InputUp ?? string.Empty, cached?.Hotkeys.Volume.InputUp ?? string.Empty, hotkey: true);
            SettingsInputVolumeDownHotkeyDraft = Sync(SettingsInputVolumeDownHotkeyDraft, previous?.Hotkeys.Volume.InputDown ?? string.Empty, cached?.Hotkeys.Volume.InputDown ?? string.Empty, hotkey: true);
            SettingsHoldToMuteHotkeyDraft = Sync(SettingsHoldToMuteHotkeyDraft, previous?.Hotkeys.Mute.HoldToMute ?? string.Empty, cached?.Hotkeys.Mute.HoldToMute ?? string.Empty, hotkey: true);
            SettingsPushToTalkHotkeyDraft = Sync(SettingsPushToTalkHotkeyDraft, previous?.Hotkeys.Mute.PushToTalk ?? string.Empty, cached?.Hotkeys.Mute.PushToTalk ?? string.Empty, hotkey: true);
            SettingsPushToTalkEnabledDraft = Sync(SettingsPushToTalkEnabledDraft, previous?.Hotkeys.Mute.PushToTalkEnabled ?? false, cached?.Hotkeys.Mute.PushToTalkEnabled ?? false);
            SettingsForegroundMuteHotkeyDraft = Sync(SettingsForegroundMuteHotkeyDraft, previous?.Hotkeys.Volume.ForegroundMute ?? string.Empty, cached?.Hotkeys.Volume.ForegroundMute ?? string.Empty, hotkey: true);
            SettingsForegroundVolumeDownHotkeyDraft = Sync(SettingsForegroundVolumeDownHotkeyDraft, previous?.Hotkeys.Volume.ForegroundDown ?? string.Empty, cached?.Hotkeys.Volume.ForegroundDown ?? string.Empty, hotkey: true);
            SettingsForegroundVolumeUpHotkeyDraft = Sync(SettingsForegroundVolumeUpHotkeyDraft, previous?.Hotkeys.Volume.ForegroundUp ?? string.Empty, cached?.Hotkeys.Volume.ForegroundUp ?? string.Empty, hotkey: true);
            SyncPlayer(previous?.Hotkeys.Media.PreferredPlayer, cached?.Hotkeys.Media.PreferredPlayer ?? "");
            SettingsAllowPlayerFallbackDraft = Sync(SettingsAllowPlayerFallbackDraft, previous?.Hotkeys.Media.AllowPlayerFallback ?? false, cached?.Hotkeys.Media.AllowPlayerFallback ?? false);
            decimal nextStep = cached?.Hotkeys.Media.SeekStepSeconds ?? MediaSeekStep.DefaultSeconds;
            // Match clean drafts numerically. The same duration can be written as 1,5 or 1500ms.
            if (previous == null || (previous.Hotkeys.Media.SeekStepSeconds != nextStep &&
                MediaSeekStep.TryParse(NumericDraft.Normalize(SettingsSeekStepSecondsDraft), out decimal currentStep, allowDecimalComma: true) &&
                currentStep == previous.Hotkeys.Media.SeekStepSeconds))
                SettingsSeekStepSecondsDraft = MediaSeekStep.Format(nextStep);
            SettingsSeekCycleStepsDraft = Sync(SettingsSeekCycleStepsDraft, previous?.Hotkeys.Media.SeekCycleSteps ?? MediaSeekStep.DefaultCycle, cached?.Hotkeys.Media.SeekCycleSteps ?? MediaSeekStep.DefaultCycle);
            SettingsOutputVolumeStepPercentDraft = Sync(SettingsOutputVolumeStepPercentDraft, (previous?.Hotkeys.Volume.OutputVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"), (cached?.Hotkeys.Volume.OutputVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"));
            SettingsInputVolumeStepPercentDraft = Sync(SettingsInputVolumeStepPercentDraft, (previous?.Hotkeys.Volume.InputVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"), (cached?.Hotkeys.Volume.InputVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"));
            SettingsForegroundVolumeStepPercentDraft = Sync(SettingsForegroundVolumeStepPercentDraft, (previous?.Hotkeys.Volume.ForegroundVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"), (cached?.Hotkeys.Volume.ForegroundVolumeStepPercent ?? VolumePercent.DefaultStep).ToString("0.#"));
            SyncSpecificApps(previous, cached);
            List<MidiVolumeMapping> previousMidiControls = previous?.Midi.VolumeControls ?? [];
            List<MidiVolumeMapping> cachedMidiControls = cached?.Midi.VolumeControls ?? [];
            List<MidiVolumeMapping> currentMidiControls = BuildMidiVolumeMappingModels();
            if (!MidiVolumeMappingDraftViewModel.AreEquivalent(currentMidiControls, cachedMidiControls, includeIdentity: true)
                && (previous == null || MidiVolumeMappingDraftViewModel.AreEquivalent(currentMidiControls, previousMidiControls, includeIdentity: true)))
            {
                string? selectedId = SelectedMidiVolumeControl?.Id;
                CancelMidiVolumeLearn();
                _settingsMidiVolumeControlsDraft.Clear();
                foreach (MidiVolumeMapping mapping in cachedMidiControls)
                {
                    if (mapping != null)
                    {
                        _settingsMidiVolumeControlsDraft.Add(CreateMidiVolumeDraft(mapping));
                    }
                }
                SelectedMidiVolumeControl = _settingsMidiVolumeControlsDraft.FirstOrDefault(row => row.Id == selectedId)
                    ?? _settingsMidiVolumeControlsDraft.FirstOrDefault();
                RefreshMidiVolumeCounts();
                OnPropertyChanged(nameof(SettingsMidiVolumeControlsDraft));
            }
            if (previous == null || SettingsMidiIndicatorsDraft.SequenceEqual(previous.Midi.Indicators ?? []))
                SettingsMidiIndicatorsDraft = cached?.Midi?.Indicators ?? [];
            string cachedMidiIncluded = MidiPortFilter.FormatPatternList(cached?.Midi?.IncludedPorts);
            if (!MidiPortFilter.AreEquivalent(_midiIncludedPorts, cached?.Midi?.IncludedPorts)
                && (previous == null || MidiPortFilter.AreEquivalent(_midiIncludedPorts, previous.Midi?.IncludedPorts)))
            {
                SettingsMidiIncludedPortsDraft = cachedMidiIncluded;
            }
            string cachedMidiExcluded = MidiPortFilter.FormatPatternList(cached?.Midi?.ExcludedPorts);
            if (!MidiPortFilter.AreEquivalent(_midiExcludedPorts, cached?.Midi?.ExcludedPorts)
                && (previous == null || MidiPortFilter.AreEquivalent(_midiExcludedPorts, previous.Midi?.ExcludedPorts)))
            {
                SettingsMidiExcludedPortsDraft = cachedMidiExcluded;
            }
            SettingsDefaultScheduleTimeZoneIdDraft = Sync(
                SettingsDefaultScheduleTimeZoneIdDraft,
                SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi(previous?.Routines.DefaultTimeZoneId),
                SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi(cached?.Routines.DefaultTimeZoneId));

            if (previous == null || (string.Equals(SettingsListenMonitorOutputDeviceIdDraft, previous.Hotkeys.Listen.MonitorOutputDeviceId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_settingsListenMonitorOutputDeviceNameDraft, previous.Hotkeys.Listen.MonitorOutputDeviceName ?? string.Empty, StringComparison.Ordinal)
                && string.Equals(_settingsListenMonitorOutputDeviceStableIdDraft, previous.Hotkeys.Listen.MonitorOutputDeviceStableId, StringComparison.Ordinal)))
            {
                SetListenMonitorOutputDraft(
                    cached?.Hotkeys.Listen.MonitorOutputDeviceId ?? string.Empty,
                    cached?.Hotkeys.Listen.MonitorOutputDeviceName ?? string.Empty,
                    cached?.Hotkeys.Listen.MonitorOutputDeviceStableId);
            }

            SettingsOutputMuteAllDefaultsDraft = Sync(SettingsOutputMuteAllDefaultsDraft, previous?.DeviceSwitching.Output.MuteAllDefaults ?? false, cached?.DeviceSwitching.Output.MuteAllDefaults ?? false);
            SettingsInputMuteAllDefaultsDraft = Sync(SettingsInputMuteAllDefaultsDraft, previous?.DeviceSwitching.Input.MuteAllDefaults ?? true, cached?.DeviceSwitching.Input.MuteAllDefaults ?? true);
            List<string> outputRoles = CloneRoleSelections(cached?.DeviceSwitching.Output.SwitchRoles, new Settings().DeviceSwitching.Output.SwitchRoles);
            SettingsOutputRoleMultimediaDraft = Sync(SettingsOutputRoleMultimediaDraft, previous?.DeviceSwitching.Output.SwitchRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase) ?? false, outputRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase));
            SettingsOutputRoleCommunicationsDraft = Sync(SettingsOutputRoleCommunicationsDraft, previous?.DeviceSwitching.Output.SwitchRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase) ?? false, outputRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase));
            SettingsOutputRoleConsoleDraft = Sync(SettingsOutputRoleConsoleDraft, previous?.DeviceSwitching.Output.SwitchRoles.Contains("Console", StringComparer.OrdinalIgnoreCase) ?? false, outputRoles.Contains("Console", StringComparer.OrdinalIgnoreCase));

            List<string> inputRoles = CloneRoleSelections(cached?.DeviceSwitching.Input.SwitchRoles, new Settings().DeviceSwitching.Input.SwitchRoles);
            SettingsInputRoleMultimediaDraft = Sync(SettingsInputRoleMultimediaDraft, previous?.DeviceSwitching.Input.SwitchRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase) ?? false, inputRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase));
            SettingsInputRoleCommunicationsDraft = Sync(SettingsInputRoleCommunicationsDraft, previous?.DeviceSwitching.Input.SwitchRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase) ?? false, inputRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase));
            SettingsInputRoleConsoleDraft = Sync(SettingsInputRoleConsoleDraft, previous?.DeviceSwitching.Input.SwitchRoles.Contains("Console", StringComparer.OrdinalIgnoreCase) ?? false, inputRoles.Contains("Console", StringComparer.OrdinalIgnoreCase));
            SettingsOverlayPositionDraft = Sync(SettingsOverlayPositionDraft, previous?.Overlay.Position ?? default, live.OverlayPosition);
            SettingsOverlayDurationSecondsDraft = Sync(SettingsOverlayDurationSecondsDraft, FormatOverlayDuration(previous?.Overlay.DurationSeconds ?? 3), live.OverlayDurationSecondsText);

            RefreshListenMonitorOutputOptions(SettingsListenMonitorOutputDeviceIdDraft, _settingsListenMonitorOutputDeviceNameDraft, _settingsListenMonitorOutputDeviceStableIdDraft);
            if (cached is { } persisted)
                AcknowledgePersistedHotkeys(persisted, deferWhileEditing: true);
        }

        RefreshConflictIndicators();
        RefreshFieldValidation();
        _callbacks.QueueSettingsFeedbackRefresh();
    }

    private bool MatchesSavedMidiControls(List<MidiVolumeMapping> saved)
    {
        if (saved.Count != _settingsMidiVolumeControlsDraft.Count) return false;
        for (int i = 0; i < saved.Count; i++)
        {
            if (!MidiVolumeMappingDraftViewModel.AreEquivalent(_settingsMidiVolumeControlsDraft[i].ToModel(), saved[i], includeIdentity: true))
                return false;
        }
        return true;
    }

    /// <summary>Shares change comparisons between pending-state detection and its display labels, including invalid drafts.</summary>
    internal IEnumerable<string> EnumerateDraftChanges(Settings saved, bool includeStartupMirror = true)
    {
        if (!string.Equals(SettingsLogLevelDraft.ToString(), saved.Diagnostics.LogLevel ?? "Info", StringComparison.OrdinalIgnoreCase)) yield return "Log level";
        if (SettingsAutoSaveEnabledDraft != saved.App.AutoSaveEnabled) yield return "Auto-save";
        if (SettingsLanguageDraft != LocalizationService.NormalizeLanguage(saved.App.Language)) yield return "Language";
        if (includeStartupMirror && SettingsRunAtStartupDraft != saved.Startup.Enabled) yield return "Run at startup";
        if (SettingsThemeDraft != saved.App.Theme) yield return "Theme";
        if (SettingsPreserveAudioLevelsDraft != saved.DeviceSwitching.PreserveAudioLevels) yield return "Preserve audio levels";
        if (SettingsKeepMuteStateWhenSwitchingDraft != saved.DeviceSwitching.KeepMuteStateWhenSwitching) yield return "Preserve mute state";
        if (SettingsAutoScrollToMixerOnRestoreDraft != saved.App.AutoScrollToMixerOnRestore) yield return "Auto-scroll to mixer";
        if (SettingsCloseButtonBehaviorDraft != saved.App.CloseButtonBehavior) yield return "Close button";
        if (SettingsMinimizeButtonBehaviorDraft != saved.App.MinimizeButtonBehavior) yield return "Minimize button";
        if (SettingsTrayLeftClickActionDraft != saved.App.TrayLeftClickAction) yield return "Tray left-click";
        if (SettingsTrayDoubleClickActionDraft != saved.App.TrayDoubleClickAction) yield return "Tray double-click";
        if (SettingsTrayMiddleClickActionDraft != saved.App.TrayMiddleClickAction) yield return "Tray middle-click";
        if (SettingsShowTrayInputStatusDraft != saved.App.ShowTrayInputStatus) yield return "Input tray icon";
        if (SettingsSuppressDeviceStartupWarningsDraft != saved.Startup.SuppressDeviceWarnings) yield return "Device startup warnings";
        if (SettingsOverlayEnabledDraft != saved.Overlay.Enabled) yield return "Overlay enabled";
        if (SettingsOverlayHotplugEnabledDraft != saved.Overlay.ShowDeviceHotplugOverlays) yield return "Device hotplug overlays";
        if (SettingsCheckRoutingAfterSwitchDraft != saved.Overlay.CheckRoutingAfterSwitch) yield return "Check app routing after switching";
        if (SettingsHideMediaDetailsDraft != saved.Overlay.HideMediaDetails) yield return "Hide media details";
        if (SettingsBluetoothReconnectEnabledDraft != saved.DeviceSwitching.BluetoothReconnectEnabled) yield return "Bluetooth reconnect";
        if (SettingsFallbackOutputDraft != saved.DeviceSwitching.Fallback.Output) yield return "Use output switch order";
        if (SettingsFallbackInputDraft != saved.DeviceSwitching.Fallback.Input) yield return "Use input switch order";
        if (SettingsFallbackCommunicationsDraft != saved.DeviceSwitching.Fallback.IncludeCommunications) yield return "Include selected communications roles";
        if (SettingsFallbackReturnDraft != saved.DeviceSwitching.Fallback.ReturnOnReconnect) yield return "Switch back when a higher priority device reconnects";
        if (SettingsFallbackSkipRecordingDraft != saved.DeviceSwitching.Fallback.SkipWhileRecording) yield return "Skip automatic switches while an input is in use";
        if (SettingsDeviceReferenceFileModeDraft != saved.Diagnostics.DeviceReferenceFileMode) yield return "Device reference file";
        if (SettingsRedactLogContentDraft != saved.Diagnostics.RedactLogContent) yield return "Log redaction";
        if (SettingsPlayAppSoundsDraft != saved.App.PlayAppSounds) yield return "App sounds";
        if (SettingsUseScheduledStartupDraft != saved.Startup.UseTaskScheduler) yield return "Startup method";
        if (SettingsStartInTrayDraft != saved.Startup.StartInTray) yield return "Start in system tray";
        if (SettingsCheckForUpdatesDraft != saved.Updates.CheckAutomatically) yield return "Update checks";
        if (SettingsOverlayPositionDraft != saved.Overlay.Position) yield return "Overlay position";
        if (SettingsOverlayMonitorModeDraft != saved.Overlay.MonitorMode) yield return "Overlay monitor";
        if (SettingsOverlayEnabledDraft
            ? (!TryGetOverlayDurationSeconds(out double overlayDuration) || overlayDuration != saved.Overlay.DurationSeconds)
            : (TryGetOverlayDurationSeconds(out double optionalOverlayDuration) && optionalOverlayDuration != saved.Overlay.DurationSeconds))
            yield return "Overlay duration";
        if (!string.Equals(SettingsPreferredPlayerDraft, saved.Hotkeys.Media.PreferredPlayer, StringComparison.OrdinalIgnoreCase)) yield return "Preferred player";
        if (SettingsAllowPlayerFallbackDraft != saved.Hotkeys.Media.AllowPlayerFallback) yield return "Player fallback";
        if (!MediaSeekStep.TryParse(NumericDraft.Normalize(SettingsSeekStepSecondsDraft), out decimal seekStep, allowDecimalComma: true) || seekStep != saved.Hotkeys.Media.SeekStepSeconds) yield return "Seek step";
        if (SettingsSeekCycleStepsDraft != saved.Hotkeys.Media.SeekCycleSteps) yield return "Seek steps";
        bool outputStepRequired = HasConfiguredHotkeyDraft(SettingsOutputVolumeUpHotkeyDraft) || HasConfiguredHotkeyDraft(SettingsOutputVolumeDownHotkeyDraft);
        if (outputStepRequired
            ? (!TryGetVolumeStepPercent(SettingsOutputVolumeStepPercentDraft, out decimal outputStep) || outputStep != saved.Hotkeys.Volume.OutputVolumeStepPercent)
            : (TryGetVolumeStepPercent(SettingsOutputVolumeStepPercentDraft, out decimal optionalOutputStep) && optionalOutputStep != saved.Hotkeys.Volume.OutputVolumeStepPercent))
            yield return "Output volume step";
        bool inputStepRequired = HasConfiguredHotkeyDraft(SettingsInputVolumeUpHotkeyDraft) || HasConfiguredHotkeyDraft(SettingsInputVolumeDownHotkeyDraft);
        if (inputStepRequired
            ? (!TryGetVolumeStepPercent(SettingsInputVolumeStepPercentDraft, out decimal inputStep) || inputStep != saved.Hotkeys.Volume.InputVolumeStepPercent)
            : (TryGetVolumeStepPercent(SettingsInputVolumeStepPercentDraft, out decimal optionalInputStep) && optionalInputStep != saved.Hotkeys.Volume.InputVolumeStepPercent))
            yield return "Input volume step";
        bool foregroundStepRequired = HasSpecificVolumeStep || HasConfiguredHotkeyDraft(SettingsForegroundVolumeUpHotkeyDraft) || HasConfiguredHotkeyDraft(SettingsForegroundVolumeDownHotkeyDraft);
        if (foregroundStepRequired
            ? (!TryGetVolumeStepPercent(SettingsForegroundVolumeStepPercentDraft, out decimal foregroundStep) || foregroundStep != saved.Hotkeys.Volume.ForegroundVolumeStepPercent)
            : (TryGetVolumeStepPercent(SettingsForegroundVolumeStepPercentDraft, out decimal optionalForegroundStep) && optionalForegroundStep != saved.Hotkeys.Volume.ForegroundVolumeStepPercent))
            yield return "Foreground app volume step";
        if (!string.Equals(SettingsListenMonitorOutputDeviceIdDraft, saved.Hotkeys.Listen.MonitorOutputDeviceId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_settingsListenMonitorOutputDeviceNameDraft, saved.Hotkeys.Listen.MonitorOutputDeviceName ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(_settingsListenMonitorOutputDeviceStableIdDraft, saved.Hotkeys.Listen.MonitorOutputDeviceStableId, StringComparison.Ordinal))
            yield return "Monitoring output";
        if (SettingsOutputMuteAllDefaultsDraft != saved.DeviceSwitching.Output.MuteAllDefaults) yield return "Output mute scope";
        if (SettingsInputMuteAllDefaultsDraft != saved.DeviceSwitching.Input.MuteAllDefaults) yield return "Input mute scope";
        if (SettingsOutputRoleMultimediaDraft != saved.DeviceSwitching.Output.SwitchRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase)
            || SettingsOutputRoleCommunicationsDraft != saved.DeviceSwitching.Output.SwitchRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase)
            || SettingsOutputRoleConsoleDraft != saved.DeviceSwitching.Output.SwitchRoles.Contains("Console", StringComparer.OrdinalIgnoreCase))
            yield return "Output device roles";
        if (SettingsInputRoleMultimediaDraft != saved.DeviceSwitching.Input.SwitchRoles.Contains("Multimedia", StringComparer.OrdinalIgnoreCase)
            || SettingsInputRoleCommunicationsDraft != saved.DeviceSwitching.Input.SwitchRoles.Contains("Communications", StringComparer.OrdinalIgnoreCase)
            || SettingsInputRoleConsoleDraft != saved.DeviceSwitching.Input.SwitchRoles.Contains("Console", StringComparer.OrdinalIgnoreCase))
            yield return "Input device roles";
        if (SettingsPushToTalkEnabledDraft != saved.Hotkeys.Mute.PushToTalkEnabled) yield return "Push-to-talk mode";
        if (!AreHotkeyStringsEquivalent(SettingsShowAudioStatusHotkeyDraft, saved.Hotkeys.App.ShowAudioStatus)) yield return "Audio status hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsQuickDevicePickerHotkeyDraft, saved.Hotkeys.App.QuickDevicePicker)) yield return "Device picker hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsVolumeMixerHotkeyDraft, saved.Hotkeys.App.VolumeMixer)) yield return "Volume mixer hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsToggleAppVisibilityHotkeyDraft, saved.Hotkeys.App.ToggleAppVisibility ?? AppConstants.Hotkeys.DefaultToggleAppVisibility)) yield return "Show/hide hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsShowCurrentTrackHotkeyDraft, saved.Hotkeys.Media.ShowCurrentTrack)) yield return "Current track hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsCyclePlayerHotkeyDraft, saved.Hotkeys.Media.CyclePlayer)) yield return "Cycle media player hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsNowPlayingHotkeyDraft, saved.Hotkeys.Media.NowPlaying)) yield return "Now playing hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsCycleSeekStepHotkeyDraft, saved.Hotkeys.Media.CycleSeekStep)) yield return "Cycle seek step hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsPlayPauseHotkeyDraft, saved.Hotkeys.Media.PlayPause)) yield return "Play/pause hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsNextTrackHotkeyDraft, saved.Hotkeys.Media.NextTrack)) yield return "Next track hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsPreviousTrackHotkeyDraft, saved.Hotkeys.Media.PreviousTrack)) yield return "Previous track hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsSeekForwardHotkeyDraft, saved.Hotkeys.Media.SeekForward)) yield return "Seek forward hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsSeekBackwardHotkeyDraft, saved.Hotkeys.Media.SeekBackward)) yield return "Seek backward hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsMuteInputHotkeyDraft, saved.Hotkeys.Mute.Input)) yield return "Input mute hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsMuteOutputHotkeyDraft, saved.Hotkeys.Mute.Output)) yield return "Output mute hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsDeafenHotkeyDraft, saved.Hotkeys.Mute.Deafen)) yield return "Deafen hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsListenToInputHotkeyDraft, saved.Hotkeys.Listen.ListenToInput)) yield return "Listen-monitor hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsOutputVolumeUpHotkeyDraft, saved.Hotkeys.Volume.OutputUp)) yield return "Output volume up hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsOutputVolumeDownHotkeyDraft, saved.Hotkeys.Volume.OutputDown)) yield return "Output volume down hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsInputVolumeUpHotkeyDraft, saved.Hotkeys.Volume.InputUp)) yield return "Input volume up hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsInputVolumeDownHotkeyDraft, saved.Hotkeys.Volume.InputDown)) yield return "Input volume down hotkey";
        if (!MatchesSpecificApps(saved.Hotkeys.Volume.SpecificApps)) yield return "Specific apps";
        if (!AreHotkeyStringsEquivalent(SettingsForegroundVolumeUpHotkeyDraft, saved.Hotkeys.Volume.ForegroundUp)) yield return "Foreground app volume up hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsForegroundVolumeDownHotkeyDraft, saved.Hotkeys.Volume.ForegroundDown)) yield return "Foreground app volume down hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsForegroundMuteHotkeyDraft, saved.Hotkeys.Volume.ForegroundMute)) yield return "Foreground app mute hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsPushToTalkHotkeyDraft, saved.Hotkeys.Mute.PushToTalk)) yield return "Push-to-talk hotkey";
        if (!AreHotkeyStringsEquivalent(SettingsHoldToMuteHotkeyDraft, saved.Hotkeys.Mute.HoldToMute)) yield return "Hold-to-mute hotkey";
        if (!AreHotkeyStringsEquivalent(_outputReverseHotkey.ToHotkeyString(), saved.DeviceSwitching.Output.ReverseSwitchHotkey)) yield return "Reverse output hotkey";
        if (!AreHotkeyStringsEquivalent(_inputReverseHotkey.ToHotkeyString(), saved.DeviceSwitching.Input.ReverseSwitchHotkey)) yield return "Reverse input hotkey";
        if (!SettingsMidiIndicatorsDraft.SequenceEqual(saved.Midi.Indicators ?? [])) yield return "MIDI status lights";
        if (!MatchesSavedMidiControls(saved.Midi.VolumeControls ?? [])) yield return "MIDI faders & knobs";
        if (!MidiPortFilter.AreEquivalent(_midiIncludedPorts, saved.Midi?.IncludedPorts)
            || !MidiPortFilter.AreEquivalent(_midiExcludedPorts, saved.Midi?.ExcludedPorts))
            yield return "MIDI port filter";
        if (!string.Equals(
            SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi(SettingsDefaultScheduleTimeZoneIdDraft),
            SettingsEditorViewModel.NormalizeScheduleTimeZoneIdForUi(saved.Routines.DefaultTimeZoneId),
            StringComparison.OrdinalIgnoreCase))
            yield return "Schedule time zone";
    }

    internal ApplySettingsBuildInput BuildAppliedSettingsInput(
        bool outputHotkeysEnabled,
        bool inputHotkeysEnabled,
        double overlayDurationSeconds,
        decimal seekStepSeconds,
        decimal outputVolumeStepPercent,
        decimal inputVolumeStepPercent,
        decimal foregroundVolumeStepPercent)
    {
        List<string> outputRoles = BuildRoleSelections(SettingsOutputRoleMultimediaDraft, SettingsOutputRoleCommunicationsDraft, SettingsOutputRoleConsoleDraft);
        List<string> inputRoles = BuildRoleSelections(SettingsInputRoleMultimediaDraft, SettingsInputRoleCommunicationsDraft, SettingsInputRoleConsoleDraft);

        return new ApplySettingsBuildInput(
            App: new ApplyAppBuildInput(
                AutoSaveEnabled: SettingsAutoSaveEnabledDraft,
                PlayAppSounds: SettingsPlayAppSoundsDraft,
                Theme: SettingsThemeDraft,
                AutoScrollToMixerOnRestore: SettingsAutoScrollToMixerOnRestoreDraft,
                CloseButtonBehavior: SettingsCloseButtonBehaviorDraft,
                MinimizeButtonBehavior: SettingsMinimizeButtonBehaviorDraft,
                TrayLeftClickAction: SettingsTrayLeftClickActionDraft,
                TrayDoubleClickAction: SettingsTrayDoubleClickActionDraft,
                TrayMiddleClickAction: SettingsTrayMiddleClickActionDraft,
                ShowTrayInputStatus: SettingsShowTrayInputStatusDraft),
            Startup: new ApplyStartupBuildInput(
                RunAtStartup: SettingsRunAtStartupDraft,
                UseScheduledStartup: SettingsUseScheduledStartupDraft,
                StartInTray: SettingsStartInTrayDraft,
                SuppressDeviceStartupWarnings: SettingsSuppressDeviceStartupWarningsDraft),
            DeviceSwitching: new ApplyDeviceSwitchingBuildInput(
                OutputReverseSwitchHotkey: _outputReverseHotkey.ToHotkeyString(),
                OutputHotkeysEnabled: outputHotkeysEnabled,
                InputReverseSwitchHotkey: _inputReverseHotkey.ToHotkeyString(),
                InputHotkeysEnabled: inputHotkeysEnabled,
                OutputSwitchRoles: outputRoles,
                InputSwitchRoles: inputRoles,
                OutputMuteAllDefaults: SettingsOutputMuteAllDefaultsDraft,
                InputMuteAllDefaults: SettingsInputMuteAllDefaultsDraft,
                PreserveAudioLevels: SettingsPreserveAudioLevelsDraft,
                KeepMuteStateWhenSwitching: SettingsKeepMuteStateWhenSwitchingDraft,
                BluetoothReconnectEnabled: SettingsBluetoothReconnectEnabledDraft,
                FallbackOutput: SettingsFallbackOutputDraft,
                FallbackInput: SettingsFallbackInputDraft,
                FallbackCommunications: SettingsFallbackCommunicationsDraft,
                FallbackReturn: SettingsFallbackReturnDraft,
                FallbackSkipRecording: SettingsFallbackSkipRecordingDraft),
            Hotkeys: new ApplyHotkeysBuildInput
            {
                ToggleAppVisibility = SettingsToggleAppVisibilityHotkeyDraft,
                ShowAudioStatus = SettingsShowAudioStatusHotkeyDraft,
                QuickDevicePicker = SettingsQuickDevicePickerHotkeyDraft,
                VolumeMixer = SettingsVolumeMixerHotkeyDraft,
                ShowCurrentTrack = SettingsShowCurrentTrackHotkeyDraft,
                CyclePlayer = SettingsCyclePlayerHotkeyDraft,
                NowPlaying = SettingsNowPlayingHotkeyDraft,
                CycleSeekStep = SettingsCycleSeekStepHotkeyDraft,
                PlayPause = SettingsPlayPauseHotkeyDraft,
                NextTrack = SettingsNextTrackHotkeyDraft,
                PreviousTrack = SettingsPreviousTrackHotkeyDraft,
                SeekForward = SettingsSeekForwardHotkeyDraft,
                SeekBackward = SettingsSeekBackwardHotkeyDraft,
                PreferredPlayer = SettingsPreferredPlayerDraft,
                AllowPlayerFallback = SettingsAllowPlayerFallbackDraft,
                SeekStepSeconds = seekStepSeconds,
                SeekCycleSteps = SettingsSeekCycleStepsDraft,
                MuteInput = SettingsMuteInputHotkeyDraft,
                MuteOutput = SettingsMuteOutputHotkeyDraft,
                Deafen = SettingsDeafenHotkeyDraft,
                PushToTalk = SettingsPushToTalkHotkeyDraft,
                PushToTalkEnabled = SettingsPushToTalkEnabledDraft,
                HoldToMute = SettingsHoldToMuteHotkeyDraft,
                ListenToInput = SettingsListenToInputHotkeyDraft,
                ListenMonitorOutputDeviceId = SettingsListenMonitorOutputDeviceIdDraft,
                ListenMonitorOutputDeviceName = _settingsListenMonitorOutputDeviceNameDraft,
                ListenMonitorOutputDeviceStableId = _settingsListenMonitorOutputDeviceStableIdDraft,
                OutputVolumeUp = SettingsOutputVolumeUpHotkeyDraft,
                OutputVolumeDown = SettingsOutputVolumeDownHotkeyDraft,
                InputVolumeUp = SettingsInputVolumeUpHotkeyDraft,
                InputVolumeDown = SettingsInputVolumeDownHotkeyDraft,
                SpecificApps = BuildSpecificApps(),
                ForegroundVolumeUp = SettingsForegroundVolumeUpHotkeyDraft,
                ForegroundVolumeDown = SettingsForegroundVolumeDownHotkeyDraft,
                ForegroundMute = SettingsForegroundMuteHotkeyDraft,
                OutputVolumeStepPercent = outputVolumeStepPercent,
                InputVolumeStepPercent = inputVolumeStepPercent,
                ForegroundVolumeStepPercent = foregroundVolumeStepPercent,
                MidiVolumeControls = BuildMidiVolumeMappingModels(),
                MidiIndicators = SettingsMidiIndicatorsDraft,
                MidiIncludedPorts = [.. _midiIncludedPorts],
                MidiExcludedPorts = [.. _midiExcludedPorts],
            },
            Overlay: new ApplyOverlayBuildInput(
                Enabled: SettingsOverlayEnabledDraft,
                Position: SettingsOverlayPositionDraft,
                DurationSeconds: overlayDurationSeconds,
                MonitorMode: SettingsOverlayMonitorModeDraft,
                ShowDeviceHotplugOverlays: SettingsOverlayHotplugEnabledDraft,
                CheckRoutingAfterSwitch: SettingsCheckRoutingAfterSwitchDraft,
                HideMediaDetails: SettingsHideMediaDetailsDraft),
            Diagnostics: new ApplyDiagnosticsBuildInput(
                LogLevel: SettingsLogLevelDraft.ToString(),
                RedactLogContent: SettingsRedactLogContentDraft,
                DeviceReferenceFileMode: SettingsDeviceReferenceFileModeDraft),
            AvailableOutputDevices: _getOutputDevices(),
            CheckForUpdates: SettingsCheckForUpdatesDraft,
            DefaultScheduleTimeZoneId: SettingsDefaultScheduleTimeZoneIdDraft);
    }

    private static List<string> BuildRoleSelections(bool multimedia, bool communications, bool console)
    {
        List<string> roles = [];
        if (multimedia) roles.Add("Multimedia");
        if (communications) roles.Add("Communications");
        if (console) roles.Add("Console");
        return roles;
    }
}
