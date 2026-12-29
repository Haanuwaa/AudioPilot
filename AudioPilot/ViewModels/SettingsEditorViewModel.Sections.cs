using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public sealed partial class SettingsEditorViewModel
{
    public string AppShortcutsSummary => Assigned(
        SettingsToggleAppVisibilityHotkeyDraftCapture,
        SettingsShowAudioStatusHotkeyDraftCapture,
        SettingsQuickDevicePickerHotkeyDraftCapture,
        SettingsVolumeMixerHotkeyDraftCapture);

    public string MediaShortcutsSummary => Assigned(
        SettingsShowCurrentTrackHotkeyDraftCapture,
        SettingsCyclePlayerHotkeyDraftCapture,
        SettingsNowPlayingHotkeyDraftCapture,
        SettingsPlayPauseHotkeyDraftCapture,
        SettingsNextTrackHotkeyDraftCapture,
        SettingsPreviousTrackHotkeyDraftCapture);

    public string SeekControlsSummary => Assigned(
        SettingsSeekForwardHotkeyDraftCapture,
        SettingsSeekBackwardHotkeyDraftCapture,
        SettingsCycleSeekStepHotkeyDraftCapture);

    public string MuteShortcutsSummary => Assigned(
        SettingsMuteInputHotkeyDraftCapture,
        SettingsMuteOutputHotkeyDraftCapture,
        SettingsDeafenHotkeyDraftCapture);

    public string MicrophoneHoldControlsSummary => Assigned(
        SettingsPushToTalkHotkeyDraftCapture,
        SettingsHoldToMuteHotkeyDraftCapture);

    public string OutputVolumeControlsSummary => Assigned(
        SettingsOutputVolumeUpHotkeyDraftCapture,
        SettingsOutputVolumeDownHotkeyDraftCapture);

    public string InputVolumeControlsSummary => Assigned(
        SettingsInputVolumeUpHotkeyDraftCapture,
        SettingsInputVolumeDownHotkeyDraftCapture);

    public string ForegroundVolumeControlsSummary => Assigned(
        SettingsForegroundVolumeUpHotkeyDraftCapture,
        SettingsForegroundVolumeDownHotkeyDraftCapture,
        SettingsForegroundMuteHotkeyDraftCapture);

    private string Assigned(params ReadOnlySpan<HotkeyViewModel> bindings)
    {
        int count = 0;
        foreach (HotkeyViewModel binding in bindings)
            if (binding.HasMainInput) count++;
        return AssignedCount(count);
    }

    private string AssignedCount(int count) => count == 0 ? string.Empty
        : _localization.FormatKey(count == 1 ? "Settings_AssignedOne" : "Settings_AssignedMany", count);

    public string TrayClicksSummary
    {
        get
        {
            int count = 0;
            if (SettingsTrayLeftClickActionDraft != TrayLeftClickAction.ToggleWindow) count++;
            if (SettingsTrayDoubleClickActionDraft != TrayLeftClickAction.None) count++;
            if (SettingsTrayMiddleClickActionDraft != TrayLeftClickAction.None) count++;
            return count == 0 ? string.Empty : _localization.FormatKey(count == 1 ? "Settings_CustomOne" : "Settings_CustomMany", count);
        }
    }

    private (int Enabled, int Disabled) _midiVolumeCounts;

    public string MidiVolumeControlsSummary => CombineCounts(
        _midiVolumeCounts.Enabled, "Settings_EnabledOne", "Settings_EnabledMany",
        _midiVolumeCounts.Disabled, "Settings_DisabledOne", "Settings_DisabledMany");

    private void RefreshMidiVolumeCounts()
    {
        int enabled = 0;
        for (int i = 0; i < _settingsMidiVolumeControlsDraft.Count; i++)
            if (_settingsMidiVolumeControlsDraft[i].Enabled) enabled++;
        var counts = (enabled, _settingsMidiVolumeControlsDraft.Count - enabled);
        if (_midiVolumeCounts == counts) return;
        _midiVolumeCounts = counts;
        OnPropertyChanged(nameof(MidiVolumeControlsSummary));
    }

    public string MidiPortFilterSummary => CombineCounts(
        _midiIncludedPorts.Count, "Settings_IncludedOne", "Settings_IncludedMany",
        _midiExcludedPorts.Count, "Settings_ExcludedOne", "Settings_ExcludedMany");

    private string CombineCounts(int first, string firstOne, string firstMany, int second, string secondOne, string secondMany)
    {
        string left = first == 0 ? string.Empty : _localization.FormatKey(first == 1 ? firstOne : firstMany, first);
        string right = second == 0 ? string.Empty : _localization.FormatKey(second == 1 ? secondOne : secondMany, second);
        return first == 0 ? right : second == 0 ? left : $"{left} · {right}";
    }

    private void NotifySectionSummary(string property)
    {
        if (property is nameof(SettingsFallbackOutputDraft) or nameof(SettingsFallbackInputDraft)
            or nameof(SettingsFallbackCommunicationsDraft) or nameof(SettingsOutputRoleCommunicationsDraft)
            or nameof(SettingsInputRoleCommunicationsDraft) or nameof(SettingsOutputRoleMultimediaDraft)
            or nameof(SettingsInputRoleMultimediaDraft) or nameof(SettingsOutputRoleConsoleDraft) or nameof(SettingsInputRoleConsoleDraft))
            OnPropertyChanged(nameof(MissingFallbackRole));

        if (property == nameof(SettingsLanguageDraft))
        {
            OnPropertyChanged(nameof(AppShortcutsSummary));
            OnPropertyChanged(nameof(FallbackSummary));
            OnPropertyChanged(nameof(MediaShortcutsSummary));
            OnPropertyChanged(nameof(SeekControlsSummary));
            OnPropertyChanged(nameof(MuteShortcutsSummary));
            OnPropertyChanged(nameof(MicrophoneHoldControlsSummary));
            OnPropertyChanged(nameof(OutputVolumeControlsSummary));
            OnPropertyChanged(nameof(InputVolumeControlsSummary));
            OnPropertyChanged(nameof(ForegroundVolumeControlsSummary));
            OnPropertyChanged(nameof(SpecificAppsSummary));
            OnPropertyChanged(nameof(TrayClicksSummary));
            OnPropertyChanged(nameof(MidiVolumeControlsSummary));
            OnPropertyChanged(nameof(MidiPortFilterSummary));
            return;
        }

        string? summary = property switch
        {
            nameof(SettingsToggleAppVisibilityHotkeyDraft) or
            nameof(SettingsShowAudioStatusHotkeyDraft) or
            nameof(SettingsQuickDevicePickerHotkeyDraft) or
            nameof(SettingsVolumeMixerHotkeyDraft) => nameof(AppShortcutsSummary),
            nameof(SettingsShowCurrentTrackHotkeyDraft) or
            nameof(SettingsCyclePlayerHotkeyDraft) or
            nameof(SettingsNowPlayingHotkeyDraft) or
            nameof(SettingsPlayPauseHotkeyDraft) or
            nameof(SettingsNextTrackHotkeyDraft) or
            nameof(SettingsPreviousTrackHotkeyDraft) => nameof(MediaShortcutsSummary),
            nameof(SettingsSeekForwardHotkeyDraft) or
            nameof(SettingsCycleSeekStepHotkeyDraft) or
            nameof(SettingsSeekBackwardHotkeyDraft) => nameof(SeekControlsSummary),
            nameof(SettingsMuteInputHotkeyDraft) or
            nameof(SettingsMuteOutputHotkeyDraft) or
            nameof(SettingsDeafenHotkeyDraft) => nameof(MuteShortcutsSummary),
            nameof(SettingsPushToTalkHotkeyDraft) or
            nameof(SettingsHoldToMuteHotkeyDraft) => nameof(MicrophoneHoldControlsSummary),
            nameof(SettingsOutputVolumeUpHotkeyDraft) or
            nameof(SettingsOutputVolumeDownHotkeyDraft) => nameof(OutputVolumeControlsSummary),
            nameof(SettingsInputVolumeUpHotkeyDraft) or
            nameof(SettingsInputVolumeDownHotkeyDraft) => nameof(InputVolumeControlsSummary),
            nameof(SettingsSpecificAppsDraft) => nameof(SpecificAppsSummary),
            nameof(SettingsForegroundVolumeUpHotkeyDraft) or
            nameof(SettingsForegroundVolumeDownHotkeyDraft) or
            nameof(SettingsForegroundMuteHotkeyDraft) => nameof(ForegroundVolumeControlsSummary),
            nameof(SettingsTrayLeftClickActionDraft) or nameof(SettingsTrayDoubleClickActionDraft) or
            nameof(SettingsTrayMiddleClickActionDraft) => nameof(TrayClicksSummary),
            _ => null,
        };
        if (summary != null) OnPropertyChanged(summary);
    }

    internal void RevealInvalidSections()
    {
        static bool Invalid(params ReadOnlySpan<HotkeyViewModel> bindings)
        {
            foreach (var binding in bindings)
                if (binding.WarningKind is HotkeyWarningKind.Duplicate or HotkeyWarningKind.HoldRequired
                    or HotkeyWarningKind.ModifierRequired or HotkeyWarningKind.Reserved) return true;
            return false;
        }

        if (Invalid(SettingsToggleAppVisibilityHotkeyDraftCapture, SettingsShowAudioStatusHotkeyDraftCapture, SettingsQuickDevicePickerHotkeyDraftCapture, SettingsVolumeMixerHotkeyDraftCapture))
            SettingsAppShortcutsExpanded = true;
        if (Invalid(SettingsNowPlayingHotkeyDraftCapture, SettingsCyclePlayerHotkeyDraftCapture, SettingsShowCurrentTrackHotkeyDraftCapture, SettingsPlayPauseHotkeyDraftCapture, SettingsNextTrackHotkeyDraftCapture, SettingsPreviousTrackHotkeyDraftCapture))
            SettingsMediaShortcutsExpanded = true;
        if (_settingsFieldErrors.ContainsKey(nameof(SettingsSeekStepSecondsDraft)) ||
            Invalid(SettingsSeekForwardHotkeyDraftCapture, SettingsSeekBackwardHotkeyDraftCapture, SettingsCycleSeekStepHotkeyDraftCapture))
            SettingsSeekControlsExpanded = true;
        if (Invalid(SettingsMuteInputHotkeyDraftCapture, SettingsMuteOutputHotkeyDraftCapture, SettingsDeafenHotkeyDraftCapture))
            SettingsMuteShortcutsExpanded = true;
        if (Invalid(SettingsPushToTalkHotkeyDraftCapture, SettingsHoldToMuteHotkeyDraftCapture))
            SettingsMicrophoneHoldControlsExpanded = true;
        if (_settingsFieldErrors.ContainsKey(nameof(SettingsOutputVolumeStepPercentDraft)) ||
            Invalid(SettingsOutputVolumeUpHotkeyDraftCapture, SettingsOutputVolumeDownHotkeyDraftCapture))
            SettingsOutputVolumeControlsExpanded = true;
        if (_settingsFieldErrors.ContainsKey(nameof(SettingsInputVolumeStepPercentDraft)) ||
            Invalid(SettingsInputVolumeUpHotkeyDraftCapture, SettingsInputVolumeDownHotkeyDraftCapture))
            SettingsInputVolumeControlsExpanded = true;
        if (SettingsSpecificAppsDraft.Any(static row => Invalid(row.Up, row.Down, row.Mute)))
            SpecificAppsExpanded = true;
        if (_settingsFieldErrors.ContainsKey(nameof(SettingsForegroundVolumeStepPercentDraft)) ||
            Invalid(SettingsForegroundVolumeUpHotkeyDraftCapture, SettingsForegroundVolumeDownHotkeyDraftCapture, SettingsForegroundMuteHotkeyDraftCapture))
            SettingsForegroundVolumeControlsExpanded = true;
        if (_settingsMidiVolumeControlsDraft.FirstOrDefault(static row => row.HasValidationError) is { } invalid)
        {
            SettingsMidiVolumeControlsExpanded = true;
            SelectedMidiVolumeControl = invalid;
        }
    }
}
