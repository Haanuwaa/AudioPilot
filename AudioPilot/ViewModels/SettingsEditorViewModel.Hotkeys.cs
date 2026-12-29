using System.ComponentModel;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public sealed partial class SettingsEditorViewModel
{
    private void SetHotkeyDraft(HotkeyViewModel draft, string? value, string propertyName)
    {
        string normalized = value?.Trim() ?? string.Empty;
        if (string.Equals(draft.ToHotkeyString(), normalized, StringComparison.Ordinal))
        {
            return;
        }

        _suppressHotkeyDraftNotifications++;
        try
        {
            if (string.IsNullOrEmpty(normalized))
            {
                draft.Reset();
            }
            else
            {
                draft.LoadFromString(normalized);
            }
        }
        finally
        {
            _suppressHotkeyDraftNotifications--;
        }

        OnPropertyChanged(propertyName);
        RefreshConflictIndicators();
    }

    private void WireHotkeyDraft(HotkeyViewModel draft, string propertyName)
    {
        void handler(object? _, PropertyChangedEventArgs e)
        {
            if (_suppressHotkeyDraftNotifications > 0)
            {
                return;
            }

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(HotkeyViewModel.DisplayText))
            {
                OnPropertyChanged(propertyName);
                RefreshConflictIndicators();
            }
        }

        draft.PropertyChanged += handler;
        _hotkeyDraftHandlers.Add((draft, handler));
    }

    internal void DetachOwnedEventHandlers()
    {
        CancelMidiVolumeLearn();
        foreach ((HotkeyViewModel draft, PropertyChangedEventHandler handler) in _hotkeyDraftHandlers)
        {
            draft.PropertyChanged -= handler;
        }

        _hotkeyDraftHandlers.Clear();
    }

    internal void RefreshConflictIndicators()
    {
        var details = SettingsCommitValidator.BuildDuplicateHotkeyLabels(BuildCurrentHotkeySnapshot());
        var updated = details.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool keysChanged = !_hotkeyConflictKeys.SetEquals(updated);
        bool anyWarningChanged = keysChanged;

        _hotkeyConflictKeys.Clear();
        _hotkeyConflictKeys.UnionWith(updated);

        bool outputEnabled = _callbacks.GetOutputHotkeysEnabled();
        bool inputEnabled = _callbacks.GetInputHotkeysEnabled();
        bool pttEnabled = SettingsPushToTalkEnabledDraft;

        foreach (HotkeyViewModel draft in EnumerateAllHotkeyViewModels())
        {
            bool slotEnabled = ReferenceEquals(draft, _outputHotkey) || ReferenceEquals(draft, _outputReverseHotkey)
                ? outputEnabled
                : ReferenceEquals(draft, _inputHotkey) || ReferenceEquals(draft, _inputReverseHotkey)
                    ? inputEnabled
                    : !ReferenceEquals(draft, SettingsPushToTalkHotkeyDraftCapture) || pttEnabled;

            string normalized = string.Empty;
            bool hasDuplicate = slotEnabled
                && TryNormalizeHotkey(draft.ToHotkeyString(), out normalized)
                && _hotkeyConflictKeys.Contains(normalized);
            string? actions = null;
            if (hasDuplicate)
            {
                var labels = details[normalized];
                actions = string.Join(", ", labels.Take(3)) + (labels.Count > 3 ? $", and {labels.Count - 3} more" : string.Empty);
            }

            bool wasWarning = draft.HasWarning;
            draft.SetDuplicateWarning(hasDuplicate, actions);
            anyWarningChanged |= draft.HasWarning != wasWarning;
        }

        RefreshMidiVolumeConflictErrors(details.Keys);
        if (_settingsMidiVolumeControlsDraft.Count > 0) OnPropertyChanged(nameof(CanExportAllMidi));

        if (!anyWarningChanged) return;
        RaiseHotkeyWarningPropertyChanged();
    }

    private void RefreshMidiVolumeConflictErrors(IEnumerable<string> duplicateHotkeys)
    {
        if (_settingsMidiVolumeControlsDraft.Count == 0) return;

        var parsedRows = new (MidiVolumeMappingDraftViewModel Draft, bool Valid, MidiContinuousControl Control, string NormalizedApp, int? Note, MidiVolumeConflictKind Conflict)[_settingsMidiVolumeControlsDraft.Count];
        for (int i = 0; i < _settingsMidiVolumeControlsDraft.Count; i++)
        {
            MidiVolumeMappingDraftViewModel row = _settingsMidiVolumeControlsDraft[i];
            bool valid = MidiContinuousControlSyntax.TryParse(row.Control, out MidiContinuousControl control);
            string normalizedApp = MidiVolumeControlService.NormalizeTarget(row.TargetKind, row.TargetAppName);
            parsedRows[i] = (row, valid, control, normalizedApp, row.ParsedMuteNote, MidiVolumeConflictKind.None);
        }

        for (int i = 0; i < parsedRows.Length; i++)
        {
            if (!parsedRows[i].Draft.Enabled || !parsedRows[i].Valid) continue;
            for (int j = i + 1; j < parsedRows.Length; j++)
            {
                if (!parsedRows[j].Draft.Enabled || !parsedRows[j].Valid) continue;
                if (parsedRows[i].Draft.TargetKind == parsedRows[j].Draft.TargetKind
                    && string.Equals(parsedRows[i].NormalizedApp, parsedRows[j].NormalizedApp, StringComparison.OrdinalIgnoreCase)
                    && parsedRows[i].Control.Kind == parsedRows[j].Control.Kind
                    && parsedRows[i].Control.Number == parsedRows[j].Control.Number
                    && (parsedRows[i].Control.IsAnyChannel || parsedRows[j].Control.IsAnyChannel || parsedRows[i].Control.Channel == parsedRows[j].Control.Channel))
                {
                    parsedRows[i].Conflict = parsedRows[j].Conflict = MidiVolumeConflictKind.DuplicateVolumeControl;
                }
                else if (MidiVolumeMapping.FeedbackOverlaps(
                    parsedRows[i].Control, parsedRows[i].Draft.FeedbackPort, parsedRows[i].Note,
                    parsedRows[j].Control, parsedRows[j].Draft.FeedbackPort, parsedRows[j].Note))
                {
                    if (parsedRows[i].Conflict == MidiVolumeConflictKind.None) parsedRows[i].Conflict = MidiVolumeConflictKind.DuplicateFeedback;
                    if (parsedRows[j].Conflict == MidiVolumeConflictKind.None) parsedRows[j].Conflict = MidiVolumeConflictKind.DuplicateFeedback;
                }
            }
        }

        var parsedShortcutMidiControls = new List<MidiContinuousControl>();
        foreach (string key in duplicateHotkeys)
        {
            if (MidiContinuousControlSyntax.TryParse(key, out MidiContinuousControl parsedKey))
            {
                parsedShortcutMidiControls.Add(parsedKey);
            }
        }

        for (int i = 0; i < parsedRows.Length; i++)
        {
            var (draft, valid, control, _, _, conflictKind) = parsedRows[i];
            if (conflictKind == MidiVolumeConflictKind.None && draft.Enabled && valid && control.Kind == MidiContinuousKind.ControlChange)
            {
                foreach (MidiContinuousControl shortcutControl in parsedShortcutMidiControls)
                {
                    if (shortcutControl.Kind == MidiContinuousKind.ControlChange
                        && shortcutControl.Number == control.Number
                        && (shortcutControl.IsAnyChannel || control.IsAnyChannel || shortcutControl.Channel == control.Channel))
                    {
                        conflictKind = MidiVolumeConflictKind.ShortcutConflict;
                        break;
                    }
                }
            }

            draft.SetConflict(conflictKind);
        }
    }

    internal void RefreshRegistrationWarningsForAllHotkeys(Settings settings)
    {
        ApplyRegistrationWarning(_outputHotkey, AppConstants.Hotkeys.OutputSwitchHotkeyId, settings.DeviceSwitching.Output.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Output.SwitchHotkey));
        ApplyRegistrationWarning(_outputReverseHotkey, AppConstants.Hotkeys.OutputReverseSwitchHotkeyId, settings.DeviceSwitching.Output.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Output.ReverseSwitchHotkey));
        ApplyRegistrationWarning(_inputHotkey, AppConstants.Hotkeys.InputSwitchHotkeyId, settings.DeviceSwitching.Input.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Input.SwitchHotkey));
        ApplyRegistrationWarning(_inputReverseHotkey, AppConstants.Hotkeys.InputReverseSwitchHotkeyId, settings.DeviceSwitching.Input.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Input.ReverseSwitchHotkey));
        ApplyRegistrationWarning(SettingsToggleAppVisibilityHotkeyDraftCapture, AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.App.ToggleAppVisibility ?? AppConstants.Hotkeys.DefaultToggleAppVisibility));
        ApplyRegistrationWarning(SettingsShowAudioStatusHotkeyDraftCapture, AppConstants.Hotkeys.ShowAudioStatusHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.App.ShowAudioStatus));
        ApplyRegistrationWarning(SettingsQuickDevicePickerHotkeyDraftCapture, AppConstants.Hotkeys.QuickDevicePickerHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.App.QuickDevicePicker));
        ApplyRegistrationWarning(SettingsVolumeMixerHotkeyDraftCapture, AppConstants.Hotkeys.VolumeMixerHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.App.VolumeMixer));
        ApplyRegistrationWarning(SettingsShowCurrentTrackHotkeyDraftCapture, AppConstants.Hotkeys.MediaShowCurrentTrackId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.ShowCurrentTrack));
        ApplyRegistrationWarning(SettingsCyclePlayerHotkeyDraftCapture, AppConstants.Hotkeys.MediaCyclePlayerId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.CyclePlayer));
        ApplyRegistrationWarning(SettingsNowPlayingHotkeyDraftCapture, AppConstants.Hotkeys.MediaNowPlayingId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.NowPlaying));
        ApplyRegistrationWarning(SettingsCycleSeekStepHotkeyDraftCapture, AppConstants.Hotkeys.MediaCycleSeekStepId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.CycleSeekStep));
        ApplyRegistrationWarning(SettingsPlayPauseHotkeyDraftCapture, AppConstants.Hotkeys.MediaPlayPauseId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.PlayPause));
        ApplyRegistrationWarning(SettingsNextTrackHotkeyDraftCapture, AppConstants.Hotkeys.MediaNextTrackId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.NextTrack));
        ApplyRegistrationWarning(SettingsPreviousTrackHotkeyDraftCapture, AppConstants.Hotkeys.MediaPrevTrackId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.PreviousTrack));
        ApplyRegistrationWarning(SettingsSeekForwardHotkeyDraftCapture, AppConstants.Hotkeys.MediaSeekForwardId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.SeekForward));
        ApplyRegistrationWarning(SettingsSeekBackwardHotkeyDraftCapture, AppConstants.Hotkeys.MediaSeekBackwardId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Media.SeekBackward));
        ApplyRegistrationWarning(SettingsMuteInputHotkeyDraftCapture, AppConstants.Hotkeys.MuteInputId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.Input));
        ApplyRegistrationWarning(SettingsMuteOutputHotkeyDraftCapture, AppConstants.Hotkeys.MuteOutputId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.Output));
        ApplyRegistrationWarning(SettingsDeafenHotkeyDraftCapture, AppConstants.Hotkeys.DeafenId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.Deafen));
        ApplyRegistrationWarning(SettingsListenToInputHotkeyDraftCapture, AppConstants.Hotkeys.ListenToInputHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Listen.ListenToInput));
        ApplyRegistrationWarning(SettingsOutputVolumeUpHotkeyDraftCapture, AppConstants.Hotkeys.OutputVolumeUpHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.OutputUp));
        ApplyRegistrationWarning(SettingsOutputVolumeDownHotkeyDraftCapture, AppConstants.Hotkeys.OutputVolumeDownHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.OutputDown));
        ApplyRegistrationWarning(SettingsInputVolumeUpHotkeyDraftCapture, AppConstants.Hotkeys.InputVolumeUpHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.InputUp));
        ApplyRegistrationWarning(SettingsInputVolumeDownHotkeyDraftCapture, AppConstants.Hotkeys.InputVolumeDownHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.InputDown));
        ApplyRegistrationWarning(SettingsHoldToMuteHotkeyDraftCapture, AppConstants.Hotkeys.HoldToMuteHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.HoldToMute));
        ApplyRegistrationWarning(SettingsPushToTalkHotkeyDraftCapture, AppConstants.Hotkeys.PushToTalkHotkeyId, settings.Hotkeys.Mute.PushToTalkEnabled && !string.IsNullOrWhiteSpace(settings.Hotkeys.Mute.PushToTalk));
        UpdateSpecificAppWarnings(settings, acknowledge: null);
        ApplyRegistrationWarning(SettingsForegroundMuteHotkeyDraftCapture, AppConstants.Hotkeys.ForegroundMuteHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.ForegroundMute));
        ApplyRegistrationWarning(SettingsForegroundVolumeDownHotkeyDraftCapture, AppConstants.Hotkeys.ForegroundVolumeDownHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.ForegroundDown));
        ApplyRegistrationWarning(SettingsForegroundVolumeUpHotkeyDraftCapture, AppConstants.Hotkeys.ForegroundVolumeUpHotkeyId, !string.IsNullOrWhiteSpace(settings.Hotkeys.Volume.ForegroundUp));

        RaiseHotkeyWarningPropertyChanged();
    }

    internal void AcknowledgePersistedHotkeys(Settings settings, bool deferWhileEditing, bool switchOnly = false)
    {
        _callbacks.ReportHotkeyAvailability();
        _outputHotkey.AcknowledgeSavedBinding(settings.DeviceSwitching.Output.SwitchHotkey, deferWhileEditing);
        _outputReverseHotkey.AcknowledgeSavedBinding(settings.DeviceSwitching.Output.ReverseSwitchHotkey, deferWhileEditing);
        _inputHotkey.AcknowledgeSavedBinding(settings.DeviceSwitching.Input.SwitchHotkey, deferWhileEditing);
        _inputReverseHotkey.AcknowledgeSavedBinding(settings.DeviceSwitching.Input.ReverseSwitchHotkey, deferWhileEditing);
        if (switchOnly) return;

        SettingsToggleAppVisibilityHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.App.ToggleAppVisibility ?? AppConstants.Hotkeys.DefaultToggleAppVisibility, deferWhileEditing);
        SettingsShowAudioStatusHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.App.ShowAudioStatus, deferWhileEditing);
        SettingsQuickDevicePickerHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.App.QuickDevicePicker, deferWhileEditing);
        SettingsVolumeMixerHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.App.VolumeMixer, deferWhileEditing);
        SettingsShowCurrentTrackHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.ShowCurrentTrack, deferWhileEditing);
        SettingsCyclePlayerHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.CyclePlayer, deferWhileEditing);
        SettingsNowPlayingHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.NowPlaying, deferWhileEditing);
        SettingsCycleSeekStepHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.CycleSeekStep, deferWhileEditing);
        SettingsPlayPauseHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.PlayPause, deferWhileEditing);
        SettingsNextTrackHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.NextTrack, deferWhileEditing);
        SettingsPreviousTrackHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.PreviousTrack, deferWhileEditing);
        SettingsSeekForwardHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.SeekForward, deferWhileEditing);
        SettingsSeekBackwardHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Media.SeekBackward, deferWhileEditing);
        SettingsMuteInputHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Mute.Input, deferWhileEditing);
        SettingsMuteOutputHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Mute.Output, deferWhileEditing);
        SettingsDeafenHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Mute.Deafen, deferWhileEditing);
        SettingsListenToInputHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Listen.ListenToInput, deferWhileEditing);
        SettingsOutputVolumeUpHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.OutputUp, deferWhileEditing);
        SettingsOutputVolumeDownHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.OutputDown, deferWhileEditing);
        SettingsInputVolumeUpHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.InputUp, deferWhileEditing);
        SettingsInputVolumeDownHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.InputDown, deferWhileEditing);
        SettingsHoldToMuteHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Mute.HoldToMute, deferWhileEditing);
        SettingsPushToTalkHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Mute.PushToTalk, deferWhileEditing);
        UpdateSpecificAppWarnings(settings, deferWhileEditing);
        SettingsForegroundMuteHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.ForegroundMute, deferWhileEditing);
        SettingsForegroundVolumeDownHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.ForegroundDown, deferWhileEditing);
        SettingsForegroundVolumeUpHotkeyDraftCapture.AcknowledgeSavedBinding(settings.Hotkeys.Volume.ForegroundUp, deferWhileEditing);
    }

    internal void RefreshRegistrationWarningsForSwitchHotkeys(Settings settings)
    {
        ApplyRegistrationWarning(_outputHotkey, AppConstants.Hotkeys.OutputSwitchHotkeyId, settings.DeviceSwitching.Output.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Output.SwitchHotkey));
        ApplyRegistrationWarning(_outputReverseHotkey, AppConstants.Hotkeys.OutputReverseSwitchHotkeyId, settings.DeviceSwitching.Output.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Output.ReverseSwitchHotkey));
        ApplyRegistrationWarning(_inputHotkey, AppConstants.Hotkeys.InputSwitchHotkeyId, settings.DeviceSwitching.Input.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Input.SwitchHotkey));
        ApplyRegistrationWarning(_inputReverseHotkey, AppConstants.Hotkeys.InputReverseSwitchHotkeyId, settings.DeviceSwitching.Input.HotkeysEnabled && !string.IsNullOrWhiteSpace(settings.DeviceSwitching.Input.ReverseSwitchHotkey));

        RaiseHotkeyWarningPropertyChanged();
    }

    internal Settings BuildCurrentHotkeySnapshot()
    {
        Settings? cachedCopy = _callbacks.GetCachedSettings();
        AppSettings app = AppSettings.Clone(cachedCopy?.App);
        app.Theme = cachedCopy?.App.Theme ?? _callbacks.GetLiveTheme();
        StartupSettings startup = StartupSettings.Clone(cachedCopy?.Startup);
        startup.Enabled = cachedCopy?.Startup.Enabled ?? _callbacks.GetLiveRunAtStartup();
        return new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings { ToggleAppVisibility = SettingsToggleAppVisibilityHotkeyDraft, ShowAudioStatus = SettingsShowAudioStatusHotkeyDraft, QuickDevicePicker = SettingsQuickDevicePickerHotkeyDraft, VolumeMixer = SettingsVolumeMixerHotkeyDraft },
                Media = new HotkeysMediaSettings
                {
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
                    SeekStepSeconds = MediaSeekStep.TryParse(NumericDraft.Normalize(SettingsSeekStepSecondsDraft), out decimal seekStep, allowDecimalComma: true) ? seekStep : MediaSeekStep.DefaultSeconds,
                    SeekCycleSteps = SettingsSeekCycleStepsDraft,
                },
                Mute = new HotkeysMuteSettings
                {
                    Input = SettingsMuteInputHotkeyDraft,
                    Output = SettingsMuteOutputHotkeyDraft,
                    Deafen = SettingsDeafenHotkeyDraft,
                    HoldToMute = SettingsHoldToMuteHotkeyDraft,
                    PushToTalk = SettingsPushToTalkHotkeyDraft,
                    PushToTalkEnabled = SettingsPushToTalkEnabledDraft,
                },
                Volume = new HotkeysVolumeSettings
                {
                    OutputUp = SettingsOutputVolumeUpHotkeyDraft,
                    OutputDown = SettingsOutputVolumeDownHotkeyDraft,
                    InputUp = SettingsInputVolumeUpHotkeyDraft,
                    InputDown = SettingsInputVolumeDownHotkeyDraft,
                    SpecificApps = BuildSpecificApps(),
                    MixBalance = cachedCopy?.Hotkeys.Volume.MixBalance,
                    ForegroundMute = SettingsForegroundMuteHotkeyDraft,
                    ForegroundDown = SettingsForegroundVolumeDownHotkeyDraft,
                    ForegroundUp = SettingsForegroundVolumeUpHotkeyDraft,
                    OutputVolumeStepPercent = TryGetVolumeStepPercent(SettingsOutputVolumeStepPercentDraft, out decimal outputStepPercent) ? outputStepPercent : VolumePercent.DefaultStep,
                    InputVolumeStepPercent = TryGetVolumeStepPercent(SettingsInputVolumeStepPercentDraft, out decimal inputStepPercent) ? inputStepPercent : VolumePercent.DefaultStep,
                    ForegroundVolumeStepPercent = TryGetVolumeStepPercent(SettingsForegroundVolumeStepPercentDraft, out decimal foregroundStepPercent) ? foregroundStepPercent : VolumePercent.DefaultStep,
                },
                Listen = new HotkeysListenSettings { ListenToInput = SettingsListenToInputHotkeyDraft },
            },
            Midi = new MidiSettings
            {
                VolumeControls = BuildMidiVolumeMappingModels(),
                Indicators = SettingsMidiIndicatorsDraft.Count == 0 ? null : [.. SettingsMidiIndicatorsDraft],
                IncludedPorts = [.. _midiIncludedPorts],
                ExcludedPorts = [.. _midiExcludedPorts],
            },
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = _callbacks.GetOutputHotkeysEnabled(),
                    SwitchHotkey = _outputHotkey.ToHotkeyString(),
                    ReverseSwitchHotkey = _outputReverseHotkey.ToHotkeyString(),
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = _callbacks.GetInputHotkeysEnabled(),
                    SwitchHotkey = _inputHotkey.ToHotkeyString(),
                    ReverseSwitchHotkey = _inputReverseHotkey.ToHotkeyString(),
                },
            },
            Routines = new RoutinesSettings { Items = SettingsCommitValidator.CloneRoutines(_callbacks.GetRoutines()), DefaultTimeZoneId = SettingsDefaultScheduleTimeZoneIdDraft },
            App = app,
            Startup = startup,
            Updates = UpdateSettings.Clone(cachedCopy?.Updates),
            Diagnostics = DiagnosticsSettings.Clone(cachedCopy?.Diagnostics),
            Overlay = OverlaySettings.Clone(cachedCopy?.Overlay),
        };
    }

    internal void RefreshHotkeyDisplayLabels()
    {
        _suppressHotkeyDraftNotifications++;
        try
        {
            foreach (HotkeyViewModel hotkey in EnumerateAllHotkeyViewModels())
            {
                hotkey.RefreshDisplayText();
            }
        }
        finally
        {
            _suppressHotkeyDraftNotifications--;
        }
    }

    internal static List<string> CloneRoleSelections(IEnumerable<string>? roles, IReadOnlyList<string> fallback)
    {
        if (roles == null)
        {
            return [.. fallback];
        }

        var cloned = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role)) continue;
            string trimmed = role.Trim();
            if (seen.Add(trimmed)) cloned.Add(trimmed);
        }

        return cloned.Count > 0 ? cloned : [.. fallback];
    }

    internal static HashSet<string> BuildAssignedHotkeyKeySet(Settings settings, string? excludedRoutineId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        HashSet<string> assignedKeys = [with(StringComparer.OrdinalIgnoreCase)];

        static void Add(HashSet<string> items, string? rawHotkey)
        {
            if (!TryNormalizeHotkey(rawHotkey, out string normalized) || string.IsNullOrWhiteSpace(normalized)) return;
            items.Add(normalized);
        }

        foreach (var (_, _, hotkey) in SettingsCommitValidator.GetGlobalBindings(settings))
        {
            Add(assignedKeys, hotkey);
        }

        foreach (AudioRoutine routine in settings.Routines.Items.Where(routine =>
            routine.Enabled &&
            !string.Equals(routine.Id, excludedRoutineId, StringComparison.OrdinalIgnoreCase)))
        {
            Add(assignedKeys, routine.Hotkey);
        }

        foreach (MidiContinuousControl volumeControl in BuildAssignedMidiVolumeCcControls(settings))
        {
            Add(assignedKeys, MidiContinuousControlSyntax.Format(volumeControl));
        }

        return assignedKeys;
    }

    internal static List<MidiContinuousControl> BuildAssignedMidiVolumeCcControls(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        List<MidiContinuousControl> result = [];
        List<MidiVolumeMapping>? midiVolumeControls = settings.Midi?.VolumeControls;
        if (midiVolumeControls == null || midiVolumeControls.Count == 0)
        {
            return result;
        }

        for (int i = 0; i < midiVolumeControls.Count; i++)
        {
            MidiVolumeMapping? mapping = midiVolumeControls[i];
            if (mapping == null || !mapping.Enabled)
            {
                continue;
            }

            if (MidiContinuousControlSyntax.TryParse(mapping.Control, out MidiContinuousControl parsed)
                && parsed.Kind == MidiContinuousKind.ControlChange)
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    internal static HashSet<string> BuildDuplicateHotkeyKeySet(Settings settings) =>
        SettingsCommitValidator.BuildDuplicateHotkeyLabels(settings).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static bool AreHotkeyStringsEquivalent(string? left, string? right)
    {
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;

        bool leftParsed = TryNormalizeHotkey(left, out string leftNormalized);
        bool rightParsed = TryNormalizeHotkey(right, out string rightNormalized);

        if (leftParsed && rightParsed)
        {
            return string.Equals(leftNormalized, rightNormalized, StringComparison.OrdinalIgnoreCase);
        }

        string leftTrimmed = left?.Trim() ?? string.Empty;
        string rightTrimmed = right?.Trim() ?? string.Empty;
        return string.Equals(leftTrimmed, rightTrimmed, StringComparison.OrdinalIgnoreCase);
    }

    internal static List<string> GetHotkeyRegistrationWarnings(HotkeyRegistrationResult result)
    {
        List<string> warnings = [];
        if (result.ToggleAppVisibility.Failed) warnings.Add("Show / Hide App hotkey could not be registered.");
        if (result.ShowAudioStatus.Failed) warnings.Add("Show Audio Status hotkey could not be registered.");
        if (result.QuickDevicePicker.Failed) warnings.Add("Quick Device Picker hotkey could not be registered.");
        if (result.VolumeMixer.Failed) warnings.Add("Volume Mixer hotkey could not be registered.");
        if (result.Media.Failed) warnings.Add("One or more media hotkeys could not be registered.");
        if (result.Mute.Failed) warnings.Add("One or more mute/deafen hotkeys could not be registered.");
        if (result.ListenToInput.Failed) warnings.Add("Listen to input hotkey could not be registered.");
        if (result.VolumeStep.Failed) warnings.Add("One or more volume step hotkeys could not be registered.");
        warnings.AddRange(GetSwitchHotkeyRegistrationWarnings(result.Switch));
        return warnings;
    }

    internal static List<string> GetSwitchHotkeyRegistrationWarnings(SwitchHotkeyRegistrationResult result)
    {
        List<string> warnings = [];
        if (result.Output.Failed) warnings.Add("Output switch hotkey could not be registered.");
        if (result.Input.Failed) warnings.Add("Input switch hotkey could not be registered.");
        if (result.OutputReverse.Failed) warnings.Add("Output reverse hotkey could not be registered.");
        if (result.InputReverse.Failed) warnings.Add("Input reverse hotkey could not be registered.");
        return warnings;
    }

    private void ApplyRegistrationWarning(HotkeyViewModel draft, int hotkeyId, bool isConfigured)
    {
        if (!isConfigured)
        {
            draft.ClearRegistrationWarning();
            return;
        }

        HotkeyRegistrationOutcome outcome = _hotkeys.GetLastRegistrationOutcome(hotkeyId);
        switch (outcome.Kind)
        {
            case HotkeyRegistrationOutcomeKind.ExternalConflict:
                draft.SetRegistrationWarning(HotkeyWarningKind.ExternalConflict, "Unavailable on this system right now. Windows or another app may already be using this hotkey.");
                break;
            case HotkeyRegistrationOutcomeKind.Fallback:
                draft.SetRegistrationWarning(HotkeyWarningKind.Fallback, "Registered with degraded delivery. AudioPilot had to fall back to hook-only capture for this hotkey.");
                break;
            default:
                draft.ClearRegistrationWarning();
                break;
        }
    }

    private void RaiseHotkeyWarningPropertyChanged()
    {
        OnPropertyChanged(nameof(OutputHotkeyHasConflict));
        OnPropertyChanged(nameof(OutputReverseHotkeyHasConflict));
        OnPropertyChanged(nameof(InputHotkeyHasConflict));
        OnPropertyChanged(nameof(InputReverseHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsToggleAppVisibilityHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsShowAudioStatusHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsQuickDevicePickerHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsVolumeMixerHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsShowCurrentTrackHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsCyclePlayerHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsNowPlayingHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsCycleSeekStepHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsPlayPauseHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsNextTrackHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsPreviousTrackHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsSeekForwardHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsSeekBackwardHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsMuteInputHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsMuteOutputHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsDeafenHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsListenToInputHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsOutputVolumeUpHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsOutputVolumeDownHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsInputVolumeUpHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsInputVolumeDownHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsHoldToMuteHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsPushToTalkHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsForegroundMuteHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsForegroundVolumeDownHotkeyHasConflict));
        OnPropertyChanged(nameof(SettingsForegroundVolumeUpHotkeyHasConflict));
    }

    private IEnumerable<HotkeyViewModel> EnumerateAllHotkeyViewModels()
    {
        yield return _outputHotkey;
        yield return _outputReverseHotkey;
        yield return _inputHotkey;
        yield return _inputReverseHotkey;
        yield return SettingsToggleAppVisibilityHotkeyDraftCapture;
        yield return SettingsShowAudioStatusHotkeyDraftCapture;
        yield return SettingsQuickDevicePickerHotkeyDraftCapture;
        yield return SettingsVolumeMixerHotkeyDraftCapture;
        yield return SettingsShowCurrentTrackHotkeyDraftCapture;
        yield return SettingsCyclePlayerHotkeyDraftCapture;
        yield return SettingsNowPlayingHotkeyDraftCapture;
        yield return SettingsCycleSeekStepHotkeyDraftCapture;
        yield return SettingsPlayPauseHotkeyDraftCapture;
        yield return SettingsNextTrackHotkeyDraftCapture;
        yield return SettingsPreviousTrackHotkeyDraftCapture;
        yield return SettingsSeekForwardHotkeyDraftCapture;
        yield return SettingsSeekBackwardHotkeyDraftCapture;
        yield return SettingsMuteInputHotkeyDraftCapture;
        yield return SettingsMuteOutputHotkeyDraftCapture;
        yield return SettingsDeafenHotkeyDraftCapture;
        yield return SettingsListenToInputHotkeyDraftCapture;
        yield return SettingsOutputVolumeUpHotkeyDraftCapture;
        yield return SettingsOutputVolumeDownHotkeyDraftCapture;
        yield return SettingsInputVolumeUpHotkeyDraftCapture;
        yield return SettingsInputVolumeDownHotkeyDraftCapture;
        yield return SettingsHoldToMuteHotkeyDraftCapture;
        yield return SettingsPushToTalkHotkeyDraftCapture;
        yield return SettingsForegroundMuteHotkeyDraftCapture;
        yield return SettingsForegroundVolumeDownHotkeyDraftCapture;
        yield return SettingsForegroundVolumeUpHotkeyDraftCapture;
        foreach (var row in SettingsSpecificAppsDraft)
        {
            yield return row.Up;
            yield return row.Down;
            yield return row.Mute;
        }
    }

    private static bool TryNormalizeHotkey(string? raw, out string normalized)
    {
        normalized = string.Empty;
        string trimmed = raw?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return false;

        var parser = new HotkeyViewModel();
        if (!parser.LoadFromString(trimmed)) return false;

        normalized = HotkeyParsingService.BuildComboKey(parser.Modifiers, parser.MainInput);
        return !string.IsNullOrWhiteSpace(normalized);
    }
}
