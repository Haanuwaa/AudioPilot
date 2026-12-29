using System.Globalization;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal enum RoutineEditorSection
{
    Actions = 0,
    Triggers = 1,
    Conditions = 2,
}

internal enum RoutineStarterTemplate
{
    SteamBigPicture,
    WorkCalls,
    NightVolume,
    PerAppRouting,
}

internal sealed record RoutineAudioSetupSnapshot(
    string? OutputDeviceId,
    string? OutputDeviceName,
    string? OutputDeviceStableId,
    string? InputDeviceId,
    string? InputDeviceName,
    string? InputDeviceStableId,
    string? CommunicationsOutputDeviceId = null,
    string? CommunicationsOutputDeviceName = null,
    string? CommunicationsOutputDeviceStableId = null,
    string? CommunicationsInputDeviceId = null,
    string? CommunicationsInputDeviceName = null,
    string? CommunicationsInputDeviceStableId = null,
    decimal? OutputVolumePercent = null,
    decimal? InputVolumePercent = null,
    RoutineMuteAction OutputMuteAction = RoutineMuteAction.Unchanged,
    RoutineMuteAction InputMuteAction = RoutineMuteAction.Unchanged);

internal sealed record RoutineValidationIssue(
    RoutineEditorSection Section,
    string FieldKey,
    LocalizedText Message)
{
    public Func<LocalizationService, string> MessagePresentation => localization => localization.Format(Message);
    public string Text => LocalizationService.English.Format(Message);
}

internal sealed partial class RoutineEditorViewModel
{
    private RoutineEditorSection _selectedSection = RoutineEditorSection.Actions;
    private readonly Func<RoutineAudioSetupSnapshot?>? _captureCurrentAudioSetup;
    private readonly Func<CancellationToken, Task<RoutineAudioSetupSnapshot?>>? _captureCurrentAudioSetupAsync;
    private LocalizedText? _captureSetupFeedback;
    private bool _isCaptureSetupFeedbackError;
    private bool _suppressCaptureFeedbackClear;
    private long _captureRequest;
    private long _captureEditRevision;
    private bool _clearedCommunicationsForAppRouting;
    private bool _starterTemplatesDismissed;
    private bool _hasAttemptedValidation;

    public bool ShowStarterTemplates => !IsEditingExistingRoutine && !_starterTemplatesDismissed;
    public bool CanResetChanges => IsEditingAutomaticTrigger || HasPendingAppAudioRuleDraft || HasUnsavedChanges;

    internal void MarkValidationAttempted()
    {
        if (_hasAttemptedValidation) return;
        _hasAttemptedValidation = true;
        NotifyWorkspaceStateChanged();
    }

    internal void ResetToInitialState() => LoadDraft(_initialRoutine);

    internal void ApplyReviewedPreset(AudioRoutine preset)
    {
        if (IsEditingExistingRoutine) return;
        EnsureTriggerEntries();
        LoadDraft(preset);
        DismissStarterTemplates();
        SelectedSection = preset.Triggers.Any(static trigger => trigger.Speech != null)
            ? RoutineEditorSection.Triggers : RoutineEditorSection.Actions;
    }

    private void LoadDraft(AudioRoutine? initial)
    {
        if (_isEditingAutomaticTrigger) CancelTriggerEdit();
        _hasAttemptedValidation = false;
        _starterTemplatesDismissed = false;
        ClearedCommunicationsForAppRouting = false;
        InvalidateSetupCapture();

        Name = initial != null ? initial.Name : _initialSuggestedName;
        Enabled = initial?.Enabled ?? true;
        SelectedOutputIndex = initial != null
            ? ResolveSelectedIndex(OutputDevices, initial.OutputDeviceId, initial.OutputDeviceName, initial.OutputDeviceStableId)
            : 0;
        SelectedInputIndex = initial != null
            ? ResolveSelectedIndex(InputDevices, initial.InputDeviceId, initial.InputDeviceName, initial.InputDeviceStableId)
            : 0;

        SelectedCommunicationsOutputIndex = initial?.CommunicationsOutput is { } commsOut
            ? ResolveSelectedIndex(CommunicationsOutputDevices, commsOut.Id, commsOut.Name, commsOut.StableId)
            : 0;
        SelectedCommunicationsInputIndex = initial?.CommunicationsInput is { } commsIn
            ? ResolveSelectedIndex(CommunicationsInputDevices, commsIn.Id, commsIn.Name, commsIn.StableId)
            : 0;
        IsCommunicationsExpanded = initial?.HasCommunicationsTarget == true;
        RaiseRawPropertyChanged(nameof(IsCommunicationsExpanded));

        EditorHotkey.LoadFromString(initial?.Hotkey ?? string.Empty);
        if (initial?.HasHotkeyWarning == true)
        {
            EditorHotkey.SetRegistrationWarning(initial.HotkeyWarningKind, initial.HotkeyWarningSummary);
        }

        _hotkeyCycleGroup = initial?.HotkeyCycleGroup ?? string.Empty;
        RaiseRawPropertyChanged(nameof(HotkeyCycleGroup));
        OnSummaryChanged(nameof(HotkeyCyclingSummary));
        IsHotkeyCyclingExpanded = _hotkeyCycleGroup.Length > 0;
        RaiseRawPropertyChanged(nameof(IsHotkeyCyclingExpanded));

        _loadingTrigger = true;
        try
        {
            if (_triggerEntriesInitialized)
            {
                _triggerEntries.Clear();
                foreach (RoutineTrigger trigger in initial?.Triggers ?? _initialTriggers)
                {
                    _triggerEntries.Add(new(trigger.Copy()));
                }

                _selectedTriggerIndex = _triggerEntries.Count > 0 ? 0 : -1;
            }

            if (initial != null)
            {
                _selectedTriggerDraft.Load(RoutineTrigger.Capture(initial) with
                {
                    TimeZoneId = initial.TriggerKind == RoutineTriggerKind.Scheduled
                        ? NormalizeTimeZoneIdPreservingInvalid(initial.ScheduleTimeZoneId, DefaultScheduleTimeZoneId)
                        : _scheduleTimeZoneId,
                });
            }
            else
            {
                _selectedTriggerDraft.Load(new RoutineTrigger { Kind = RoutineTriggerKind.Hotkey, TimeZoneId = _scheduleTimeZoneId });
            }
        }
        finally
        {
            _loadingTrigger = false;
        }

        RouteToApplication = initial?.RouteToApplication ?? false;
        TargetAppPath = initial?.TargetAppPath ?? string.Empty;
        ShowInTrayMenu = initial?.ShowInTrayMenu ?? false;
        PlaySoundAfterApplying = initial?.PlaySoundAfterApplying ?? false;
        RestorePreviousAudioOnDeactivate = initial?.RestorePreviousAudioOnDeactivate ?? false;
        OutputVolumeMode = initial?.OutputVolumeLowerOnly == true ? RoutineVolumeMode.LowerOnly : RoutineVolumeMode.Exact;
        AppVolumeMode = initial?.AppVolumeLowerOnly == true ? RoutineVolumeMode.LowerOnly : RoutineVolumeMode.Exact;
        OutputVolumePercentText = FormatOptionalPercent(initial?.OutputVolumePercent);
        InputVolumePercentText = FormatOptionalPercent(initial?.InputVolumePercent);
        AppVolumePercentText = FormatOptionalPercent(initial?.AppVolumePercent);
        AppMuteAction = initial?.AppMuteAction ?? RoutineMuteAction.Unchanged;
        LoadAppAudioRules(initial?.AppAudioRules);
        TriggerDelaySecondsText = initial is { TriggerDelaySeconds: > 0 }
            ? initial.TriggerDelaySeconds.ToString(CultureInfo.CurrentCulture)
            : string.Empty;
        OutputMuteAction = initial?.OutputMuteAction ?? RoutineMuteAction.Unchanged;
        InputMuteAction = initial?.InputMuteAction ?? RoutineMuteAction.Unchanged;
        InputMonitoringAction = initial?.InputMonitoringAction ?? RoutineInputMonitoringAction.Unchanged;
        RefreshVolumeTargetsExpansionState();

        LoadRequirements(initial?.Conditions);
        RequiredApplicationPath = initial?.Conditions.ApplicationPath ?? string.Empty;
        RequiredNetworkName = initial?.Conditions.ConnectedNetwork ?? string.Empty;
        InitializeTimeCondition(initial?.Conditions.TimeWindow);
        IsConditionsExpanded = initial?.HasConditions == true;

        RefreshRoutineDeviceChoices();
        RaiseRawPropertyChanged(nameof(ShowStarterTemplates));
        RaiseRawPropertyChanged(nameof(RequireDevice));
        RaiseRawPropertyChanged(nameof(SelectedRequiredDevice));
        RaiseRawPropertyChanged(nameof(RequiredDeviceStateIndex));
        RaiseRawPropertyChanged(nameof(SelectedRequiredInput));
        RaiseRawPropertyChanged(nameof(SelectedRequiredActivity));
        RaiseRawPropertyChanged(nameof(RequiredApplicationStateIndex));
        RaiseRawPropertyChanged(nameof(RequiredNetworkStateIndex));
        RaiseRawPropertyChanged(nameof(RequireTimeWindow));
        RaiseRawPropertyChanged(nameof(ConditionAllDay));
        RaiseRawPropertyChanged(nameof(ConditionStart));
        RaiseRawPropertyChanged(nameof(ConditionEnd));
        RaiseRawPropertyChanged(nameof(ConditionStartHourIndex));
        RaiseRawPropertyChanged(nameof(ConditionStartMinuteIndex));
        RaiseRawPropertyChanged(nameof(ConditionStartAmPmIndex));
        RaiseRawPropertyChanged(nameof(ConditionEndHourIndex));
        RaiseRawPropertyChanged(nameof(ConditionEndMinuteIndex));
        RaiseRawPropertyChanged(nameof(ConditionEndAmPmIndex));
        RaiseRawPropertyChanged(nameof(ConditionSunday));
        RaiseRawPropertyChanged(nameof(ConditionMonday));
        RaiseRawPropertyChanged(nameof(ConditionTuesday));
        RaiseRawPropertyChanged(nameof(ConditionWednesday));
        RaiseRawPropertyChanged(nameof(ConditionThursday));
        RaiseRawPropertyChanged(nameof(ConditionFriday));
        RaiseRawPropertyChanged(nameof(ConditionSaturday));
        RaiseRawPropertyChanged(nameof(ConditionTimeZoneId));
        RaiseRawPropertyChanged(nameof(ConditionTimeZone));
        RaiseRawPropertyChanged(nameof(ConditionTimeZoneDetails));
        RaiseRawPropertyChanged(nameof(ConditionTimeZoneDetailsPresentation));
        RaiseRawPropertyChanged(nameof(IsConditionsExpanded));
        OnSummaryChanged(nameof(ConditionsSummary));
        NotifyTriggerEditorState();
    }

    public void DismissStarterTemplates()
    {
        if (_starterTemplatesDismissed) return;
        _starterTemplatesDismissed = true;
        RaiseRawPropertyChanged(nameof(ShowStarterTemplates));
    }

    public void ApplyStarterTemplate(RoutineStarterTemplate template, LocalizationService? localization = null)
    {
        if (!ShowStarterTemplates) return;
        // The editor has confirmed replacement. Never inherit a partially configured
        // trigger, microphone action or routing target from the previous draft.
        if (CanResetChanges) ResetToInitialState();
        InvalidateSetupCapture();
        DismissStarterTemplates();
        LocalizationService loc = localization ?? LocalizationService.English;
        switch (template)
        {
            case RoutineStarterTemplate.SteamBigPicture:
                Name = loc["Routine_TemplateGaming"];
                Enabled = false;
                SwitchToSystemRouting();
                OutputVolumePercentText = "65";
                InputVolumePercentText = "85";
                OutputMuteAction = RoutineMuteAction.Unmute;
                InputMuteAction = RoutineMuteAction.Unchanged;
                IsVolumeTargetsExpanded = true;
                if (TriggerEntries.Count == 0)
                {
                    AddAutomaticTrigger();
                    ActiveTriggerDraft!.SelectedTriggerMode = "Steam Big Picture";
                    _ = ConfirmTriggerEdit();
                }
                RestorePreviousAudioOnDeactivate = true;
                SelectedSection = RoutineEditorSection.Actions;
                break;

            case RoutineStarterTemplate.WorkCalls:
                Name = loc["Routine_TemplateWork"];
                SwitchToSystemRouting();
                OutputMuteAction = RoutineMuteAction.Unmute;
                InputMuteAction = RoutineMuteAction.Unchanged;
                InputMonitoringAction = RoutineInputMonitoringAction.Disable;
                ShowInTrayMenu = true;
                IsCommunicationsExpanded = true;
                RaiseRawPropertyChanged(nameof(IsCommunicationsExpanded));
                IsVolumeTargetsExpanded = true;
                SelectedSection = RoutineEditorSection.Actions;
                break;

            case RoutineStarterTemplate.NightVolume:
                Name = loc["Routine_TemplateNight"];
                SwitchToSystemRouting();
                OutputVolumeMode = RoutineVolumeMode.LowerOnly;
                OutputVolumePercentText = "25";
                IsVolumeTargetsExpanded = true;
                RequireTimeWindow = true;
                ConditionAllDay = false;
                ConditionStart = "22:00";
                ConditionEnd = "07:00";
                IsConditionsExpanded = true;
                RaiseRawPropertyChanged(nameof(IsConditionsExpanded));
                SelectedSection = RoutineEditorSection.Conditions;
                break;

            case RoutineStarterTemplate.PerAppRouting:
                Name = loc["Routine_TemplatePerApp"];
                SwitchToApplicationRouting();
                SelectedSection = RoutineEditorSection.Actions;
                break;
        }
    }

    public RoutineEditorSection SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (_selectedSection == value) return;
            _selectedSection = value;
            if (value == RoutineEditorSection.Conditions && !IsConditionsExpanded)
            {
                IsConditionsExpanded = true;
                RaiseRawPropertyChanged(nameof(IsConditionsExpanded));
            }

            RaiseRawPropertyChanged(nameof(SelectedSection));
            RaiseRawPropertyChanged(nameof(IsActionsSectionSelected));
            RaiseRawPropertyChanged(nameof(IsTriggersSectionSelected));
            RaiseRawPropertyChanged(nameof(IsConditionsSectionSelected));
            if (_isEditingAutomaticTrigger || MissingRequiredDevice || MissingRequiredApplication || InvalidRequiredWebsite || HasPendingAppAudioRuleDraft)
            {
                NotifyValidationChanged();
            }
        }
    }

    public bool IsActionsSectionSelected
    {
        get => _selectedSection == RoutineEditorSection.Actions;
        set { if (value) SelectedSection = RoutineEditorSection.Actions; }
    }

    public bool IsTriggersSectionSelected
    {
        get => _selectedSection == RoutineEditorSection.Triggers;
        set { if (value) SelectedSection = RoutineEditorSection.Triggers; }
    }

    public bool IsConditionsSectionSelected
    {
        get => _selectedSection == RoutineEditorSection.Conditions;
        set { if (value) SelectedSection = RoutineEditorSection.Conditions; }
    }

    public bool CanCaptureCurrentAudioSetup => _captureCurrentAudioSetup != null || _captureCurrentAudioSetupAsync != null;

    public LocalizedText? CaptureSetupFeedback => _captureSetupFeedback;
    public bool HasCaptureSetupFeedback => _captureSetupFeedback != null;
    public bool IsCaptureSetupFeedbackError => _isCaptureSetupFeedbackError;

    private void ClearCaptureSetupFeedback()
    {
        if (_suppressCaptureFeedbackClear) return;
        _captureEditRevision++;
        SetCaptureSetupFeedback(null);
    }

    // A reset, replacement draft or newer capture supersedes the whole request, even
    // if the selected devices and levels happen to be identical.
    private void InvalidateSetupCapture()
    {
        _captureRequest++;
        SetCaptureSetupFeedback(null);
    }

    private void SetCaptureSetupFeedback(LocalizedText? feedback, bool error = false)
    {
        if (_captureSetupFeedback == null && feedback == null) return;
        _captureSetupFeedback = feedback;
        _isCaptureSetupFeedbackError = error;
        RaiseRawPropertyChanged(nameof(CaptureSetupFeedback));
        RaiseRawPropertyChanged(nameof(HasCaptureSetupFeedback));
        RaiseRawPropertyChanged(nameof(IsCaptureSetupFeedbackError));
    }

    public bool ClearedCommunicationsForAppRouting
    {
        get => _clearedCommunicationsForAppRouting;
        private set
        {
            if (_clearedCommunicationsForAppRouting == value) return;
            _clearedCommunicationsForAppRouting = value;
            RaiseRawPropertyChanged(nameof(ClearedCommunicationsForAppRouting));
        }
    }

    public bool SetOutputVolumeEnabled
    {
        get => !string.IsNullOrWhiteSpace(OutputVolumePercentText);
        set
        {
            if (value == SetOutputVolumeEnabled) return;
            OutputVolumePercentText = value ? "50" : string.Empty;
        }
    }

    public double OutputVolumeSliderValue
    {
        get => TryParseOptionalVolumePercent(OutputVolumePercentText, out decimal? parsed) && parsed.HasValue
            ? (double)Math.Clamp(parsed.Value, 0m, 100m)
            : 50d;
        set
        {
            int rounded = Math.Clamp((int)Math.Round(value), 0, 100);
            string formatted = rounded.ToString(CultureInfo.CurrentCulture);
            if (string.Equals(OutputVolumePercentText, formatted, StringComparison.Ordinal)) return;
            OutputVolumePercentText = formatted;
        }
    }

    public bool SetInputVolumeEnabled
    {
        get => !string.IsNullOrWhiteSpace(InputVolumePercentText);
        set
        {
            if (value == SetInputVolumeEnabled) return;
            InputVolumePercentText = value ? "50" : string.Empty;
        }
    }

    public double InputVolumeSliderValue
    {
        get => TryParseOptionalVolumePercent(InputVolumePercentText, out decimal? parsed) && parsed.HasValue
            ? (double)Math.Clamp(parsed.Value, 0m, 100m)
            : 50d;
        set
        {
            int rounded = Math.Clamp((int)Math.Round(value), 0, 100);
            string formatted = rounded.ToString(CultureInfo.CurrentCulture);
            if (string.Equals(InputVolumePercentText, formatted, StringComparison.Ordinal)) return;
            InputVolumePercentText = formatted;
        }
    }

    public bool SetAppVolumeEnabled
    {
        get => !string.IsNullOrWhiteSpace(AppVolumePercentText);
        set
        {
            if (value == SetAppVolumeEnabled) return;
            AppVolumePercentText = value ? "50" : string.Empty;
        }
    }

    public double AppVolumeSliderValue
    {
        get => TryParseOptionalVolumePercent(AppVolumePercentText, out decimal? parsed) && parsed.HasValue
            ? (double)Math.Clamp(parsed.Value, 0m, 100m)
            : 50d;
        set
        {
            int rounded = Math.Clamp((int)Math.Round(value), 0, 100);
            string formatted = rounded.ToString(CultureInfo.CurrentCulture);
            if (string.Equals(AppVolumePercentText, formatted, StringComparison.Ordinal)) return;
            AppVolumePercentText = formatted;
        }
    }

    public int ConfiguredActionsCount
    {
        get
        {
            int count = 0;
            if (SelectedOutputIndex > 0) count++;
            if (SelectedInputIndex > 0) count++;
            if (SelectedCommunicationsOutputIndex > 0) count++;
            if (SelectedCommunicationsInputIndex > 0) count++;
            if (RouteToApplication && !string.IsNullOrWhiteSpace(AppVolumePercentText)) count++;
            if (RouteToApplication && AppMuteAction != RoutineMuteAction.Unchanged) count++;
            if (!string.IsNullOrWhiteSpace(OutputVolumePercentText)) count++;
            if (!string.IsNullOrWhiteSpace(InputVolumePercentText)) count++;
            if (OutputMuteAction != RoutineMuteAction.Unchanged) count++;
            if (InputMuteAction != RoutineMuteAction.Unchanged) count++;
            if (InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) count++;
            count += AppAudioRules.Count + (IsEditingAppAudioRule ? 1 : 0);
            return count;
        }
    }

    public int ConfiguredTriggersCount
    {
        get
        {
            int count = _triggerEntriesInitialized ? _triggerEntries.Count : _initialTriggers.Count;
            if (!string.IsNullOrWhiteSpace(EditorHotkey.ToHotkeyString())) count++;
            if (ShowInTrayMenu) count++;
            return count;
        }
    }

    public int ConfiguredConditionsCount
    {
        get
        {
            int count = 0;
            if (RequireTimeWindow) count++;
            if (RequireDevice) count++;
            if (RequireInputDevice) count++;
            if (RequireDefaultOutputMute) count++;
            if (RequireDefaultInputMute) count++;
            if (RequireWebsite) count++;
            if (RequireObs) count++;
            if (RequirePower) count++;
            if (RequireActivity) count++;
            if (RequiredApplicationStateIndex != 0 || !string.IsNullOrWhiteSpace(RequiredApplicationPath)) count++;
            if (!string.IsNullOrWhiteSpace(RequiredNetworkName)) count++;
            return count;
        }
    }

    // The two layouts and section indicators read the same validation result synchronously.
    // Limit sharing to this notification, so direct reads always reflect the current draft.
    private IReadOnlyList<RoutineValidationIssue>? _validationDuringNotification;
    public IReadOnlyList<RoutineValidationIssue> ValidationIssues => _validationDuringNotification ?? CollectValidationIssues();

    private void NotifyValidationChanged()
    {
        if (PropertyChanged == null) return;
        _validationDuringNotification = CollectValidationIssues();
        try
        {
            RaiseRawPropertyChanged(nameof(ValidationIssues));
            RaiseRawPropertyChanged(nameof(HasValidationIssues));
            RaiseRawPropertyChanged(nameof(HasActionsValidationIssue));
            RaiseRawPropertyChanged(nameof(HasTriggersValidationIssue));
            RaiseRawPropertyChanged(nameof(HasConditionsValidationIssue));
        }
        finally { _validationDuringNotification = null; }
    }

    public bool HasValidationIssues => ValidationIssues.Count > 0;
    public bool HasActionsValidationIssue => ValidationIssues.Any(static issue => issue.Section == RoutineEditorSection.Actions);
    public bool HasTriggersValidationIssue => ValidationIssues.Any(static issue => issue.Section == RoutineEditorSection.Triggers);
    public bool HasConditionsValidationIssue => ValidationIssues.Any(static issue => issue.Section == RoutineEditorSection.Conditions);

    public LocalizedText? HotkeyConflictMessage => ValidateRoutineHotkey(EditorHotkey, _reservedHotkeyKeys,
        _reservedMidiVolumeControls, _otherRoutines, HotkeyCycleGroup);

    internal static LocalizedText? ValidateRoutineHotkey(HotkeyViewModel editor, HashSet<string> reserved,
        IReadOnlyList<MidiContinuousControl> controls, IEnumerable<AudioRoutine> otherRoutines, string group)
    {
        if (editor.WarningKind == HotkeyWarningKind.Reserved)
        {
            return new("Message_ReservedByWindows0ChooseADifferent", editor.RejectedShortcutName ?? editor.ToHotkeyString());
        }

        if (editor.WarningKind == HotkeyWarningKind.HoldRequired)
        {
            return new("Message_ChooseAKeyOrMouseButtonThat");
        }

        if (editor.WarningKind == HotkeyWarningKind.ModifierRequired)
        {
            return new("Message_HoldCtrlAltShiftOrWinWhile");
        }

        string hotkey = editor.ToHotkeyString();
        if (string.IsNullOrWhiteSpace(hotkey))
        {
            return null;
        }

        if (!HotkeyParsingService.TryNormalizeHotkey(hotkey, out string normalizedHotkey, canonicalModifierOrder: true))
        {
            return new("Message_RoutineHotkeyMustBeUniqueAndCannot");
        }

        if (reserved.Contains(normalizedHotkey) ||
            HasMidiVolumeControlConflict(normalizedHotkey, controls) ||
            otherRoutines.Any(routine => routine.Enabled && string.Equals(AudioPilot.Services.Routines.RoutineHotkeyGroups.NormalizeHotkey(routine.Hotkey), normalizedHotkey, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(group) || !string.Equals(routine.HotkeyCycleGroup, group.Trim(), StringComparison.OrdinalIgnoreCase))))
        {
            return new("Message_RoutineHotkeyMustBeUniqueAndCannot");
        }

        return null;
    }

    private static bool HasMidiVolumeControlConflict(string normalizedHotkey, IReadOnlyList<MidiContinuousControl> controls)
    {
        if (controls.Count == 0
            || HotkeySyntax.Parse(normalizedHotkey) is not { MainInput: { Kind: HotkeyMainInputKind.Midi, MidiTrigger: { Kind: MidiTriggerKind.ControlChange } parsedTrigger } })
        {
            return false;
        }

        for (int i = 0; i < controls.Count; i++)
        {
            MidiContinuousControl volumeControl = controls[i];
            if (volumeControl.Kind == MidiContinuousKind.ControlChange
                && volumeControl.Number == parsedTrigger.Number
                && (volumeControl.IsAnyChannel || parsedTrigger.IsAnyChannel || volumeControl.Channel == parsedTrigger.Channel))
            {
                return true;
            }
        }

        return false;
    }

    public bool HasHotkeyConflict => HotkeyConflictMessage != null;

    public IReadOnlyList<string> HotkeyCycleGroupMembers
    {
        get
        {
            string group = HotkeyCycleGroup.Trim();
            if (group.Length == 0) return [];
            return [.. _otherRoutines
                .Where(routine => string.Equals(routine.HotkeyCycleGroup, group, StringComparison.OrdinalIgnoreCase))
                .Select(static routine => routine.Name)
                .Where(static name => !string.IsNullOrWhiteSpace(name))];
        }
    }

    public bool HasHotkeyCycleGroupMembers => HotkeyCycleGroupMembers.Count > 0;

    public Func<LocalizationService, string> HotkeyCycleGroupPreviewPresentation => localization =>
    {
        IReadOnlyList<string> members = HotkeyCycleGroupMembers;
        if (members.Count == 0) return string.Empty;
        string joined = string.Join(", ", members);
        return localization.FormatKey("Routine_CycleGroupSharedWith", joined);
    };

    public Func<LocalizationService, string> PreviewWhenPresentation => FormatPreviewWhen;
    public Func<LocalizationService, string> PreviewOnlyIfPresentation => FormatPreviewOnlyIf;
    public Func<LocalizationService, string> PreviewThenPresentation => FormatPreviewThen;

    public bool SwitchToApplicationRouting()
    {
        if (!CanRoutePerApp)
        {
            SelectedCommunicationsOutputIndex = 0;
            SelectedCommunicationsInputIndex = 0;
            ClearedCommunicationsForAppRouting = true;
        }
        else
        {
            ClearedCommunicationsForAppRouting = false;
        }

        RouteToApplication = true;
        return true;
    }

    public void SwitchToSystemRouting()
    {
        ClearedCommunicationsForAppRouting = false;
        RouteToApplication = false;
    }

    public bool CaptureCurrentAudioSetup(bool includeVolumeAndMute = true)
    {
        if (_captureCurrentAudioSetup == null || Volatile.Read(ref _disposed) != 0) return false;
        InvalidateSetupCapture();
        RoutineAudioSetupSnapshot? snapshot = _captureCurrentAudioSetup();
        return ApplyCapturedAudioSetupSnapshot(snapshot, includeVolumeAndMute);
    }

    public async Task<bool> CaptureCurrentAudioSetupAsync(bool includeVolumeAndMute = true, CancellationToken cancellationToken = default)
    {
        if (!CanCaptureCurrentAudioSetup || Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested) return false;
        InvalidateSetupCapture();
        long request = _captureRequest;
        long revision = _captureEditRevision;
        RoutineAudioSetupSnapshot? snapshot = _captureCurrentAudioSetupAsync != null
            ? await _captureCurrentAudioSetupAsync(cancellationToken).ConfigureAwait(true)
            : await Task.Run(() => _captureCurrentAudioSetup!(), cancellationToken).ConfigureAwait(true);
        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested || request != _captureRequest) return false;
        if (revision != _captureEditRevision)
        {
            SetCaptureSetupFeedback(new("Routine_CaptureSetupChanged"), error: true);
            return false;
        }
        return ApplyCapturedAudioSetupSnapshot(snapshot, includeVolumeAndMute);
    }

    private bool ApplyCapturedAudioSetupSnapshot(RoutineAudioSetupSnapshot? snapshot, bool includeVolumeAndMute)
    {
        bool hasAnyValue = snapshot != null && (
            !string.IsNullOrWhiteSpace(snapshot.OutputDeviceId) ||
            !string.IsNullOrWhiteSpace(snapshot.InputDeviceId) ||
            (IsSystemRouting && (!string.IsNullOrWhiteSpace(snapshot.CommunicationsOutputDeviceId) ||
                !string.IsNullOrWhiteSpace(snapshot.CommunicationsInputDeviceId))) ||
            (includeVolumeAndMute && (snapshot.OutputVolumePercent.HasValue || snapshot.InputVolumePercent.HasValue ||
                snapshot.OutputMuteAction != RoutineMuteAction.Unchanged || snapshot.InputMuteAction != RoutineMuteAction.Unchanged)));
        if (!hasAnyValue || snapshot == null)
        {
            SetCaptureSetupFeedback(new("Routine_CaptureSetupUnavailable"), error: true);
            return false;
        }

        _suppressCaptureFeedbackClear = true;
        try
        {
            ClearedCommunicationsForAppRouting = false;
            if (!string.IsNullOrWhiteSpace(snapshot.OutputDeviceId))
            {
                SelectedOutputIndex = ResolveSelectedIndex(OutputDevices, snapshot.OutputDeviceId, snapshot.OutputDeviceName, snapshot.OutputDeviceStableId);
            }

            if (!string.IsNullOrWhiteSpace(snapshot.InputDeviceId))
            {
                SelectedInputIndex = ResolveSelectedIndex(InputDevices, snapshot.InputDeviceId, snapshot.InputDeviceName, snapshot.InputDeviceStableId);
            }

            if (IsSystemRouting)
            {
                // A missing role is an unknown read. Only an observed match with the
                // multimedia default clears a previously distinct communications choice.
                if (!string.IsNullOrWhiteSpace(snapshot.CommunicationsOutputDeviceId))
                    SelectedCommunicationsOutputIndex = string.Equals(snapshot.CommunicationsOutputDeviceId, snapshot.OutputDeviceId, StringComparison.OrdinalIgnoreCase)
                        ? 0 : ResolveSelectedIndex(CommunicationsOutputDevices, snapshot.CommunicationsOutputDeviceId, snapshot.CommunicationsOutputDeviceName, snapshot.CommunicationsOutputDeviceStableId);
                if (!string.IsNullOrWhiteSpace(snapshot.CommunicationsInputDeviceId))
                    SelectedCommunicationsInputIndex = string.Equals(snapshot.CommunicationsInputDeviceId, snapshot.InputDeviceId, StringComparison.OrdinalIgnoreCase)
                        ? 0 : ResolveSelectedIndex(CommunicationsInputDevices, snapshot.CommunicationsInputDeviceId, snapshot.CommunicationsInputDeviceName, snapshot.CommunicationsInputDeviceStableId);
                if (SelectedCommunicationsOutputIndex > 0 || SelectedCommunicationsInputIndex > 0)
                {
                    IsCommunicationsExpanded = true;
                    RaiseRawPropertyChanged(nameof(IsCommunicationsExpanded));
                }
            }

            if (includeVolumeAndMute)
            {
                if (snapshot.OutputVolumePercent.HasValue)
                {
                    OutputVolumeMode = RoutineVolumeMode.Exact;
                    OutputVolumePercentText = FormatOptionalPercent(snapshot.OutputVolumePercent);
                }

                if (snapshot.InputVolumePercent.HasValue)
                {
                    InputVolumePercentText = FormatOptionalPercent(snapshot.InputVolumePercent);
                }

                if (snapshot.OutputMuteAction != RoutineMuteAction.Unchanged) OutputMuteAction = snapshot.OutputMuteAction;
                if (snapshot.InputMuteAction != RoutineMuteAction.Unchanged) InputMuteAction = snapshot.InputMuteAction;
                if (HasConfiguredVolumeTargets)
                {
                    IsVolumeTargetsExpanded = true;
                }
            }
        }
        finally
        {
            _suppressCaptureFeedbackClear = false;
        }

        SetCaptureSetupFeedback(new("Routine_CapturedCurrentAudioSetup"));
        return true;
    }

    // Delimit the actual entries. Captions and device names can contain the same punctuation.
    private static readonly string PreviewSeparator = Environment.NewLine + "• ";

    private static string FormatEditorTriggers(AudioRoutine routine, LocalizationService localization, string separator)
    {
        string triggers = routine.BuildTriggerSummary(false, localization, separator);
        return routine.HasTriggerDelay && routine.Triggers.Count > 0
            ? triggers + separator + localization.FormatKey("Routine_TriggerDelaySummary", routine.TriggerDelaySeconds)
            : triggers;
    }

    private string FormatPreviewWhen(LocalizationService localization)
    {
        // WPF can read the existing text without building a second draft.
        if (localization.SpeakTimes && !HasConfirmedSchedule) return string.Empty;
        return "• " + FormatEditorTriggers(CreateRoutineSnapshot(), localization, PreviewSeparator);
    }

    private string FormatPreviewOnlyIf(LocalizationService localization) =>
        FormatConditionsSummary(localization, preview: true);

    private string FormatPreviewThen(LocalizationService localization)
    {
        var routine = CreateRoutineSnapshot();
        return routine.HasExecutionTarget
            ? "• " + FormatEditorActions(routine, localization, PreviewSeparator)
            : FormatPendingActionHint(localization);
    }

    private static string FormatEditorActions(AudioRoutine routine, LocalizationService localization, string separator)
    {
        string result = routine.BuildTargetSummary(separator, localization);
        if (routine.PlaySoundAfterApplying) result += separator + localization["Routine_PlaySoundAfterApplying"];
        if (routine.RestorePreviousAudioOnDeactivate && routine.HasStatefulTriggers)
            result += separator + localization["Ui_RestorePreviousAudioWhenThisRoutineDeactivates"];
        return result;
    }

    private void NotifyWorkspaceStateChanged()
    {
        RaiseRawPropertyChanged(nameof(ConfiguredActionsCount));
        RaiseRawPropertyChanged(nameof(ConfiguredTriggersCount));
        RaiseRawPropertyChanged(nameof(ConfiguredConditionsCount));
        NotifyValidationChanged();
        RaiseRawPropertyChanged(nameof(HotkeyConflictMessage));
        RaiseRawPropertyChanged(nameof(HasHotkeyConflict));
        RaiseRawPropertyChanged(nameof(HotkeyCycleGroupMembers));
        RaiseRawPropertyChanged(nameof(HasHotkeyCycleGroupMembers));
        RaiseRawPropertyChanged(nameof(HotkeyCycleGroupPreviewPresentation));
        RaiseRawPropertyChanged(nameof(EditorSummaryPresentation));
        RaiseRawPropertyChanged(nameof(PreviewWhenPresentation));
        RaiseRawPropertyChanged(nameof(PreviewOnlyIfPresentation));
        RaiseRawPropertyChanged(nameof(PreviewThenPresentation));
        RaiseRawPropertyChanged(nameof(HasUnsavedChanges));
        RaiseRawPropertyChanged(nameof(CanResetChanges));
    }
}
