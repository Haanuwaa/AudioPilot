namespace AudioPilot.ViewModels;

public sealed partial class SettingsEditorViewModel
{
    public bool SettingsFallbackExpanded
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(nameof(SettingsFallbackExpanded)); }
    }

    public bool SettingsFallbackOutputDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsFallbackOutputDraft));
            OnPropertyChanged(nameof(FallbackEnabled));
            OnPropertyChanged(nameof(FallbackSummary));
        }
    }

    public bool SettingsFallbackInputDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsFallbackInputDraft));
            OnPropertyChanged(nameof(FallbackEnabled));
            OnPropertyChanged(nameof(FallbackSummary));
        }
    }

    public bool SettingsFallbackCommunicationsDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsFallbackCommunicationsDraft));
        }
    }

    public bool SettingsFallbackReturnDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsFallbackReturnDraft));
        }
    }

    public bool SettingsFallbackSkipRecordingDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsFallbackSkipRecordingDraft));
        }
    } = true;

    public bool MissingFallbackRole =>
        (SettingsFallbackOutputDraft && !SettingsOutputRoleMultimediaDraft && !SettingsOutputRoleConsoleDraft
            && !(SettingsOutputRoleCommunicationsDraft && SettingsFallbackCommunicationsDraft))
        || (SettingsFallbackInputDraft && !SettingsInputRoleMultimediaDraft && !SettingsInputRoleConsoleDraft
            && !(SettingsInputRoleCommunicationsDraft && SettingsFallbackCommunicationsDraft));

    public bool FallbackEnabled => SettingsFallbackOutputDraft || SettingsFallbackInputDraft;

    public string FallbackSummary => FallbackEnabled
        ? SettingsFallbackOutputDraft && SettingsFallbackInputDraft
            ? _localization.FormatKey("Settings_EnabledMany", 2)
            : _localization.FormatKey("Settings_EnabledOne", 1)
        : string.Empty;
}
