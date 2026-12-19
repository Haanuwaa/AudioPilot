using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

/// <summary>Selectable option for the schedule time zone ComboBox, where an empty ID means follow the Windows time zone.</summary>
public sealed record ScheduleTimeZoneOption(string Id, string? ExplicitDisplayName)
{
    public static Func<LocalizationService, string> HelpPresentation { get; } =
        static localization => localization.FormatKey("Settings_ScheduleTimeZoneHelp", TimeZoneInfo.Local.DisplayName);

    public Func<LocalizationService, string> DisplayPresentation => Display;

    internal string Display(LocalizationService localization) => ExplicitDisplayName ?? localization["Settings_ScheduleTimeZoneAuto"];

    public override string ToString() => Display(LocalizationService.Default);
}

internal sealed record SettingsEditorCallbacks(
    Func<Settings?> GetCachedSettings,
    Func<AppTheme> GetLiveTheme,
    Func<bool> GetLiveRunAtStartup,
    Func<bool> GetOutputHotkeysEnabled,
    Func<bool> GetInputHotkeysEnabled,
    Func<IEnumerable<AudioRoutine>> GetRoutines,
    Func<IDisposable> SuppressAutoSave,
    Action OnLanguageChanged,
    Action ReportHotkeyAvailability,
    Action QueueSettingsFeedbackRefresh,
    Action<bool> NotifyPushToTalkModeChanged,
    Action<bool> SetUpdatesEnabled,
    Func<(bool PreserveAudioLevels, bool KeepMuteStateWhenSwitching, bool OverlayEnabled, OverlayPosition OverlayPosition, string OverlayDurationSecondsText)> GetLiveMirroredState,
    Action? MarkDraftDirtyWithoutAutoSave = null,
    Func<IReadOnlyList<string>>? EnumerateMidiPorts = null);

/// <summary>Owns Settings tab draft values, hotkey capture drafts, field validation, change diffing, and conflict warnings.</summary>
public sealed partial class SettingsEditorViewModel : INotifyPropertyChanged, INotifyDataErrorInfo
{
    private readonly HotkeyService _hotkeys;
    private readonly LocalizationService _localization;
    private readonly Func<IReadOnlyList<CycleDevice>> _getOutputDevices;
    private readonly HotkeyViewModel _outputHotkey;
    private readonly HotkeyViewModel _outputReverseHotkey;
    private readonly HotkeyViewModel _inputHotkey;
    private readonly HotkeyViewModel _inputReverseHotkey;
    private readonly SettingsEditorCallbacks _callbacks;
    private readonly List<(HotkeyViewModel Draft, PropertyChangedEventHandler Handler)> _hotkeyDraftHandlers = [];
    private readonly HashSet<string> _hotkeyConflictKeys = [with(StringComparer.OrdinalIgnoreCase)];
    private int _suppressHotkeyDraftNotifications;

    private readonly AppTheme[] _availableThemes = Enum.GetValues<AppTheme>();
    private readonly LogLevel[] _availableLogLevels = Enum.GetValues<LogLevel>();
    private readonly OverlayPosition[] _availableOverlayPositions = Enum.GetValues<OverlayPosition>();
    private readonly DeviceReferenceFileMode[] _availableDeviceReferenceFileModes = Enum.GetValues<DeviceReferenceFileMode>();
    private readonly StartupTrayBehavior[] _availableStartupTrayBehaviors = Enum.GetValues<StartupTrayBehavior>();
    private readonly CloseButtonBehavior[] _availableCloseButtonBehaviors = Enum.GetValues<CloseButtonBehavior>();
    private readonly MinimizeButtonBehavior[] _availableMinimizeButtonBehaviors = Enum.GetValues<MinimizeButtonBehavior>();
    private readonly TrayLeftClickAction[] _availableTrayLeftClickActions = Enum.GetValues<TrayLeftClickAction>();
    private readonly OverlayMonitorMode[] _availableOverlayMonitorModes = Enum.GetValues<OverlayMonitorMode>();
    private readonly MidiVolumeTargetKind[] _availableMidiVolumeTargets = Enum.GetValues<MidiVolumeTargetKind>();
    private readonly MidiVolumeControlMode[] _availableMidiVolumeModes = Enum.GetValues<MidiVolumeControlMode>();
    private readonly ObservableCollection<MidiVolumeMappingDraftViewModel> _settingsMidiVolumeControlsDraft = [];
    private readonly RelayCommand _addMidiVolumeControlCommand;
    private MidiVolumeMappingDraftViewModel? _learningMidiVolumeDraft;
    private IDisposable? _midiVolumeLearnCaptureLease;
    private int _midiVolumeLearnEpoch;
    internal static readonly MidiPortDiscovery OutputDiscovery = new(() => [.. MidiOutputPort.Names()]);
    private MidiPortScan _lastOutputScan;
    private List<string> _midiIncludedPorts = [];
    private List<string> _midiExcludedPorts = [];
    private IReadOnlyList<string>? _lastDetectedMidiPorts;
    private string _detectedMidiPortsSummary = string.Empty;

    private string _settingsLanguageDraft = "System";
    private long _languageEditRevision;
    private bool _settingsAutoSaveEnabledDraft;
    private bool _settingsPlayAppSoundsDraft = true;
    private bool _settingsRunAtStartupDraft;
    private bool _settingsUseScheduledStartupDraft;
    private StartupTrayBehavior _settingsStartInTrayDraft = StartupTrayBehavior.WindowsStartupOnly;
    private bool _settingsCheckForUpdatesDraft;
    private AppTheme _settingsThemeDraft = AppTheme.System;
    private bool _settingsPreserveAudioLevelsDraft = true;
    private bool _settingsKeepMuteStateWhenSwitchingDraft = true;
    private bool _settingsAutoScrollToMixerOnRestoreDraft = true;
    private CloseButtonBehavior _settingsCloseButtonBehaviorDraft = CloseButtonBehavior.Exit;
    private MinimizeButtonBehavior _settingsMinimizeButtonBehaviorDraft = MinimizeButtonBehavior.HideToTray;
    private TrayLeftClickAction _settingsTrayLeftClickActionDraft = TrayLeftClickAction.ToggleWindow;
    private TrayLeftClickAction _settingsTrayDoubleClickActionDraft = TrayLeftClickAction.None;
    private TrayLeftClickAction _settingsTrayMiddleClickActionDraft = TrayLeftClickAction.None;
    private bool _settingsSuppressDeviceStartupWarningsDraft;
    private bool _settingsOverlayEnabledDraft = true;
    private bool _settingsOverlayHotplugEnabledDraft = true;
    private OverlayMonitorMode _settingsOverlayMonitorModeDraft = OverlayMonitorMode.Cursor;
    private bool _settingsBluetoothReconnectEnabledDraft = true;
    private DeviceReferenceFileMode _settingsDeviceReferenceFileModeDraft = DeviceReferenceFileMode.Off;
    private LogLevel _settingsLogLevelDraft = LogLevel.Info;
    private bool _settingsRedactLogContentDraft = true;
    private bool _settingsOutputRoleMultimediaDraft = true;
    private bool _settingsOutputRoleCommunicationsDraft = true;
    private bool _settingsOutputRoleConsoleDraft = true;
    private bool _settingsInputRoleMultimediaDraft = true;
    private bool _settingsInputRoleCommunicationsDraft = true;
    private bool _settingsInputRoleConsoleDraft = true;
    private OverlayPosition _settingsOverlayPositionDraft = OverlayPosition.TopRight;
    private string _settingsOverlayDurationSecondsDraft = FormatOverlayDuration(AppConstants.Timing.OverlayAutoHideSeconds);
    private string _settingsMasterVolumeStepPercentDraft = "5";
    private string _settingsSeekStepSecondsDraft = "10s";
    private string _settingsMicVolumeStepPercentDraft = "5";
    private string _settingsForegroundVolumeStepPercentDraft = "5";
    private string _settingsListenMonitorOutputDeviceIdDraft = string.Empty;
    private string _settingsListenMonitorOutputDeviceNameDraft = string.Empty;
    private string? _settingsListenMonitorOutputDeviceStableIdDraft;
    private bool _settingsPushToTalkEnabledDraft;
    private bool _settingsSeekControlsExpanded;
    private bool _settingsMasterVolumeControlsExpanded;
    private bool _settingsMicVolumeControlsExpanded;
    private bool _settingsForegroundVolumeControlsExpanded;
    private bool _settingsMicrophoneHoldControlsExpanded;
    private bool _settingsMidiVolumeControlsExpanded;
    private MidiVolumeMappingDraftViewModel? _selectedMidiVolumeControl;

    internal SettingsEditorViewModel(
        HotkeyService hotkeys,
        LocalizationService localization,
        Func<IReadOnlyList<CycleDevice>> getOutputDevices,
        HotkeyViewModel outputHotkey,
        HotkeyViewModel outputReverseHotkey,
        HotkeyViewModel inputHotkey,
        HotkeyViewModel inputReverseHotkey,
        SettingsEditorCallbacks callbacks)
    {
        _hotkeys = hotkeys;
        _localization = localization;
        _getOutputDevices = getOutputDevices;
        _outputHotkey = outputHotkey;
        _outputReverseHotkey = outputReverseHotkey;
        _inputHotkey = inputHotkey;
        _inputReverseHotkey = inputReverseHotkey;
        _callbacks = callbacks;

        SettingsToggleAppVisibilityHotkeyDraftCapture = new HotkeyViewModel();
        _addMidiVolumeControlCommand = new RelayCommand(AddMidiVolumeControl, () => CanAddMidiVolumeControl);
        AddMidiVolumeControlCommand = _addMidiVolumeControlCommand;
        _settingsMidiVolumeControlsDraft.CollectionChanged += (_, _) =>
        {
            _addMidiVolumeControlCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanExportAllMidi));
        };
        DetectMidiPortsCommand = new RelayCommand(DetectMidiPorts);
        SettingsShowAudioStatusHotkeyDraftCapture = new HotkeyViewModel();
        SettingsQuickDevicePickerHotkeyDraftCapture = new HotkeyViewModel();
        SettingsVolumeMixerHotkeyDraftCapture = new HotkeyViewModel();
        SettingsShowCurrentTrackHotkeyDraftCapture = new HotkeyViewModel();
        SettingsCyclePlayerHotkeyDraftCapture = new HotkeyViewModel();
        SettingsCycleSeekStepHotkeyDraftCapture = new HotkeyViewModel();
        SettingsPlayPauseHotkeyDraftCapture = new HotkeyViewModel();
        SettingsNextTrackHotkeyDraftCapture = new HotkeyViewModel();
        SettingsPreviousTrackHotkeyDraftCapture = new HotkeyViewModel();
        SettingsSeekForwardHotkeyDraftCapture = new HotkeyViewModel();
        SettingsSeekBackwardHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMuteMicHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMuteSoundHotkeyDraftCapture = new HotkeyViewModel();
        SettingsDeafenHotkeyDraftCapture = new HotkeyViewModel();
        SettingsListenToInputHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMasterVolumeUpHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMasterVolumeDownHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMicVolumeUpHotkeyDraftCapture = new HotkeyViewModel();
        SettingsMicVolumeDownHotkeyDraftCapture = new HotkeyViewModel();
        SettingsHoldToMuteHotkeyDraftCapture = new HotkeyViewModel { RequiresHeldInput = true };
        SettingsPushToTalkHotkeyDraftCapture = new HotkeyViewModel { RequiresHeldInput = true };
        SettingsForegroundMuteHotkeyDraftCapture = new HotkeyViewModel();
        SettingsForegroundVolumeDownHotkeyDraftCapture = new HotkeyViewModel();
        SettingsForegroundVolumeUpHotkeyDraftCapture = new HotkeyViewModel();

        _outputHotkey.BaseHoverText = "Switches to the next output device in your output cycle. Example: Ctrl + Alt + O. Press Delete to clear.";
        _outputReverseHotkey.BaseHoverText = "Switches to the previous output device in your output cycle (reverse direction). Example: Ctrl + Alt + Shift + O. Press Delete to clear.";
        _inputHotkey.BaseHoverText = "Switches to the next input device in your input cycle. Example: Ctrl + Alt + I. Press Delete to clear.";
        _inputReverseHotkey.BaseHoverText = "Switches to the previous input device in your input cycle (reverse direction). Example: Ctrl + Alt + Shift + I. Press Delete to clear.";
        SettingsToggleAppVisibilityHotkeyDraftCapture.BaseHoverText = "Shows AudioPilot when hidden and hides it to the system tray when visible. Example: Ctrl + Alt + H. Press Delete to clear.";
        SettingsShowAudioStatusHotkeyDraftCapture.BaseHoverText = "Shows the current output and microphone devices, volumes, and mute states without changing them. Requires overlays to be enabled. Example: Ctrl + Alt + A. Press Delete to clear.";
        SettingsQuickDevicePickerHotkeyDraftCapture.BaseHoverText = "Opens a keyboard-friendly picker using your saved switch orders or all available output and input devices. Example: Ctrl + Alt + K. Press Delete to clear.";
        SettingsVolumeMixerHotkeyDraftCapture.BaseHoverText = "Opens the volume mixer for output and input devices and apps. Press the shortcut again or Escape to close. Example: Ctrl + Alt + V. Press Delete to clear.";
        SettingsCyclePlayerHotkeyDraftCapture.BaseHoverText = "Cycle media player";
        SettingsCycleSeekStepHotkeyDraftCapture.BaseHoverText = "Each press selects the next step without moving playback.";
        SettingsShowCurrentTrackHotkeyDraftCapture.BaseHoverText = "Shows the current track without sending a media command. Requires overlays to be enabled. Example: Ctrl + Alt + T. Press Delete to clear.";
        SettingsPlayPauseHotkeyDraftCapture.BaseHoverText = "Sends Play/Pause to the active media app. Example: Alt + Middle Click. Press Delete to clear.";
        SettingsNextTrackHotkeyDraftCapture.BaseHoverText = "Skips to the next track/video item. Example: Alt + Mouse 5. Press Delete to clear.";
        SettingsPreviousTrackHotkeyDraftCapture.BaseHoverText = "Returns to the previous track/video item. Example: Alt + Mouse 4. Press Delete to clear.";
        SettingsSeekForwardHotkeyDraftCapture.BaseHoverText = "Seeks forward by the configured step when the player supports seeking. Example: Ctrl + Alt + Shift + Right. Press Delete to clear.";
        SettingsSeekBackwardHotkeyDraftCapture.BaseHoverText = "Seeks backward by the configured step when the player supports seeking. Example: Ctrl + Alt + Shift + Left. Press Delete to clear.";
        SettingsMuteMicHotkeyDraftCapture.BaseHoverText = "Toggles microphone mute. Example: Ctrl + Alt + M. Press Delete to clear.";
        SettingsMuteSoundHotkeyDraftCapture.BaseHoverText = "Toggles output sound mute. Example: Ctrl + Alt + S. Press Delete to clear.";
        SettingsDeafenHotkeyDraftCapture.BaseHoverText = "Toggles deafen (mute both input and output). Example: Ctrl + Alt + D. Press Delete to clear.";
        SettingsListenToInputHotkeyDraftCapture.BaseHoverText = "Plays input audio through the selected monitor output. Example: Ctrl + Alt + L. Press Delete to clear.";
        SettingsMasterVolumeUpHotkeyDraftCapture.BaseHoverText = "Increases output volume. Example: Alt + Wheel Up. Press Delete to clear.";
        SettingsMasterVolumeDownHotkeyDraftCapture.BaseHoverText = "Decreases output volume. Example: Alt + Wheel Down. Press Delete to clear.";
        SettingsMicVolumeUpHotkeyDraftCapture.BaseHoverText = "Increases input volume. Example: Alt + Shift + Wheel Up. Press Delete to clear.";
        SettingsMicVolumeDownHotkeyDraftCapture.BaseHoverText = "Decreases input volume. Example: Alt + Shift + Wheel Down. Press Delete to clear.";
        SettingsHoldToMuteHotkeyDraftCapture.BaseHoverText = "Mutes the default microphones while held; releasing restores their previous mute states. Example: Ctrl + Mouse 5. Press Delete to clear.";
        SettingsPushToTalkHotkeyDraftCapture.BaseHoverText = "Unmutes the default microphones while held; releasing mutes them again. Requires Enable push-to-talk. Example: Ctrl + Mouse 4. Press Delete to clear.";
        SettingsForegroundMuteHotkeyDraftCapture.BaseHoverText = "Foreground app mute. Example: Alt + M. Press Delete to clear.";
        SettingsForegroundVolumeDownHotkeyDraftCapture.BaseHoverText = "Foreground app volume down. Example: Alt + Page Down. Press Delete to clear.";
        SettingsForegroundVolumeUpHotkeyDraftCapture.BaseHoverText = "Foreground app volume up. Example: Alt + Page Up. Press Delete to clear.";

        WireHotkeyDraft(_outputHotkey, nameof(AppViewModel.Hotkey));
        WireHotkeyDraft(_outputReverseHotkey, nameof(AppViewModel.OutputReverseHotkey));
        WireHotkeyDraft(_inputHotkey, nameof(AppViewModel.InputHotkey));
        WireHotkeyDraft(_inputReverseHotkey, nameof(AppViewModel.InputReverseHotkey));

        WireHotkeyDraft(SettingsToggleAppVisibilityHotkeyDraftCapture, nameof(SettingsToggleAppVisibilityHotkeyDraft));
        WireHotkeyDraft(SettingsShowAudioStatusHotkeyDraftCapture, nameof(SettingsShowAudioStatusHotkeyDraft));
        WireHotkeyDraft(SettingsQuickDevicePickerHotkeyDraftCapture, nameof(SettingsQuickDevicePickerHotkeyDraft));
        WireHotkeyDraft(SettingsVolumeMixerHotkeyDraftCapture, nameof(SettingsVolumeMixerHotkeyDraft));
        WireHotkeyDraft(SettingsShowCurrentTrackHotkeyDraftCapture, nameof(SettingsShowCurrentTrackHotkeyDraft));
        WireHotkeyDraft(SettingsCyclePlayerHotkeyDraftCapture, nameof(SettingsCyclePlayerHotkeyDraft));
        WireHotkeyDraft(SettingsCycleSeekStepHotkeyDraftCapture, nameof(SettingsCycleSeekStepHotkeyDraft));
        WireHotkeyDraft(SettingsPlayPauseHotkeyDraftCapture, nameof(SettingsPlayPauseHotkeyDraft));
        WireHotkeyDraft(SettingsNextTrackHotkeyDraftCapture, nameof(SettingsNextTrackHotkeyDraft));
        WireHotkeyDraft(SettingsPreviousTrackHotkeyDraftCapture, nameof(SettingsPreviousTrackHotkeyDraft));
        WireHotkeyDraft(SettingsSeekForwardHotkeyDraftCapture, nameof(SettingsSeekForwardHotkeyDraft));
        WireHotkeyDraft(SettingsSeekBackwardHotkeyDraftCapture, nameof(SettingsSeekBackwardHotkeyDraft));
        WireHotkeyDraft(SettingsMuteMicHotkeyDraftCapture, nameof(SettingsMuteMicHotkeyDraft));
        WireHotkeyDraft(SettingsMuteSoundHotkeyDraftCapture, nameof(SettingsMuteSoundHotkeyDraft));
        WireHotkeyDraft(SettingsDeafenHotkeyDraftCapture, nameof(SettingsDeafenHotkeyDraft));
        WireHotkeyDraft(SettingsListenToInputHotkeyDraftCapture, nameof(SettingsListenToInputHotkeyDraft));
        WireHotkeyDraft(SettingsMasterVolumeUpHotkeyDraftCapture, nameof(SettingsMasterVolumeUpHotkeyDraft));
        WireHotkeyDraft(SettingsMasterVolumeDownHotkeyDraftCapture, nameof(SettingsMasterVolumeDownHotkeyDraft));
        WireHotkeyDraft(SettingsMicVolumeUpHotkeyDraftCapture, nameof(SettingsMicVolumeUpHotkeyDraft));
        WireHotkeyDraft(SettingsMicVolumeDownHotkeyDraftCapture, nameof(SettingsMicVolumeDownHotkeyDraft));
        WireHotkeyDraft(SettingsHoldToMuteHotkeyDraftCapture, nameof(SettingsHoldToMuteHotkeyDraft));
        WireHotkeyDraft(SettingsPushToTalkHotkeyDraftCapture, nameof(SettingsPushToTalkHotkeyDraft));
        WireHotkeyDraft(SettingsForegroundMuteHotkeyDraftCapture, nameof(SettingsForegroundMuteHotkeyDraft));
        WireHotkeyDraft(SettingsForegroundVolumeDownHotkeyDraftCapture, nameof(SettingsForegroundVolumeDownHotkeyDraft));
        WireHotkeyDraft(SettingsForegroundVolumeUpHotkeyDraftCapture, nameof(SettingsForegroundVolumeUpHotkeyDraft));

        SettingsToggleAppVisibilityHotkeyDraft = AppConstants.Hotkeys.DefaultToggleAppVisibility;
        RefreshConflictIndicators();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        NotifySectionSummary(propertyName);
    }

    public ObservableCollection<CycleDevice> SettingsListenMonitorOutputDevices { get; } = [];

    public HotkeyViewModel SettingsToggleAppVisibilityHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsShowAudioStatusHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsQuickDevicePickerHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsVolumeMixerHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsShowCurrentTrackHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsCyclePlayerHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsCycleSeekStepHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsPlayPauseHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsNextTrackHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsPreviousTrackHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsSeekForwardHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsSeekBackwardHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMuteMicHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMuteSoundHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsDeafenHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsListenToInputHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMasterVolumeUpHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMasterVolumeDownHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMicVolumeUpHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsMicVolumeDownHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsForegroundVolumeUpHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsForegroundVolumeDownHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsForegroundMuteHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsPushToTalkHotkeyDraftCapture { get; }
    public HotkeyViewModel SettingsHoldToMuteHotkeyDraftCapture { get; }

    public IEnumerable<AppTheme> AvailableThemes => _availableThemes;
    public IEnumerable<LogLevel> AvailableLogLevels => _availableLogLevels;
    public IEnumerable<OverlayPosition> AvailableOverlayPositions => _availableOverlayPositions;
    public IEnumerable<DeviceReferenceFileMode> AvailableDeviceReferenceFileModes => _availableDeviceReferenceFileModes;
    public IEnumerable<StartupTrayBehavior> AvailableStartupTrayBehaviors => _availableStartupTrayBehaviors;
    public IEnumerable<CloseButtonBehavior> AvailableCloseButtonBehaviors => _availableCloseButtonBehaviors;
    public IEnumerable<MinimizeButtonBehavior> AvailableMinimizeButtonBehaviors => _availableMinimizeButtonBehaviors;
    public IEnumerable<TrayLeftClickAction> AvailableTrayLeftClickActions => _availableTrayLeftClickActions;
    public IEnumerable<OverlayMonitorMode> AvailableOverlayMonitorModes => _availableOverlayMonitorModes;
    public IEnumerable<MidiVolumeTargetKind> AvailableMidiVolumeTargets => _availableMidiVolumeTargets;
    public IEnumerable<MidiVolumeControlMode> AvailableMidiVolumeModes => _availableMidiVolumeModes;
    public ObservableCollection<MidiVolumeMappingDraftViewModel> SettingsMidiVolumeControlsDraft => _settingsMidiVolumeControlsDraft;
    public System.Windows.Input.ICommand AddMidiVolumeControlCommand { get; }
    public System.Windows.Input.ICommand DetectMidiPortsCommand { get; }
    public string DetectedMidiPortsSummary => _detectedMidiPortsSummary;
    public bool HasDetectedMidiPortsSummary => !string.IsNullOrEmpty(_detectedMidiPortsSummary);

    internal long LanguageEditRevision => Volatile.Read(ref _languageEditRevision);

    public string SettingsLanguageDraft
    {
        get => _settingsLanguageDraft;
        set
        {
            string normalized = LocalizationService.NormalizeLanguage(value);
            if (_settingsLanguageDraft == normalized && _localization.Language == normalized) return;
            _settingsLanguageDraft = normalized;
            Interlocked.Increment(ref _languageEditRevision);
            _localization.SetLanguage(normalized);
            _callbacks.OnLanguageChanged();
            NotifyErrorLanguageChanged();
            foreach (MidiVolumeMappingDraftViewModel draft in _settingsMidiVolumeControlsDraft)
            {
                draft.RefreshLocalizedText();
            }
            RefreshDetectedMidiPortsSummary();
            OnPropertyChanged(nameof(SettingsLanguageDraft));
        }
    }

    internal void LoadLanguage(string? language)
    {
        string normalized = LocalizationService.NormalizeLanguage(language);
        if (_settingsLanguageDraft == normalized && _localization.Language == normalized) return;
        _settingsLanguageDraft = normalized;
        _localization.SetLanguage(_settingsLanguageDraft);
        _callbacks.OnLanguageChanged();
        NotifyErrorLanguageChanged();
        foreach (MidiVolumeMappingDraftViewModel draft in _settingsMidiVolumeControlsDraft)
        {
            draft.RefreshLocalizedText();
        }
        RefreshDetectedMidiPortsSummary();
        OnPropertyChanged(nameof(SettingsLanguageDraft));
    }

    public bool SettingsRunAtStartupDraft
    {
        get => _settingsRunAtStartupDraft;
        set { if (_settingsRunAtStartupDraft == value) return; _settingsRunAtStartupDraft = value; OnPropertyChanged(nameof(SettingsRunAtStartupDraft)); }
    }

    public bool SettingsCheckForUpdatesDraft
    {
        get => _settingsCheckForUpdatesDraft;
        set { if (_settingsCheckForUpdatesDraft == value) return; _settingsCheckForUpdatesDraft = value; OnPropertyChanged(nameof(SettingsCheckForUpdatesDraft)); }
    }

    public bool SettingsUseScheduledStartupDraft
    {
        get => _settingsUseScheduledStartupDraft;
        set { if (_settingsUseScheduledStartupDraft == value) return; _settingsUseScheduledStartupDraft = value; OnPropertyChanged(nameof(SettingsUseScheduledStartupDraft)); }
    }

    public StartupTrayBehavior SettingsStartInTrayDraft
    {
        get => _settingsStartInTrayDraft;
        set { if (_settingsStartInTrayDraft == value) return; _settingsStartInTrayDraft = value; OnPropertyChanged(nameof(SettingsStartInTrayDraft)); }
    }

    public CloseButtonBehavior SettingsCloseButtonBehaviorDraft
    {
        get => _settingsCloseButtonBehaviorDraft;
        set { if (_settingsCloseButtonBehaviorDraft == value) return; _settingsCloseButtonBehaviorDraft = value; OnPropertyChanged(nameof(SettingsCloseButtonBehaviorDraft)); }
    }

    public MinimizeButtonBehavior SettingsMinimizeButtonBehaviorDraft
    {
        get => _settingsMinimizeButtonBehaviorDraft;
        set { if (_settingsMinimizeButtonBehaviorDraft == value) return; _settingsMinimizeButtonBehaviorDraft = value; OnPropertyChanged(nameof(SettingsMinimizeButtonBehaviorDraft)); }
    }

    public TrayLeftClickAction SettingsTrayLeftClickActionDraft
    {
        get => _settingsTrayLeftClickActionDraft;
        set { if (_settingsTrayLeftClickActionDraft == value) return; _settingsTrayLeftClickActionDraft = value; OnPropertyChanged(nameof(SettingsTrayLeftClickActionDraft)); }
    }

    public TrayLeftClickAction SettingsTrayDoubleClickActionDraft
    {
        get => _settingsTrayDoubleClickActionDraft;
        set { if (_settingsTrayDoubleClickActionDraft == value) return; _settingsTrayDoubleClickActionDraft = value; OnPropertyChanged(nameof(SettingsTrayDoubleClickActionDraft)); }
    }

    public TrayLeftClickAction SettingsTrayMiddleClickActionDraft
    {
        get => _settingsTrayMiddleClickActionDraft;
        set { if (_settingsTrayMiddleClickActionDraft == value) return; _settingsTrayMiddleClickActionDraft = value; OnPropertyChanged(nameof(SettingsTrayMiddleClickActionDraft)); }
    }

    public bool SettingsOverlayHotplugEnabledDraft
    {
        get => _settingsOverlayHotplugEnabledDraft;
        set { if (_settingsOverlayHotplugEnabledDraft == value) return; _settingsOverlayHotplugEnabledDraft = value; OnPropertyChanged(nameof(SettingsOverlayHotplugEnabledDraft)); }
    }

    public OverlayMonitorMode SettingsOverlayMonitorModeDraft
    {
        get => _settingsOverlayMonitorModeDraft;
        set { if (_settingsOverlayMonitorModeDraft == value) return; _settingsOverlayMonitorModeDraft = value; OnPropertyChanged(nameof(SettingsOverlayMonitorModeDraft)); }
    }

    public bool SettingsAutoSaveEnabledDraft
    {
        get => _settingsAutoSaveEnabledDraft;
        set { if (_settingsAutoSaveEnabledDraft == value) return; _settingsAutoSaveEnabledDraft = value; OnPropertyChanged(nameof(SettingsAutoSaveEnabledDraft)); }
    }

    public bool SettingsPlayAppSoundsDraft
    {
        get => _settingsPlayAppSoundsDraft;
        set { if (_settingsPlayAppSoundsDraft == value) return; _settingsPlayAppSoundsDraft = value; OnPropertyChanged(nameof(SettingsPlayAppSoundsDraft)); }
    }

    public AppTheme SettingsThemeDraft
    {
        get => _settingsThemeDraft;
        set { if (_settingsThemeDraft == value) return; _settingsThemeDraft = value; OnPropertyChanged(nameof(SettingsThemeDraft)); }
    }

    public bool SettingsPreserveAudioLevelsDraft
    {
        get => _settingsPreserveAudioLevelsDraft;
        set { if (_settingsPreserveAudioLevelsDraft == value) return; _settingsPreserveAudioLevelsDraft = value; OnPropertyChanged(nameof(SettingsPreserveAudioLevelsDraft)); }
    }

    public bool SettingsKeepMuteStateWhenSwitchingDraft
    {
        get => _settingsKeepMuteStateWhenSwitchingDraft;
        set { if (_settingsKeepMuteStateWhenSwitchingDraft == value) return; _settingsKeepMuteStateWhenSwitchingDraft = value; OnPropertyChanged(nameof(SettingsKeepMuteStateWhenSwitchingDraft)); }
    }

    public bool SettingsAutoScrollToMixerOnRestoreDraft
    {
        get => _settingsAutoScrollToMixerOnRestoreDraft;
        set { if (_settingsAutoScrollToMixerOnRestoreDraft == value) return; _settingsAutoScrollToMixerOnRestoreDraft = value; OnPropertyChanged(nameof(SettingsAutoScrollToMixerOnRestoreDraft)); }
    }

    public bool SettingsSuppressDeviceStartupWarningsDraft
    {
        get => _settingsSuppressDeviceStartupWarningsDraft;
        set { if (_settingsSuppressDeviceStartupWarningsDraft == value) return; _settingsSuppressDeviceStartupWarningsDraft = value; OnPropertyChanged(nameof(SettingsSuppressDeviceStartupWarningsDraft)); }
    }

    public bool SettingsOverlayEnabledDraft
    {
        get => _settingsOverlayEnabledDraft;
        set
        {
            if (_settingsOverlayEnabledDraft == value) return;
            _settingsOverlayEnabledDraft = value;
            RefreshFieldValidation();
            OnPropertyChanged(nameof(SettingsOverlayEnabledDraft));
        }
    }

    public LogLevel SettingsLogLevelDraft
    {
        get => _settingsLogLevelDraft;
        set { if (_settingsLogLevelDraft == value) return; _settingsLogLevelDraft = value; OnPropertyChanged(nameof(SettingsLogLevelDraft)); }
    }

    public bool SettingsRedactLogContentDraft
    {
        get => _settingsRedactLogContentDraft;
        set { if (_settingsRedactLogContentDraft == value) return; _settingsRedactLogContentDraft = value; OnPropertyChanged(nameof(SettingsRedactLogContentDraft)); }
    }

    public bool SettingsBluetoothReconnectEnabledDraft
    {
        get => _settingsBluetoothReconnectEnabledDraft;
        set { if (_settingsBluetoothReconnectEnabledDraft == value) return; _settingsBluetoothReconnectEnabledDraft = value; OnPropertyChanged(nameof(SettingsBluetoothReconnectEnabledDraft)); }
    }

    public DeviceReferenceFileMode SettingsDeviceReferenceFileModeDraft
    {
        get => _settingsDeviceReferenceFileModeDraft;
        set { if (_settingsDeviceReferenceFileModeDraft == value) return; _settingsDeviceReferenceFileModeDraft = value; OnPropertyChanged(nameof(SettingsDeviceReferenceFileModeDraft)); }
    }

    public bool SettingsPushToTalkEnabledDraft
    {
        get => _settingsPushToTalkEnabledDraft;
        set
        {
            if (_settingsPushToTalkEnabledDraft == value) return;
            _settingsPushToTalkEnabledDraft = value;
            RefreshConflictIndicators();
            OnPropertyChanged(nameof(SettingsPushToTalkEnabledDraft));
        }
    }

    public string SettingsPlayPauseHotkeyDraft
    {
        get => SettingsPlayPauseHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsPlayPauseHotkeyDraftCapture, value, nameof(SettingsPlayPauseHotkeyDraft));
    }

    public string SettingsShowCurrentTrackHotkeyDraft
    {
        get => SettingsShowCurrentTrackHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsShowCurrentTrackHotkeyDraftCapture, value, nameof(SettingsShowCurrentTrackHotkeyDraft));
    }

    public string SettingsCyclePlayerHotkeyDraft
    {
        get => SettingsCyclePlayerHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsCyclePlayerHotkeyDraftCapture, value, nameof(SettingsCyclePlayerHotkeyDraft));
    }

    public string SettingsCycleSeekStepHotkeyDraft
    {
        get => SettingsCycleSeekStepHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsCycleSeekStepHotkeyDraftCapture, value, nameof(SettingsCycleSeekStepHotkeyDraft));
    }

    public string SettingsToggleAppVisibilityHotkeyDraft
    {
        get => SettingsToggleAppVisibilityHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsToggleAppVisibilityHotkeyDraftCapture, value, nameof(SettingsToggleAppVisibilityHotkeyDraft));
    }

    public string SettingsShowAudioStatusHotkeyDraft
    {
        get => SettingsShowAudioStatusHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsShowAudioStatusHotkeyDraftCapture, value, nameof(SettingsShowAudioStatusHotkeyDraft));
    }

    public string SettingsQuickDevicePickerHotkeyDraft
    {
        get => SettingsQuickDevicePickerHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsQuickDevicePickerHotkeyDraftCapture, value, nameof(SettingsQuickDevicePickerHotkeyDraft));
    }

    public string SettingsVolumeMixerHotkeyDraft
    {
        get => SettingsVolumeMixerHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsVolumeMixerHotkeyDraftCapture, value, nameof(SettingsVolumeMixerHotkeyDraft));
    }

    public string SettingsNextTrackHotkeyDraft
    {
        get => SettingsNextTrackHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsNextTrackHotkeyDraftCapture, value, nameof(SettingsNextTrackHotkeyDraft));
    }

    public string SettingsPreviousTrackHotkeyDraft
    {
        get => SettingsPreviousTrackHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsPreviousTrackHotkeyDraftCapture, value, nameof(SettingsPreviousTrackHotkeyDraft));
    }

    public string SettingsSeekForwardHotkeyDraft
    {
        get => SettingsSeekForwardHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsSeekForwardHotkeyDraftCapture, value, nameof(SettingsSeekForwardHotkeyDraft));
    }

    public string SettingsSeekBackwardHotkeyDraft
    {
        get => SettingsSeekBackwardHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsSeekBackwardHotkeyDraftCapture, value, nameof(SettingsSeekBackwardHotkeyDraft));
    }

    public string SettingsMuteMicHotkeyDraft
    {
        get => SettingsMuteMicHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMuteMicHotkeyDraftCapture, value, nameof(SettingsMuteMicHotkeyDraft));
    }

    public string SettingsMuteSoundHotkeyDraft
    {
        get => SettingsMuteSoundHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMuteSoundHotkeyDraftCapture, value, nameof(SettingsMuteSoundHotkeyDraft));
    }

    public string SettingsDeafenHotkeyDraft
    {
        get => SettingsDeafenHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsDeafenHotkeyDraftCapture, value, nameof(SettingsDeafenHotkeyDraft));
    }

    public string SettingsListenToInputHotkeyDraft
    {
        get => SettingsListenToInputHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsListenToInputHotkeyDraftCapture, value, nameof(SettingsListenToInputHotkeyDraft));
    }

    public string SettingsMasterVolumeUpHotkeyDraft
    {
        get => SettingsMasterVolumeUpHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMasterVolumeUpHotkeyDraftCapture, value, nameof(SettingsMasterVolumeUpHotkeyDraft));
    }

    public string SettingsMasterVolumeDownHotkeyDraft
    {
        get => SettingsMasterVolumeDownHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMasterVolumeDownHotkeyDraftCapture, value, nameof(SettingsMasterVolumeDownHotkeyDraft));
    }

    public string SettingsMicVolumeUpHotkeyDraft
    {
        get => SettingsMicVolumeUpHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMicVolumeUpHotkeyDraftCapture, value, nameof(SettingsMicVolumeUpHotkeyDraft));
    }

    public string SettingsForegroundVolumeUpHotkeyDraft
    {
        get => SettingsForegroundVolumeUpHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsForegroundVolumeUpHotkeyDraftCapture, value, nameof(SettingsForegroundVolumeUpHotkeyDraft));
    }

    public string SettingsForegroundVolumeDownHotkeyDraft
    {
        get => SettingsForegroundVolumeDownHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsForegroundVolumeDownHotkeyDraftCapture, value, nameof(SettingsForegroundVolumeDownHotkeyDraft));
    }

    public string SettingsForegroundMuteHotkeyDraft
    {
        get => SettingsForegroundMuteHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsForegroundMuteHotkeyDraftCapture, value, nameof(SettingsForegroundMuteHotkeyDraft));
    }

    public string SettingsPushToTalkHotkeyDraft
    {
        get => SettingsPushToTalkHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsPushToTalkHotkeyDraftCapture, value, nameof(SettingsPushToTalkHotkeyDraft));
    }

    public string SettingsHoldToMuteHotkeyDraft
    {
        get => SettingsHoldToMuteHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsHoldToMuteHotkeyDraftCapture, value, nameof(SettingsHoldToMuteHotkeyDraft));
    }

    public string SettingsMicVolumeDownHotkeyDraft
    {
        get => SettingsMicVolumeDownHotkeyDraftCapture.ToHotkeyString();
        set => SetHotkeyDraft(SettingsMicVolumeDownHotkeyDraftCapture, value, nameof(SettingsMicVolumeDownHotkeyDraft));
    }

    public bool SettingsAppShortcutsExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsAppShortcutsExpanded)); }
    }

    public bool SettingsMediaShortcutsExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsMediaShortcutsExpanded)); }
    }

    public bool SettingsMuteShortcutsExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsMuteShortcutsExpanded)); }
    }

    public bool SettingsSeekControlsExpanded
    {
        get => _settingsSeekControlsExpanded;
        set { if (_settingsSeekControlsExpanded == value) return; _settingsSeekControlsExpanded = value; OnPropertyChanged(nameof(SettingsSeekControlsExpanded)); }
    }

    public bool SettingsMasterVolumeControlsExpanded
    {
        get => _settingsMasterVolumeControlsExpanded;
        set { if (_settingsMasterVolumeControlsExpanded == value) return; _settingsMasterVolumeControlsExpanded = value; OnPropertyChanged(nameof(SettingsMasterVolumeControlsExpanded)); }
    }

    public bool SettingsMicVolumeControlsExpanded
    {
        get => _settingsMicVolumeControlsExpanded;
        set { if (_settingsMicVolumeControlsExpanded == value) return; _settingsMicVolumeControlsExpanded = value; OnPropertyChanged(nameof(SettingsMicVolumeControlsExpanded)); }
    }

    public bool SettingsForegroundVolumeControlsExpanded
    {
        get => _settingsForegroundVolumeControlsExpanded;
        set { if (_settingsForegroundVolumeControlsExpanded == value) return; _settingsForegroundVolumeControlsExpanded = value; OnPropertyChanged(nameof(SettingsForegroundVolumeControlsExpanded)); }
    }

    public bool SettingsMicrophoneHoldControlsExpanded
    {
        get => _settingsMicrophoneHoldControlsExpanded;
        set { if (_settingsMicrophoneHoldControlsExpanded == value) return; _settingsMicrophoneHoldControlsExpanded = value; OnPropertyChanged(nameof(SettingsMicrophoneHoldControlsExpanded)); }
    }

    public MidiVolumeMappingDraftViewModel? SelectedMidiVolumeControl
    {
        get => _selectedMidiVolumeControl;
        set
        {
            if (ReferenceEquals(value, _selectedMidiVolumeControl)) return;
            if (value != null && !_settingsMidiVolumeControlsDraft.Contains(value)) return;
            CancelMidiVolumeLearn();
            _selectedMidiVolumeControl?.NormalizeControl();
            _selectedMidiVolumeControl = value;
            OnPropertyChanged(nameof(SelectedMidiVolumeControl));
        }
    }

    public bool SettingsMidiVolumeControlsExpanded
    {
        get => _settingsMidiVolumeControlsExpanded;
        set
        {
            if (_settingsMidiVolumeControlsExpanded == value) return;
            _settingsMidiVolumeControlsExpanded = value;
            if (!value)
            {
                CancelMidiVolumeLearn();
            }

            OnPropertyChanged(nameof(SettingsMidiVolumeControlsExpanded));
        }
    }

    public bool SettingsMidiPortFilterExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsMidiPortFilterExpanded)); }
    }

    internal bool IsMidiVolumeLearning => _learningMidiVolumeDraft != null;

    public bool CanExportAllMidi => _settingsMidiVolumeControlsDraft.Count > 0 &&
        _settingsMidiVolumeControlsDraft.All(static draft => draft.CanExport);

    internal bool CanAddMidiVolumeControl => _settingsMidiVolumeControlsDraft.Count < AppConstants.Limits.MaxMidiVolumeControls;

    internal void ImportMidiDrafts(IReadOnlyList<MidiVolumeMapping> mappings)
    {
        if (mappings.Count == 0 || mappings.Count > AppConstants.Limits.MaxMidiVolumeControls - _settingsMidiVolumeControlsDraft.Count)
            throw new System.IO.InvalidDataException();
        int firstImported = _settingsMidiVolumeControlsDraft.Count;
        foreach (var model in mappings)
        {
            model.Enabled = false;
            _settingsMidiVolumeControlsDraft.Add(CreateMidiVolumeDraft(model));
        }
        SelectedMidiVolumeControl = _settingsMidiVolumeControlsDraft[firstImported];
        SettingsMidiVolumeControlsExpanded = true;
        _callbacks.MarkDraftDirtyWithoutAutoSave?.Invoke();
        OnMidiVolumeControlsDraftChanged();
    }

    internal void AddMidiVolumeControl()
    {
        if (!CanAddMidiVolumeControl)
        {
            return;
        }

        var draft = CreateMidiVolumeDraft(new MidiVolumeMapping());
        _settingsMidiVolumeControlsDraft.Add(draft);
        RefreshMidiVolumeCounts();
        SelectedMidiVolumeControl = draft;
        SettingsMidiVolumeControlsExpanded = true;
        _callbacks.MarkDraftDirtyWithoutAutoSave?.Invoke();
        _callbacks.QueueSettingsFeedbackRefresh();
    }

    internal void CancelMidiVolumeLearn()
    {
        if (_learningMidiVolumeDraft == null && _midiVolumeLearnCaptureLease == null)
        {
            return;
        }

        _midiVolumeLearnEpoch++;
        HotkeyCaptureSession.Shared.MidiCaptureStarted -= OnExternalMidiCaptureStarted;
        _learningMidiVolumeDraft?.IsLearning = false;
        _learningMidiVolumeDraft = null;
        ReleaseMidiVolumeLearnCaptureLease();
        OnPropertyChanged(nameof(CanExportAllMidi));

        _hotkeys.EndMidiVolumeLearn();
    }

    private void OnExternalMidiCaptureStarted() => CancelMidiVolumeLearn();

    private void ReleaseMidiVolumeLearnCaptureLease()
    {
        IDisposable? lease = _midiVolumeLearnCaptureLease;
        _midiVolumeLearnCaptureLease = null;
        lease?.Dispose();
    }

    private MidiVolumeMappingDraftViewModel CreateMidiVolumeDraft(MidiVolumeMapping model) =>
        new(model, _localization, OnMidiVolumeControlsDraftChanged, ToggleMidiVolumeLearn, RemoveMidiVolumeControl, CancelMidiVolumeLearn)
        {
            Position = _settingsMidiVolumeControlsDraft.Count + 1,
        };

    private void ToggleMidiVolumeLearn(MidiVolumeMappingDraftViewModel row)
    {
        if (ReferenceEquals(_learningMidiVolumeDraft, row))
        {
            CancelMidiVolumeLearn();
            return;
        }

        CancelMidiVolumeLearn();
        _learningMidiVolumeDraft = row;
        row.IsLearning = true;
        OnPropertyChanged(nameof(CanExportAllMidi));
        HotkeyCaptureSession.Shared.MidiCaptureStarted += OnExternalMidiCaptureStarted;
        _midiVolumeLearnCaptureLease = HotkeyCaptureSession.Shared.Acquire();
        int epoch = ++_midiVolumeLearnEpoch;
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        _hotkeys.BeginMidiVolumeLearn(
            control =>
            {
                void ApplyLearned()
                {
                    if (epoch != _midiVolumeLearnEpoch || !ReferenceEquals(_learningMidiVolumeDraft, row))
                    {
                        return;
                    }

                    HotkeyCaptureSession.Shared.MidiCaptureStarted -= OnExternalMidiCaptureStarted;
                    row.IsLearning = false;
                    _learningMidiVolumeDraft = null;
                    ReleaseMidiVolumeLearnCaptureLease();
                    row.Control = MidiContinuousControlSyntax.Format(control);
                    OnPropertyChanged(nameof(CanExportAllMidi));
                }

                if (dispatcher == null || dispatcher.CheckAccess())
                {
                    ApplyLearned();
                }
                else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                {
                    _ = dispatcher.BeginInvoke(ApplyLearned);
                }
            },
            continuous: false,
            filterJitter: true,
            onUnsupportedMessage: () =>
            {
                void ApplyUnsupportedHint()
                {
                    if (epoch != _midiVolumeLearnEpoch || !ReferenceEquals(_learningMidiVolumeDraft, row))
                    {
                        return;
                    }

                    row.SetLearnStatusHint(MidiLearnStatusHint.NonContinuousInput);
                }

                if (dispatcher == null || dispatcher.CheckAccess())
                {
                    ApplyUnsupportedHint();
                }
                else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
                {
                    _ = dispatcher.BeginInvoke(ApplyUnsupportedHint);
                }
            });

        _ = SetInitialLearnHintAsync(row, epoch);
    }

    private Task<MidiPortScan> DiscoverMidiPortsAsync() =>
        _callbacks.EnumerateMidiPorts is { } simulate
            ? Task.FromResult(new MidiPortScan(simulate() ?? []))
            : WinMmMidiInputBackend.DiscoverAsync();

    private async Task SetInitialLearnHintAsync(MidiVolumeMappingDraftViewModel row, int epoch)
    {
        var scan = await DiscoverMidiPortsAsync();
        if (epoch == _midiVolumeLearnEpoch && ReferenceEquals(row, _learningMidiVolumeDraft) && !row.HasLearnHint)
            row.SetLearnStatusHint(scan.Error == null ? ResolveInitialLearnStatusHint(scan.Ports) : MidiLearnStatusHint.Unavailable);
    }

    private MidiLearnStatusHint ResolveInitialLearnStatusHint(IReadOnlyList<string> rawDetected)
    {
        List<string> detected = rawDetected == null
            ? []
            : [.. rawDetected.Where(static name => !string.IsNullOrWhiteSpace(name)).Select(static name => name.Trim())];

        if (detected.Count == 0)
        {
            return MidiLearnStatusHint.NoPortsDetected;
        }

        MidiSettings? savedMidi = _callbacks.GetCachedSettings()?.Midi;
        bool hasEligiblePort = detected.Any(port => MidiPortFilter.ShouldOpenPort(port, savedMidi?.IncludedPorts, savedMidi?.ExcludedPorts));
        if (!hasEligiblePort)
        {
            return MidiLearnStatusHint.AllPortsFiltered;
        }

        HotkeyRuntimeSnapshot snapshot = _hotkeys.CaptureRuntimeSnapshot();
        if (snapshot.MidiOpenPortCount is 0 && snapshot.MidiBusyPortCount > 0)
        {
            return MidiLearnStatusHint.PortsBusy;
        }

        return MidiLearnStatusHint.Default;
    }

    private void RemoveMidiVolumeControl(MidiVolumeMappingDraftViewModel row)
    {
        if (ReferenceEquals(_learningMidiVolumeDraft, row))
        {
            CancelMidiVolumeLearn();
        }

        int index = _settingsMidiVolumeControlsDraft.IndexOf(row);
        if (index < 0) return;
        bool selected = ReferenceEquals(SelectedMidiVolumeControl, row);
        _settingsMidiVolumeControlsDraft.RemoveAt(index);
        for (int i = index; i < _settingsMidiVolumeControlsDraft.Count; i++)
            _settingsMidiVolumeControlsDraft[i].Position = i + 1;
        if (selected)
        {
            SelectedMidiVolumeControl = _settingsMidiVolumeControlsDraft.Count == 0
                ? null : _settingsMidiVolumeControlsDraft[Math.Min(index, _settingsMidiVolumeControlsDraft.Count - 1)];
        }
        OnMidiVolumeControlsDraftChanged();
    }

    private void OnMidiVolumeControlsDraftChanged()
    {
        // A fader edit can only affect shortcut warnings when a MIDI shortcut is assigned.
        if (EnumerateAllHotkeyViewModels().Any(static slot => slot.MainInput.Kind == HotkeyMainInputKind.Midi)
            || _callbacks.GetRoutines().Any(static routine => routine?.Hotkey?.Contains(HotkeySyntax.MidiPrefix, StringComparison.OrdinalIgnoreCase) == true))
        {
            RefreshConflictIndicators();
        }
        else
        {
            RefreshMidiVolumeConflictErrors([]);
            OnPropertyChanged(nameof(CanExportAllMidi));
        }
        RefreshMidiVolumeCounts();
        OnPropertyChanged(nameof(SettingsMidiVolumeControlsDraft));
        _callbacks.QueueSettingsFeedbackRefresh();
    }

    internal List<MidiVolumeMapping> BuildMidiVolumeMappingModels() =>
        [.. _settingsMidiVolumeControlsDraft.Select(static draft => draft.ToModel())];

    private int _discoveryEpoch;
    private bool _midiDiscoveryFailed;

    public IReadOnlyList<string> DetectedMidiInputs { get; private set; } = [];
    public bool HasDetectedMidiInputs => DetectedMidiInputs.Count != 0;

    public string? SelectedMidiInput
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SelectedMidiInput));
            NotifyMidiFilterActions();
        }
    }

    // Adding an include narrows the list, even when every device currently passes.
    public bool CanIncludeMidiInput => CanAddMidiRule(_midiIncludedPorts);
    public bool CanIgnoreMidiInput => CanAddMidiRule(_midiExcludedPorts);

    private bool CanAddMidiRule(List<string> rules) =>
        SelectedMidiInput is { Length: > 0 and <= MidiPortFilter.MaxPatternLength } port &&
        !port.AsSpan().ContainsAny(',', '\r', '\n') && rules.Count < MidiPortFilter.MaxPatterns &&
        DetectedMidiInputs.Contains(port, StringComparer.Ordinal) &&
        !rules.Contains(port, StringComparer.OrdinalIgnoreCase) &&
        MidiPortFilter.ShouldOpenPort(port, null, _midiExcludedPorts);

    private void NotifyMidiFilterActions()
    {
        OnPropertyChanged(nameof(CanIncludeMidiInput));
        OnPropertyChanged(nameof(CanIgnoreMidiInput));
    }

    internal void AddMidiInputRule(bool ignore)
    {
        if (SelectedMidiInput is not { } port) return;
        if (ignore && CanIgnoreMidiInput)
            SettingsMidiExcludedPortsDraft = MidiPortFilter.FormatPatternList(_midiExcludedPorts.Append(port));
        else if (!ignore && CanIncludeMidiInput)
            SettingsMidiIncludedPortsDraft = MidiPortFilter.FormatPatternList(_midiIncludedPorts.Append(port));
    }

    internal void DetectMidiPorts() => _ = DetectMidiPortsAsync();

    private async Task DetectMidiPortsAsync()
    {
        int epoch = ++_discoveryEpoch;
        var outputs = _callbacks.EnumerateMidiPorts == null ? OutputDiscovery.ScanAsync() : null;
        var scan = await DiscoverMidiPortsAsync();
        var outputScan = outputs == null ? default : await outputs;
        if (epoch != _discoveryEpoch) return;
        ApplyDetectedMidiPorts(scan, outputScan);
    }

    internal void ApplyDetectedMidiPorts(MidiPortScan scan, MidiPortScan outputScan)
    {
        _lastOutputScan = outputScan;
        var previousPorts = _lastDetectedMidiPorts;
        bool failedPreviously = _midiDiscoveryFailed;
        _midiDiscoveryFailed = scan.Error != null;
        var raw = scan.Ports;
        _lastDetectedMidiPorts = [.. raw.Where(static name => !string.IsNullOrWhiteSpace(name)).Select(static name => name.Trim())];
        if (previousPorts == null || failedPreviously != _midiDiscoveryFailed ||
            !previousPorts.SequenceEqual(_lastDetectedMidiPorts))
        {
            string? previous = SelectedMidiInput;
            bool hadInputs = HasDetectedMidiInputs;
            DetectedMidiInputs = _midiDiscoveryFailed ? [] : _lastDetectedMidiPorts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            OnPropertyChanged(nameof(DetectedMidiInputs));
            OnPropertyChanged(nameof(HasDetectedMidiInputs));
            // Refresh must not silently redirect an Include or Ignore click to another port.
            SelectedMidiInput = hadInputs
                ? DetectedMidiInputs.FirstOrDefault(p => string.Equals(p, previous, StringComparison.OrdinalIgnoreCase))
                : HasDetectedMidiInputs ? DetectedMidiInputs[0] : null;
        }
        RefreshDetectedMidiPortsSummary();
    }

    private void RefreshDetectedMidiPortsSummary()
    {
        if (_lastDetectedMidiPorts == null)
        {
            return;
        }

        NotifyMidiFilterActions();
        string next;
        if (_midiDiscoveryFailed)
        {
            next = _localization["Ui_MidiDiscoveryUnavailable"];
        }
        else if (_lastDetectedMidiPorts.Count == 0)
        {
            next = _localization["Ui_MidiNoPortsDetected"];
        }
        else
        {
            string filteredTag = _localization["Ui_MidiPortFilteredTag"];
            string formattedPorts = string.Join(
                ", ",
                _lastDetectedMidiPorts.Select(port => MidiPortFilter.ShouldOpenPort(port, _midiIncludedPorts, _midiExcludedPorts)
                    ? port
                    : $"{port} ({filteredTag})"));
            next = _localization.Format(new LocalizedText("Ui_MidiDetectedPorts", formattedPorts));

            HotkeyRuntimeSnapshot snapshot = _hotkeys.CaptureRuntimeSnapshot();
            if (snapshot.MidiActive && snapshot.MidiBusyPortCount > 0)
            {
                next = $"{next} {_localization.Format(new LocalizedText("Ui_MidiDetectedPortsBusyNote", snapshot.MidiBusyPortCount))}";
            }
        }

        if (_lastOutputScan.Ports is { Count: > 0 } outputs)
            next += Environment.NewLine + _localization.Format(new LocalizedText("Ui_MidiOutputPorts", string.Join(", ", outputs)));
        if (_lastOutputScan.Error != null)
            next += Environment.NewLine + _localization["Ui_MidiOutputDiscoveryUnavailable"];

        if (string.Equals(_detectedMidiPortsSummary, next, StringComparison.Ordinal))
        {
            return;
        }

        _detectedMidiPortsSummary = next;
        OnPropertyChanged(nameof(DetectedMidiPortsSummary));
        OnPropertyChanged(nameof(HasDetectedMidiPortsSummary));
    }

    private static readonly Lazy<IReadOnlyList<ScheduleTimeZoneOption>> s_availableScheduleTimeZones =
        new(() =>
        [
            new ScheduleTimeZoneOption(string.Empty, ExplicitDisplayName: null),
            .. TimeZoneInfo.GetSystemTimeZones().Select(static tz => new ScheduleTimeZoneOption(tz.Id, tz.DisplayName)),
        ]);

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Exposed as an instance property for WPF XAML data binding.")]
    public IReadOnlyList<ScheduleTimeZoneOption> AvailableScheduleTimeZones => s_availableScheduleTimeZones.Value;

    internal static string NormalizeScheduleTimeZoneIdForUi(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        string candidate = TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out string? windowsId)
            ? windowsId
            : trimmed;

        if (TimeZoneInfo.TryFindSystemTimeZoneById(candidate, out TimeZoneInfo? resolved))
        {
            return resolved.Id;
        }

        return string.Empty;
    }

    public string SettingsDefaultScheduleTimeZoneIdDraft
    {
        get;
        set
        {
            string normalized = NormalizeScheduleTimeZoneIdForUi(value);
            if (string.Equals(field, normalized, StringComparison.Ordinal)) return;
            field = normalized;
            OnPropertyChanged(nameof(SettingsDefaultScheduleTimeZoneIdDraft));
        }
    } = string.Empty;

    internal IReadOnlyList<MidiIndicator> SettingsMidiIndicatorsDraft
    {
        get;
        set
        {
            if (field.SequenceEqual(value)) return;
            field = [.. value];
            OnPropertyChanged(nameof(SettingsMidiIndicatorsDraft));
            OnPropertyChanged(nameof(MidiIndicatorsCount));
        }
    } = [];

    public int MidiIndicatorsCount => SettingsMidiIndicatorsDraft.Count;

    public string SettingsMidiIncludedPortsDraft
    {
        get;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(field, normalized, StringComparison.Ordinal)) return;
            field = normalized;
            int previousCount = _midiIncludedPorts.Count;
            _midiIncludedPorts = MidiPortFilter.ParsePatternList(normalized);
            OnPropertyChanged(nameof(SettingsMidiIncludedPortsDraft));
            if (previousCount != _midiIncludedPorts.Count) OnPropertyChanged(nameof(MidiPortFilterSummary));
            RefreshDetectedMidiPortsSummary();
        }
    } = string.Empty;

    public string SettingsMidiExcludedPortsDraft
    {
        get;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(field, normalized, StringComparison.Ordinal)) return;
            field = normalized;
            int previousCount = _midiExcludedPorts.Count;
            _midiExcludedPorts = MidiPortFilter.ParsePatternList(normalized);
            OnPropertyChanged(nameof(SettingsMidiExcludedPortsDraft));
            if (previousCount != _midiExcludedPorts.Count) OnPropertyChanged(nameof(MidiPortFilterSummary));
            RefreshDetectedMidiPortsSummary();
        }
    } = string.Empty;

    public bool SettingsTrayClicksExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsTrayClicksExpanded)); }
    }

    private string _seekCycleDraft = MediaSeekStep.DefaultCycle;

    public string SettingsSeekCycleStepsDraft
    {
        get => _seekCycleDraft;
        set
        {
            if (_seekCycleDraft == value) return;
            _seekCycleDraft = value;
            OnPropertyChanged(nameof(SettingsSeekCycleStepsDraft));
        }
    }

    public string SettingsSeekStepSecondsDraft
    {
        get => _settingsSeekStepSecondsDraft;
        set
        {
            string normalized = value ?? string.Empty;
            if (string.Equals(_settingsSeekStepSecondsDraft, normalized, StringComparison.Ordinal)) return;
            _settingsSeekStepSecondsDraft = normalized;
            OnPropertyChanged(nameof(SettingsSeekStepSecondsDraft));
        }
    }

    public string SettingsMasterVolumeStepPercentDraft
    {
        get => _settingsMasterVolumeStepPercentDraft;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_settingsMasterVolumeStepPercentDraft, normalized, StringComparison.Ordinal)) return;
            _settingsMasterVolumeStepPercentDraft = normalized;
            OnPropertyChanged(nameof(SettingsMasterVolumeStepPercentDraft));
        }
    }

    public string SettingsMicVolumeStepPercentDraft
    {
        get => _settingsMicVolumeStepPercentDraft;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_settingsMicVolumeStepPercentDraft, normalized, StringComparison.Ordinal)) return;
            _settingsMicVolumeStepPercentDraft = normalized;
            OnPropertyChanged(nameof(SettingsMicVolumeStepPercentDraft));
        }
    }

    public string SettingsForegroundVolumeStepPercentDraft
    {
        get => _settingsForegroundVolumeStepPercentDraft;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_settingsForegroundVolumeStepPercentDraft, normalized, StringComparison.Ordinal)) return;
            _settingsForegroundVolumeStepPercentDraft = normalized;
            OnPropertyChanged(nameof(SettingsForegroundVolumeStepPercentDraft));
        }
    }

    public string SettingsListenMonitorOutputDeviceIdDraft
    {
        get => _settingsListenMonitorOutputDeviceIdDraft;
        set
        {
            string normalizedId = value?.Trim() ?? string.Empty;
            CycleDevice? option = string.IsNullOrWhiteSpace(normalizedId)
                ? null
                : SettingsListenMonitorOutputDevices.FirstOrDefault(device =>
                    string.Equals(device.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
            SetListenMonitorOutputDraft(normalizedId, option?.Name, option?.StableId);
        }
    }

    public bool SettingsOutputRoleMultimediaDraft
    {
        get => _settingsOutputRoleMultimediaDraft;
        set { if (_settingsOutputRoleMultimediaDraft == value) return; _settingsOutputRoleMultimediaDraft = value; OnPropertyChanged(nameof(SettingsOutputRoleMultimediaDraft)); }
    }

    public bool SettingsOutputRoleCommunicationsDraft
    {
        get => _settingsOutputRoleCommunicationsDraft;
        set { if (_settingsOutputRoleCommunicationsDraft == value) return; _settingsOutputRoleCommunicationsDraft = value; OnPropertyChanged(nameof(SettingsOutputRoleCommunicationsDraft)); }
    }

    public bool SettingsOutputRoleConsoleDraft
    {
        get => _settingsOutputRoleConsoleDraft;
        set { if (_settingsOutputRoleConsoleDraft == value) return; _settingsOutputRoleConsoleDraft = value; OnPropertyChanged(nameof(SettingsOutputRoleConsoleDraft)); }
    }

    public bool SettingsInputRoleMultimediaDraft
    {
        get => _settingsInputRoleMultimediaDraft;
        set { if (_settingsInputRoleMultimediaDraft == value) return; _settingsInputRoleMultimediaDraft = value; OnPropertyChanged(nameof(SettingsInputRoleMultimediaDraft)); }
    }

    public bool SettingsInputRoleCommunicationsDraft
    {
        get => _settingsInputRoleCommunicationsDraft;
        set { if (_settingsInputRoleCommunicationsDraft == value) return; _settingsInputRoleCommunicationsDraft = value; OnPropertyChanged(nameof(SettingsInputRoleCommunicationsDraft)); }
    }

    public bool SettingsInputRoleConsoleDraft
    {
        get => _settingsInputRoleConsoleDraft;
        set { if (_settingsInputRoleConsoleDraft == value) return; _settingsInputRoleConsoleDraft = value; OnPropertyChanged(nameof(SettingsInputRoleConsoleDraft)); }
    }

    public OverlayPosition SettingsOverlayPositionDraft
    {
        get => _settingsOverlayPositionDraft;
        set { if (_settingsOverlayPositionDraft == value) return; _settingsOverlayPositionDraft = value; OnPropertyChanged(nameof(SettingsOverlayPositionDraft)); }
    }

    public string SettingsOverlayDurationSecondsDraft
    {
        get => _settingsOverlayDurationSecondsDraft;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (string.Equals(_settingsOverlayDurationSecondsDraft, normalized, StringComparison.Ordinal)) return;
            _settingsOverlayDurationSecondsDraft = normalized;
            OnPropertyChanged(nameof(SettingsOverlayDurationSecondsDraft));
        }
    }

    public bool OutputHotkeyHasConflict => _outputHotkey.HasWarning;
    public bool OutputReverseHotkeyHasConflict => _outputReverseHotkey.HasWarning;
    public bool InputHotkeyHasConflict => _inputHotkey.HasWarning;
    public bool InputReverseHotkeyHasConflict => _inputReverseHotkey.HasWarning;
    public bool SettingsToggleAppVisibilityHotkeyHasConflict => SettingsToggleAppVisibilityHotkeyDraftCapture.HasWarning;
    public bool SettingsShowAudioStatusHotkeyHasConflict => SettingsShowAudioStatusHotkeyDraftCapture.HasWarning;
    public bool SettingsQuickDevicePickerHotkeyHasConflict => SettingsQuickDevicePickerHotkeyDraftCapture.HasWarning;
    public bool SettingsVolumeMixerHotkeyHasConflict => SettingsVolumeMixerHotkeyDraftCapture.HasWarning;
    public bool SettingsShowCurrentTrackHotkeyHasConflict => SettingsShowCurrentTrackHotkeyDraftCapture.HasWarning;
    public bool SettingsCyclePlayerHotkeyHasConflict => SettingsCyclePlayerHotkeyDraftCapture.HasWarning;
    public bool SettingsCycleSeekStepHotkeyHasConflict => SettingsCycleSeekStepHotkeyDraftCapture.HasWarning;
    public bool SettingsPlayPauseHotkeyHasConflict => SettingsPlayPauseHotkeyDraftCapture.HasWarning;
    public bool SettingsNextTrackHotkeyHasConflict => SettingsNextTrackHotkeyDraftCapture.HasWarning;
    public bool SettingsPreviousTrackHotkeyHasConflict => SettingsPreviousTrackHotkeyDraftCapture.HasWarning;
    public bool SettingsSeekForwardHotkeyHasConflict => SettingsSeekForwardHotkeyDraftCapture.HasWarning;
    public bool SettingsSeekBackwardHotkeyHasConflict => SettingsSeekBackwardHotkeyDraftCapture.HasWarning;
    public bool SettingsMuteMicHotkeyHasConflict => SettingsMuteMicHotkeyDraftCapture.HasWarning;
    public bool SettingsMuteSoundHotkeyHasConflict => SettingsMuteSoundHotkeyDraftCapture.HasWarning;
    public bool SettingsDeafenHotkeyHasConflict => SettingsDeafenHotkeyDraftCapture.HasWarning;
    public bool SettingsListenToInputHotkeyHasConflict => SettingsListenToInputHotkeyDraftCapture.HasWarning;
    public bool SettingsMasterVolumeUpHotkeyHasConflict => SettingsMasterVolumeUpHotkeyDraftCapture.HasWarning;
    public bool SettingsMasterVolumeDownHotkeyHasConflict => SettingsMasterVolumeDownHotkeyDraftCapture.HasWarning;
    public bool SettingsMicVolumeUpHotkeyHasConflict => SettingsMicVolumeUpHotkeyDraftCapture.HasWarning;
    public bool SettingsMicVolumeDownHotkeyHasConflict => SettingsMicVolumeDownHotkeyDraftCapture.HasWarning;
    public bool SettingsForegroundVolumeUpHotkeyHasConflict => SettingsForegroundVolumeUpHotkeyDraftCapture.HasWarning;
    public bool SettingsForegroundVolumeDownHotkeyHasConflict => SettingsForegroundVolumeDownHotkeyDraftCapture.HasWarning;
    public bool SettingsForegroundMuteHotkeyHasConflict => SettingsForegroundMuteHotkeyDraftCapture.HasWarning;
    public bool SettingsPushToTalkHotkeyHasConflict => SettingsPushToTalkHotkeyDraftCapture.HasWarning;
    public bool SettingsHoldToMuteHotkeyHasConflict => SettingsHoldToMuteHotkeyDraftCapture.HasWarning;

    internal void SetListenMonitorOutputDraft(string? deviceId, string? deviceName, string? stableId = null)
    {
        string normalizedId = deviceId?.Trim() ?? string.Empty;
        CycleDevice resolved = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
            new CycleDevice { Id = normalizedId, Name = deviceName ?? string.Empty, StableId = stableId }, _getOutputDevices());
        string resolvedId = string.IsNullOrWhiteSpace(normalizedId) ? string.Empty : resolved.Id?.Trim() ?? normalizedId;
        string resolvedName = string.IsNullOrWhiteSpace(resolvedId) ? string.Empty : resolved.Name?.Trim() ?? string.Empty;
        string? resolvedStableId = string.IsNullOrWhiteSpace(resolvedId) ? null : resolved.StableId;

        bool idChanged = !string.Equals(_settingsListenMonitorOutputDeviceIdDraft, resolvedId, StringComparison.Ordinal);
        bool nameChanged = !string.Equals(_settingsListenMonitorOutputDeviceNameDraft, resolvedName, StringComparison.Ordinal);
        bool stableIdChanged = !string.Equals(_settingsListenMonitorOutputDeviceStableIdDraft, resolvedStableId, StringComparison.Ordinal);
        if (!idChanged && !nameChanged && !stableIdChanged)
        {
            return;
        }

        _settingsListenMonitorOutputDeviceIdDraft = resolvedId;
        _settingsListenMonitorOutputDeviceNameDraft = resolvedName;
        _settingsListenMonitorOutputDeviceStableIdDraft = resolvedStableId;

        OnPropertyChanged(nameof(SettingsListenMonitorOutputDeviceIdDraft));
    }

    internal void RefreshListenMonitorOutputOptions(
        string? preferredDeviceId = null,
        string? preferredDeviceName = null,
        string? preferredDeviceStableId = null)
    {
        using (_callbacks.SuppressAutoSave())
        {
            CycleDevice selectedDevice = AppViewModelListenMonitorOutputHelper.RefreshOptions(
                SettingsListenMonitorOutputDevices,
                _getOutputDevices(),
                SettingsListenMonitorOutputDeviceIdDraft,
                _settingsListenMonitorOutputDeviceNameDraft,
                preferredDeviceId,
                preferredDeviceName,
                _settingsListenMonitorOutputDeviceStableIdDraft,
                preferredDeviceStableId);

            if (!string.Equals(SettingsListenMonitorOutputDeviceIdDraft, selectedDevice.Id, StringComparison.Ordinal)
                || !string.Equals(_settingsListenMonitorOutputDeviceNameDraft, selectedDevice.Name, StringComparison.Ordinal)
                || !string.Equals(_settingsListenMonitorOutputDeviceStableIdDraft, selectedDevice.StableId, StringComparison.Ordinal))
            {
                SetListenMonitorOutputDraft(selectedDevice.Id, selectedDevice.Name, selectedDevice.StableId);
            }
            else if (string.IsNullOrWhiteSpace(selectedDevice.Id))
            {
                OnPropertyChanged(nameof(SettingsListenMonitorOutputDeviceIdDraft));
            }
        }
    }

    internal static string FormatOverlayDuration(double seconds) => seconds.ToString("G");
}
