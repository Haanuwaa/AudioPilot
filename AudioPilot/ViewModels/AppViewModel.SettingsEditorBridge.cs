using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    public SettingsEditorViewModel SettingsEditor { get; }

    private void OnSettingsEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)) return;
        OnPropertyChanged(e.PropertyName);
        if (e.PropertyName == nameof(SettingsAutoSaveEnabledDraft))
        {
            OnPropertyChanged(nameof(IsAutoSaveActive));
            OnPropertyChanged(nameof(IsAutoSavePendingActivation));
            OnPropertyChanged(nameof(ShowAutoSaveActiveBadge));
            OnPropertyChanged(nameof(IsSettingsAutoSaveBlockedByProblem));
        }
    }

    private void OnSettingsEditorErrorsChanged(object? sender, DataErrorsChangedEventArgs e) =>
        ErrorsChanged?.Invoke(this, e);

    public ObservableCollection<CycleDevice> SettingsListenMonitorOutputDevices => SettingsEditor.SettingsListenMonitorOutputDevices;

    public HotkeyViewModel SettingsToggleAppVisibilityHotkeyDraftCapture => SettingsEditor.SettingsToggleAppVisibilityHotkeyDraftCapture;
    public HotkeyViewModel SettingsShowAudioStatusHotkeyDraftCapture => SettingsEditor.SettingsShowAudioStatusHotkeyDraftCapture;
    public HotkeyViewModel SettingsQuickDevicePickerHotkeyDraftCapture => SettingsEditor.SettingsQuickDevicePickerHotkeyDraftCapture;
    public HotkeyViewModel SettingsVolumeMixerHotkeyDraftCapture => SettingsEditor.SettingsVolumeMixerHotkeyDraftCapture;
    public HotkeyViewModel SettingsShowCurrentTrackHotkeyDraftCapture => SettingsEditor.SettingsShowCurrentTrackHotkeyDraftCapture;
    public HotkeyViewModel SettingsCyclePlayerHotkeyDraftCapture => SettingsEditor.SettingsCyclePlayerHotkeyDraftCapture;
    public HotkeyViewModel SettingsNowPlayingHotkeyDraftCapture => SettingsEditor.SettingsNowPlayingHotkeyDraftCapture;
    public HotkeyViewModel SettingsCycleSeekStepHotkeyDraftCapture => SettingsEditor.SettingsCycleSeekStepHotkeyDraftCapture;
    public HotkeyViewModel SettingsPlayPauseHotkeyDraftCapture => SettingsEditor.SettingsPlayPauseHotkeyDraftCapture;
    public HotkeyViewModel SettingsNextTrackHotkeyDraftCapture => SettingsEditor.SettingsNextTrackHotkeyDraftCapture;
    public HotkeyViewModel SettingsPreviousTrackHotkeyDraftCapture => SettingsEditor.SettingsPreviousTrackHotkeyDraftCapture;
    public HotkeyViewModel SettingsSeekForwardHotkeyDraftCapture => SettingsEditor.SettingsSeekForwardHotkeyDraftCapture;
    public HotkeyViewModel SettingsSeekBackwardHotkeyDraftCapture => SettingsEditor.SettingsSeekBackwardHotkeyDraftCapture;
    public HotkeyViewModel SettingsMuteInputHotkeyDraftCapture => SettingsEditor.SettingsMuteInputHotkeyDraftCapture;
    public HotkeyViewModel SettingsMuteOutputHotkeyDraftCapture => SettingsEditor.SettingsMuteOutputHotkeyDraftCapture;
    public HotkeyViewModel SettingsDeafenHotkeyDraftCapture => SettingsEditor.SettingsDeafenHotkeyDraftCapture;
    public HotkeyViewModel SettingsListenToInputHotkeyDraftCapture => SettingsEditor.SettingsListenToInputHotkeyDraftCapture;
    public HotkeyViewModel SettingsOutputVolumeUpHotkeyDraftCapture => SettingsEditor.SettingsOutputVolumeUpHotkeyDraftCapture;
    public HotkeyViewModel SettingsOutputVolumeDownHotkeyDraftCapture => SettingsEditor.SettingsOutputVolumeDownHotkeyDraftCapture;
    public HotkeyViewModel SettingsInputVolumeUpHotkeyDraftCapture => SettingsEditor.SettingsInputVolumeUpHotkeyDraftCapture;
    public HotkeyViewModel SettingsInputVolumeDownHotkeyDraftCapture => SettingsEditor.SettingsInputVolumeDownHotkeyDraftCapture;
    public HotkeyViewModel SettingsForegroundVolumeUpHotkeyDraftCapture => SettingsEditor.SettingsForegroundVolumeUpHotkeyDraftCapture;
    public HotkeyViewModel SettingsForegroundVolumeDownHotkeyDraftCapture => SettingsEditor.SettingsForegroundVolumeDownHotkeyDraftCapture;
    public HotkeyViewModel SettingsForegroundMuteHotkeyDraftCapture => SettingsEditor.SettingsForegroundMuteHotkeyDraftCapture;
    public HotkeyViewModel SettingsPushToTalkHotkeyDraftCapture => SettingsEditor.SettingsPushToTalkHotkeyDraftCapture;
    public HotkeyViewModel SettingsHoldToMuteHotkeyDraftCapture => SettingsEditor.SettingsHoldToMuteHotkeyDraftCapture;

    public IEnumerable<AppTheme> AvailableThemes => SettingsEditor.AvailableThemes;
    public IEnumerable<LogLevel> AvailableLogLevels => SettingsEditor.AvailableLogLevels;
    public IEnumerable<OverlayPosition> AvailableOverlayPositions => SettingsEditor.AvailableOverlayPositions;
    public IEnumerable<DeviceReferenceFileMode> AvailableDeviceReferenceFileModes => SettingsEditor.AvailableDeviceReferenceFileModes;
    public IEnumerable<StartupTrayBehavior> AvailableStartupTrayBehaviors => SettingsEditor.AvailableStartupTrayBehaviors;
    public IEnumerable<CloseButtonBehavior> AvailableCloseButtonBehaviors => SettingsEditor.AvailableCloseButtonBehaviors;
    public IEnumerable<MinimizeButtonBehavior> AvailableMinimizeButtonBehaviors => SettingsEditor.AvailableMinimizeButtonBehaviors;
    public IEnumerable<TrayLeftClickAction> AvailableTrayLeftClickActions => SettingsEditor.AvailableTrayLeftClickActions;
    public IEnumerable<OverlayMonitorMode> AvailableOverlayMonitorModes => SettingsEditor.AvailableOverlayMonitorModes;
    public IEnumerable<MidiVolumeTargetKind> AvailableMidiVolumeTargets => SettingsEditor.AvailableMidiVolumeTargets;
    public IEnumerable<MidiVolumeControlMode> AvailableMidiVolumeModes => SettingsEditor.AvailableMidiVolumeModes;
    public ObservableCollection<MidiVolumeMappingDraftViewModel> SettingsMidiVolumeControlsDraft => SettingsEditor.SettingsMidiVolumeControlsDraft;
    public System.Windows.Input.ICommand AddMidiVolumeControlCommand => SettingsEditor.AddMidiVolumeControlCommand;
    public System.Windows.Input.ICommand DetectMidiPortsCommand => SettingsEditor.DetectMidiPortsCommand;
    public string DetectedMidiPortsSummary => SettingsEditor.DetectedMidiPortsSummary;
    public bool HasDetectedMidiPortsSummary => SettingsEditor.HasDetectedMidiPortsSummary;

    public bool HasErrors => SettingsEditor.HasErrors;
    public IReadOnlyDictionary<string, LocalizedText> SettingsFieldGuidance => SettingsEditor.SettingsFieldGuidance;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;
    public IEnumerable GetErrors(string? propertyName) => SettingsEditor.GetErrors(propertyName);

    public bool SettingsRunAtStartupDraft { get => SettingsEditor.SettingsRunAtStartupDraft; set => SettingsEditor.SettingsRunAtStartupDraft = value; }
    public bool SettingsCheckForUpdatesDraft { get => SettingsEditor.SettingsCheckForUpdatesDraft; set => SettingsEditor.SettingsCheckForUpdatesDraft = value; }
    public bool SettingsUseScheduledStartupDraft { get => SettingsEditor.SettingsUseScheduledStartupDraft; set => SettingsEditor.SettingsUseScheduledStartupDraft = value; }
    public StartupTrayBehavior SettingsStartInTrayDraft { get => SettingsEditor.SettingsStartInTrayDraft; set => SettingsEditor.SettingsStartInTrayDraft = value; }
    public CloseButtonBehavior SettingsCloseButtonBehaviorDraft { get => SettingsEditor.SettingsCloseButtonBehaviorDraft; set => SettingsEditor.SettingsCloseButtonBehaviorDraft = value; }
    public MinimizeButtonBehavior SettingsMinimizeButtonBehaviorDraft { get => SettingsEditor.SettingsMinimizeButtonBehaviorDraft; set => SettingsEditor.SettingsMinimizeButtonBehaviorDraft = value; }
    public TrayLeftClickAction SettingsTrayLeftClickActionDraft { get => SettingsEditor.SettingsTrayLeftClickActionDraft; set => SettingsEditor.SettingsTrayLeftClickActionDraft = value; }
    public TrayLeftClickAction SettingsTrayDoubleClickActionDraft { get => SettingsEditor.SettingsTrayDoubleClickActionDraft; set => SettingsEditor.SettingsTrayDoubleClickActionDraft = value; }
    public TrayLeftClickAction SettingsTrayMiddleClickActionDraft { get => SettingsEditor.SettingsTrayMiddleClickActionDraft; set => SettingsEditor.SettingsTrayMiddleClickActionDraft = value; }
    public bool SettingsShowTrayInputStatusDraft { get => SettingsEditor.SettingsShowTrayInputStatusDraft; set => SettingsEditor.SettingsShowTrayInputStatusDraft = value; }
    public bool SettingsOverlayHotplugEnabledDraft { get => SettingsEditor.SettingsOverlayHotplugEnabledDraft; set => SettingsEditor.SettingsOverlayHotplugEnabledDraft = value; }
    public bool SettingsCheckRoutingAfterSwitchDraft { get => SettingsEditor.SettingsCheckRoutingAfterSwitchDraft; set => SettingsEditor.SettingsCheckRoutingAfterSwitchDraft = value; }
    public bool SettingsHideMediaDetailsDraft { get => SettingsEditor.SettingsHideMediaDetailsDraft; set => SettingsEditor.SettingsHideMediaDetailsDraft = value; }
    public OverlayMonitorMode SettingsOverlayMonitorModeDraft { get => SettingsEditor.SettingsOverlayMonitorModeDraft; set => SettingsEditor.SettingsOverlayMonitorModeDraft = value; }
    public bool SettingsAutoSaveEnabledDraft { get => SettingsEditor.SettingsAutoSaveEnabledDraft; set => SettingsEditor.SettingsAutoSaveEnabledDraft = value; }
    public bool SettingsPlayAppSoundsDraft { get => SettingsEditor.SettingsPlayAppSoundsDraft; set => SettingsEditor.SettingsPlayAppSoundsDraft = value; }
    public AppTheme SettingsThemeDraft { get => SettingsEditor.SettingsThemeDraft; set => SettingsEditor.SettingsThemeDraft = value; }
    public bool SettingsPreserveAudioLevelsDraft { get => SettingsEditor.SettingsPreserveAudioLevelsDraft; set => SettingsEditor.SettingsPreserveAudioLevelsDraft = value; }
    public bool SettingsKeepMuteStateWhenSwitchingDraft { get => SettingsEditor.SettingsKeepMuteStateWhenSwitchingDraft; set => SettingsEditor.SettingsKeepMuteStateWhenSwitchingDraft = value; }
    public bool SettingsAutoScrollToMixerOnRestoreDraft { get => SettingsEditor.SettingsAutoScrollToMixerOnRestoreDraft; set => SettingsEditor.SettingsAutoScrollToMixerOnRestoreDraft = value; }
    public bool SettingsSuppressDeviceStartupWarningsDraft { get => SettingsEditor.SettingsSuppressDeviceStartupWarningsDraft; set => SettingsEditor.SettingsSuppressDeviceStartupWarningsDraft = value; }
    public bool SettingsOverlayEnabledDraft { get => SettingsEditor.SettingsOverlayEnabledDraft; set => SettingsEditor.SettingsOverlayEnabledDraft = value; }
    public LogLevel SettingsLogLevelDraft { get => SettingsEditor.SettingsLogLevelDraft; set => SettingsEditor.SettingsLogLevelDraft = value; }
    public bool SettingsRedactLogContentDraft { get => SettingsEditor.SettingsRedactLogContentDraft; set => SettingsEditor.SettingsRedactLogContentDraft = value; }
    public bool SettingsBluetoothReconnectEnabledDraft { get => SettingsEditor.SettingsBluetoothReconnectEnabledDraft; set => SettingsEditor.SettingsBluetoothReconnectEnabledDraft = value; }
    public DeviceReferenceFileMode SettingsDeviceReferenceFileModeDraft { get => SettingsEditor.SettingsDeviceReferenceFileModeDraft; set => SettingsEditor.SettingsDeviceReferenceFileModeDraft = value; }
    public bool SettingsPushToTalkEnabledDraft { get => SettingsEditor.SettingsPushToTalkEnabledDraft; set => SettingsEditor.SettingsPushToTalkEnabledDraft = value; }

    public string SettingsPlayPauseHotkeyDraft { get => SettingsEditor.SettingsPlayPauseHotkeyDraft; set => SettingsEditor.SettingsPlayPauseHotkeyDraft = value; }
    public string SettingsShowCurrentTrackHotkeyDraft { get => SettingsEditor.SettingsShowCurrentTrackHotkeyDraft; set => SettingsEditor.SettingsShowCurrentTrackHotkeyDraft = value; }
    public string SettingsCyclePlayerHotkeyDraft { get => SettingsEditor.SettingsCyclePlayerHotkeyDraft; set => SettingsEditor.SettingsCyclePlayerHotkeyDraft = value; }
    public string SettingsNowPlayingHotkeyDraft { get => SettingsEditor.SettingsNowPlayingHotkeyDraft; set => SettingsEditor.SettingsNowPlayingHotkeyDraft = value; }
    public string SettingsCycleSeekStepHotkeyDraft { get => SettingsEditor.SettingsCycleSeekStepHotkeyDraft; set => SettingsEditor.SettingsCycleSeekStepHotkeyDraft = value; }
    public string SettingsToggleAppVisibilityHotkeyDraft { get => SettingsEditor.SettingsToggleAppVisibilityHotkeyDraft; set => SettingsEditor.SettingsToggleAppVisibilityHotkeyDraft = value; }
    public string SettingsShowAudioStatusHotkeyDraft { get => SettingsEditor.SettingsShowAudioStatusHotkeyDraft; set => SettingsEditor.SettingsShowAudioStatusHotkeyDraft = value; }
    public string SettingsQuickDevicePickerHotkeyDraft { get => SettingsEditor.SettingsQuickDevicePickerHotkeyDraft; set => SettingsEditor.SettingsQuickDevicePickerHotkeyDraft = value; }
    public string SettingsVolumeMixerHotkeyDraft { get => SettingsEditor.SettingsVolumeMixerHotkeyDraft; set => SettingsEditor.SettingsVolumeMixerHotkeyDraft = value; }
    public string SettingsNextTrackHotkeyDraft { get => SettingsEditor.SettingsNextTrackHotkeyDraft; set => SettingsEditor.SettingsNextTrackHotkeyDraft = value; }
    public string SettingsPreviousTrackHotkeyDraft { get => SettingsEditor.SettingsPreviousTrackHotkeyDraft; set => SettingsEditor.SettingsPreviousTrackHotkeyDraft = value; }
    public string SettingsSeekForwardHotkeyDraft { get => SettingsEditor.SettingsSeekForwardHotkeyDraft; set => SettingsEditor.SettingsSeekForwardHotkeyDraft = value; }
    public string SettingsSeekBackwardHotkeyDraft { get => SettingsEditor.SettingsSeekBackwardHotkeyDraft; set => SettingsEditor.SettingsSeekBackwardHotkeyDraft = value; }
    public string SettingsMuteInputHotkeyDraft { get => SettingsEditor.SettingsMuteInputHotkeyDraft; set => SettingsEditor.SettingsMuteInputHotkeyDraft = value; }
    public string SettingsMuteOutputHotkeyDraft { get => SettingsEditor.SettingsMuteOutputHotkeyDraft; set => SettingsEditor.SettingsMuteOutputHotkeyDraft = value; }
    public string SettingsDeafenHotkeyDraft { get => SettingsEditor.SettingsDeafenHotkeyDraft; set => SettingsEditor.SettingsDeafenHotkeyDraft = value; }
    public string SettingsListenToInputHotkeyDraft { get => SettingsEditor.SettingsListenToInputHotkeyDraft; set => SettingsEditor.SettingsListenToInputHotkeyDraft = value; }
    public string SettingsOutputVolumeUpHotkeyDraft { get => SettingsEditor.SettingsOutputVolumeUpHotkeyDraft; set => SettingsEditor.SettingsOutputVolumeUpHotkeyDraft = value; }
    public string SettingsOutputVolumeDownHotkeyDraft { get => SettingsEditor.SettingsOutputVolumeDownHotkeyDraft; set => SettingsEditor.SettingsOutputVolumeDownHotkeyDraft = value; }
    public string SettingsInputVolumeUpHotkeyDraft { get => SettingsEditor.SettingsInputVolumeUpHotkeyDraft; set => SettingsEditor.SettingsInputVolumeUpHotkeyDraft = value; }
    public string SettingsForegroundVolumeUpHotkeyDraft { get => SettingsEditor.SettingsForegroundVolumeUpHotkeyDraft; set => SettingsEditor.SettingsForegroundVolumeUpHotkeyDraft = value; }
    public string SettingsForegroundVolumeDownHotkeyDraft { get => SettingsEditor.SettingsForegroundVolumeDownHotkeyDraft; set => SettingsEditor.SettingsForegroundVolumeDownHotkeyDraft = value; }
    public string SettingsForegroundMuteHotkeyDraft { get => SettingsEditor.SettingsForegroundMuteHotkeyDraft; set => SettingsEditor.SettingsForegroundMuteHotkeyDraft = value; }
    public string SettingsPushToTalkHotkeyDraft { get => SettingsEditor.SettingsPushToTalkHotkeyDraft; set => SettingsEditor.SettingsPushToTalkHotkeyDraft = value; }
    public string SettingsHoldToMuteHotkeyDraft { get => SettingsEditor.SettingsHoldToMuteHotkeyDraft; set => SettingsEditor.SettingsHoldToMuteHotkeyDraft = value; }
    public string SettingsInputVolumeDownHotkeyDraft { get => SettingsEditor.SettingsInputVolumeDownHotkeyDraft; set => SettingsEditor.SettingsInputVolumeDownHotkeyDraft = value; }

    public bool SettingsAppShortcutsExpanded { get => SettingsEditor.SettingsAppShortcutsExpanded; set => SettingsEditor.SettingsAppShortcutsExpanded = value; }
    public bool SettingsMediaShortcutsExpanded { get => SettingsEditor.SettingsMediaShortcutsExpanded; set => SettingsEditor.SettingsMediaShortcutsExpanded = value; }
    public bool SettingsMuteShortcutsExpanded { get => SettingsEditor.SettingsMuteShortcutsExpanded; set => SettingsEditor.SettingsMuteShortcutsExpanded = value; }
    public bool SettingsSeekControlsExpanded { get => SettingsEditor.SettingsSeekControlsExpanded; set => SettingsEditor.SettingsSeekControlsExpanded = value; }
    public bool SettingsOutputVolumeControlsExpanded { get => SettingsEditor.SettingsOutputVolumeControlsExpanded; set => SettingsEditor.SettingsOutputVolumeControlsExpanded = value; }
    public bool SettingsInputVolumeControlsExpanded { get => SettingsEditor.SettingsInputVolumeControlsExpanded; set => SettingsEditor.SettingsInputVolumeControlsExpanded = value; }
    public bool SettingsForegroundVolumeControlsExpanded { get => SettingsEditor.SettingsForegroundVolumeControlsExpanded; set => SettingsEditor.SettingsForegroundVolumeControlsExpanded = value; }
    public bool SettingsMicrophoneHoldControlsExpanded { get => SettingsEditor.SettingsMicrophoneHoldControlsExpanded; set => SettingsEditor.SettingsMicrophoneHoldControlsExpanded = value; }
    public bool SettingsTrayClicksExpanded { get => SettingsEditor.SettingsTrayClicksExpanded; set => SettingsEditor.SettingsTrayClicksExpanded = value; }
    public bool SettingsMidiVolumeControlsExpanded { get => SettingsEditor.SettingsMidiVolumeControlsExpanded; set => SettingsEditor.SettingsMidiVolumeControlsExpanded = value; }
    public bool SettingsMidiPortFilterExpanded { get => SettingsEditor.SettingsMidiPortFilterExpanded; set => SettingsEditor.SettingsMidiPortFilterExpanded = value; }

    public string SettingsSeekStepSecondsDraft { get => SettingsEditor.SettingsSeekStepSecondsDraft; set => SettingsEditor.SettingsSeekStepSecondsDraft = value; }
    public string SettingsSeekCycleStepsDraft { get => SettingsEditor.SettingsSeekCycleStepsDraft; set => SettingsEditor.SettingsSeekCycleStepsDraft = value; }
    public string SettingsOutputVolumeStepPercentDraft { get => SettingsEditor.SettingsOutputVolumeStepPercentDraft; set => SettingsEditor.SettingsOutputVolumeStepPercentDraft = value; }
    public string SettingsInputVolumeStepPercentDraft { get => SettingsEditor.SettingsInputVolumeStepPercentDraft; set => SettingsEditor.SettingsInputVolumeStepPercentDraft = value; }
    public string SettingsForegroundVolumeStepPercentDraft { get => SettingsEditor.SettingsForegroundVolumeStepPercentDraft; set => SettingsEditor.SettingsForegroundVolumeStepPercentDraft = value; }
    public string SettingsMidiIncludedPortsDraft { get => SettingsEditor.SettingsMidiIncludedPortsDraft; set => SettingsEditor.SettingsMidiIncludedPortsDraft = value; }
    public string SettingsMidiExcludedPortsDraft { get => SettingsEditor.SettingsMidiExcludedPortsDraft; set => SettingsEditor.SettingsMidiExcludedPortsDraft = value; }
    public IReadOnlyList<ScheduleTimeZoneOption> AvailableScheduleTimeZones => SettingsEditor.AvailableScheduleTimeZones;
    public string SettingsDefaultScheduleTimeZoneIdDraft { get => SettingsEditor.SettingsDefaultScheduleTimeZoneIdDraft; set => SettingsEditor.SettingsDefaultScheduleTimeZoneIdDraft = value; }
    public string SettingsListenMonitorOutputDeviceIdDraft { get => SettingsEditor.SettingsListenMonitorOutputDeviceIdDraft; set => SettingsEditor.SettingsListenMonitorOutputDeviceIdDraft = value; }

    public bool SettingsOutputRoleMultimediaDraft { get => SettingsEditor.SettingsOutputRoleMultimediaDraft; set => SettingsEditor.SettingsOutputRoleMultimediaDraft = value; }
    public bool SettingsOutputRoleCommunicationsDraft { get => SettingsEditor.SettingsOutputRoleCommunicationsDraft; set => SettingsEditor.SettingsOutputRoleCommunicationsDraft = value; }
    public bool SettingsOutputRoleConsoleDraft { get => SettingsEditor.SettingsOutputRoleConsoleDraft; set => SettingsEditor.SettingsOutputRoleConsoleDraft = value; }
    public bool SettingsInputRoleMultimediaDraft { get => SettingsEditor.SettingsInputRoleMultimediaDraft; set => SettingsEditor.SettingsInputRoleMultimediaDraft = value; }
    public bool SettingsInputRoleCommunicationsDraft { get => SettingsEditor.SettingsInputRoleCommunicationsDraft; set => SettingsEditor.SettingsInputRoleCommunicationsDraft = value; }
    public bool SettingsInputRoleConsoleDraft { get => SettingsEditor.SettingsInputRoleConsoleDraft; set => SettingsEditor.SettingsInputRoleConsoleDraft = value; }
    public OverlayPosition SettingsOverlayPositionDraft { get => SettingsEditor.SettingsOverlayPositionDraft; set => SettingsEditor.SettingsOverlayPositionDraft = value; }
    public string SettingsOverlayDurationSecondsDraft { get => SettingsEditor.SettingsOverlayDurationSecondsDraft; set => SettingsEditor.SettingsOverlayDurationSecondsDraft = value; }

    public bool OutputHotkeyHasConflict => SettingsEditor.OutputHotkeyHasConflict;
    public bool OutputReverseHotkeyHasConflict => SettingsEditor.OutputReverseHotkeyHasConflict;
    public bool InputHotkeyHasConflict => SettingsEditor.InputHotkeyHasConflict;
    public bool InputReverseHotkeyHasConflict => SettingsEditor.InputReverseHotkeyHasConflict;
    public bool SettingsToggleAppVisibilityHotkeyHasConflict => SettingsEditor.SettingsToggleAppVisibilityHotkeyHasConflict;
    public bool SettingsShowAudioStatusHotkeyHasConflict => SettingsEditor.SettingsShowAudioStatusHotkeyHasConflict;
    public bool SettingsQuickDevicePickerHotkeyHasConflict => SettingsEditor.SettingsQuickDevicePickerHotkeyHasConflict;
    public bool SettingsVolumeMixerHotkeyHasConflict => SettingsEditor.SettingsVolumeMixerHotkeyHasConflict;
    public bool SettingsShowCurrentTrackHotkeyHasConflict => SettingsEditor.SettingsShowCurrentTrackHotkeyHasConflict;
    public bool SettingsCyclePlayerHotkeyHasConflict => SettingsEditor.SettingsCyclePlayerHotkeyHasConflict;
    public bool SettingsNowPlayingHotkeyHasConflict => SettingsEditor.SettingsNowPlayingHotkeyHasConflict;
    public bool SettingsCycleSeekStepHotkeyHasConflict => SettingsEditor.SettingsCycleSeekStepHotkeyHasConflict;
    public bool SettingsPlayPauseHotkeyHasConflict => SettingsEditor.SettingsPlayPauseHotkeyHasConflict;
    public bool SettingsNextTrackHotkeyHasConflict => SettingsEditor.SettingsNextTrackHotkeyHasConflict;
    public bool SettingsPreviousTrackHotkeyHasConflict => SettingsEditor.SettingsPreviousTrackHotkeyHasConflict;
    public bool SettingsSeekForwardHotkeyHasConflict => SettingsEditor.SettingsSeekForwardHotkeyHasConflict;
    public bool SettingsSeekBackwardHotkeyHasConflict => SettingsEditor.SettingsSeekBackwardHotkeyHasConflict;
    public bool SettingsMuteInputHotkeyHasConflict => SettingsEditor.SettingsMuteInputHotkeyHasConflict;
    public bool SettingsMuteOutputHotkeyHasConflict => SettingsEditor.SettingsMuteOutputHotkeyHasConflict;
    public bool SettingsDeafenHotkeyHasConflict => SettingsEditor.SettingsDeafenHotkeyHasConflict;
    public bool SettingsListenToInputHotkeyHasConflict => SettingsEditor.SettingsListenToInputHotkeyHasConflict;
    public bool SettingsOutputVolumeUpHotkeyHasConflict => SettingsEditor.SettingsOutputVolumeUpHotkeyHasConflict;
    public bool SettingsOutputVolumeDownHotkeyHasConflict => SettingsEditor.SettingsOutputVolumeDownHotkeyHasConflict;
    public bool SettingsInputVolumeUpHotkeyHasConflict => SettingsEditor.SettingsInputVolumeUpHotkeyHasConflict;
    public bool SettingsInputVolumeDownHotkeyHasConflict => SettingsEditor.SettingsInputVolumeDownHotkeyHasConflict;
    public bool SettingsForegroundVolumeUpHotkeyHasConflict => SettingsEditor.SettingsForegroundVolumeUpHotkeyHasConflict;
    public bool SettingsForegroundVolumeDownHotkeyHasConflict => SettingsEditor.SettingsForegroundVolumeDownHotkeyHasConflict;
    public bool SettingsForegroundMuteHotkeyHasConflict => SettingsEditor.SettingsForegroundMuteHotkeyHasConflict;
    public bool SettingsPushToTalkHotkeyHasConflict => SettingsEditor.SettingsPushToTalkHotkeyHasConflict;
    public bool SettingsHoldToMuteHotkeyHasConflict => SettingsEditor.SettingsHoldToMuteHotkeyHasConflict;

    internal void SyncSettingsDraftFromCurrentState(Settings? previous = null) =>
        SettingsEditor.SyncFromCurrentState(previous);

    private void SyncMirroredSettingsDraftsFromLiveState(bool? runAtStartup = null, AppTheme? theme = null) =>
        SettingsEditor.SyncMirroredLiveState(runAtStartup, theme);

    private void RefreshSettingsFieldValidation() => SettingsEditor.RefreshFieldValidation();

    private void RefreshHotkeyConflictIndicators() => SettingsEditor.RefreshConflictIndicators();

    private void RefreshRegistrationWarningsForAllHotkeys(Settings settings) =>
        SettingsEditor.RefreshRegistrationWarningsForAllHotkeys(settings);

    private void RefreshRegistrationWarningsForSwitchHotkeys(Settings settings) =>
        SettingsEditor.RefreshRegistrationWarningsForSwitchHotkeys(settings);

    private void AcknowledgePersistedHotkeys(Settings settings, bool deferWhileEditing, bool switchOnly = false) =>
        SettingsEditor.AcknowledgePersistedHotkeys(settings, deferWhileEditing, switchOnly);

    private Settings BuildCurrentHotkeySnapshot() => SettingsEditor.BuildCurrentHotkeySnapshot();

    internal void RefreshHotkeyDisplayLabels() => SettingsEditor.RefreshHotkeyDisplayLabels();

    internal void ReportHotkeyAvailability() => _shell.ReportHotkeyAvailability(_hotkeys.CaptureRuntimeSnapshot());

    private IEnumerable<string> EnumerateSettingsDraftChanges(Settings saved, bool includeStartupMirror = true) =>
        SettingsEditor.EnumerateDraftChanges(saved, includeStartupMirror);

    private bool TryGetSettingsOverlayDurationSeconds(out double value) => SettingsEditor.TryGetOverlayDurationSeconds(out value);

    private static bool HasConfiguredHotkeyDraft(string? value) =>
        SettingsEditorViewModel.HasConfiguredHotkeyDraft(value);

    private static bool TryResolveVolumeStepPercent(string rawValue, decimal fallbackValue, bool required, out decimal value) =>
        SettingsEditorViewModel.TryResolveVolumeStepPercent(rawValue, fallbackValue, required, out value);

    private static string FormatOverlayDuration(double seconds) => SettingsEditorViewModel.FormatOverlayDuration(seconds);

    internal static SettingsCommitValidationResult ValidateSettingsForCommit(Settings candidate) =>
        SettingsCommitValidator.Validate(candidate);

    internal static List<string> BuildDuplicateHotkeyConflicts(Settings settings) =>
        SettingsCommitValidator.BuildDuplicateHotkeyConflicts(settings);

    internal static HashSet<string> BuildAssignedHotkeyKeySet(Settings settings, string? excludedRoutineId = null) =>
        SettingsEditorViewModel.BuildAssignedHotkeyKeySet(settings, excludedRoutineId);

    internal static HashSet<string> BuildDuplicateHotkeyKeySet(Settings settings) =>
        SettingsEditorViewModel.BuildDuplicateHotkeyKeySet(settings);

    internal static bool AreHotkeyStringsEquivalent(string? left, string? right) =>
        SettingsEditorViewModel.AreHotkeyStringsEquivalent(left, right);

    private static List<string> GetHotkeyRegistrationWarnings(HotkeyRegistrationResult result) =>
        SettingsEditorViewModel.GetHotkeyRegistrationWarnings(result);

    private static List<string> GetSwitchHotkeyRegistrationWarnings(SwitchHotkeyRegistrationResult result) =>
        SettingsEditorViewModel.GetSwitchHotkeyRegistrationWarnings(result);
}
