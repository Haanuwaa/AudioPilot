using System.ComponentModel;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    public string CommunicationsSummary => FormatCommunicationsSummary(LocalizationService.English);
    public Func<LocalizationService, string> CommunicationsSummaryPresentation => FormatCommunicationsSummary;

    private string FormatCommunicationsSummary(LocalizationService localization)
    {
        List<string> targets = [];
        if (BuildCommunicationsTarget(true) is { } output) targets.Add(localization.FormatKey("Routine_Output", output.Name));
        if (BuildCommunicationsTarget(false) is { } input) targets.Add(localization.FormatKey("Routine_Input", input.Name));
        return targets.Count == 0 ? localization["RoutineChoice_LeaveUnchanged"] : string.Join("; ", targets);
    }

    public string VolumeTargetsSummary => FormatVolumeTargetsSummary(LocalizationService.English);
    public Func<LocalizationService, string> VolumeTargetsSummaryPresentation => FormatVolumeTargetsSummary;

    private string FormatVolumeTargetsSummary(LocalizationService localization)
    {
        if (!TryParseOptionalVolumePercent(OutputVolumePercentText, out decimal? output) ||
            !TryParseOptionalVolumePercent(InputVolumePercentText, out decimal? input) ||
            (RouteToApplication && !TryParseOptionalVolumePercent(AppVolumePercentText, out _))) return localization["Routine_CheckVolumeValues0To100"];
        List<string> changes = [];
        if (RouteToApplication && TryParseOptionalVolumePercent(AppVolumePercentText, out decimal? appVolume) && appVolume.HasValue)
            changes.Add(localization.FormatKey(AppVolumeMode == RoutineVolumeMode.LowerOnly ? "Routine_AppMaximum" : "Routine_EditorAppPercent", appVolume.Value.ToString("0.#")));
        if (RouteToApplication && AppMuteAction != RoutineMuteAction.Unchanged)
            changes.Add(AppMuteAction == RoutineMuteAction.Mute ? localization["Routine_AppMuted"] : localization["Routine_AppUnmuted"]);
        if (output.HasValue) changes.Add(localization.FormatKey(OutputVolumeMode == RoutineVolumeMode.LowerOnly ? "Routine_OutputMaximum" : "Routine_EditorOutputPercent", output.Value.ToString("0.#")));
        if (OutputMuteAction != RoutineMuteAction.Unchanged) changes.Add(OutputMuteAction == RoutineMuteAction.Mute ? localization["Routine_OutputMuted"] : localization["Routine_OutputUnmuted"]);
        if (input.HasValue) changes.Add(localization.FormatKey("Routine_EditorMicPercent", input.Value.ToString("0.#")));
        if (InputMuteAction != RoutineMuteAction.Unchanged) changes.Add(InputMuteAction == RoutineMuteAction.Mute ? localization["Routine_MicrophoneMuted"] : localization["Routine_MicrophoneUnmuted"]);
        if (InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) changes.Add(InputMonitoringAction == RoutineInputMonitoringAction.Enable ? localization["Routine_InputMonitoringEnabled"] : localization["Routine_InputMonitoringDisabled"]);
        return changes.Count == 0 ? localization["RoutineChoice_LeaveUnchanged"] : string.Join("; ", changes);
    }

    public string HotkeyCyclingSummary => FormatHotkeyCyclingSummary(LocalizationService.English);
    public Func<LocalizationService, string> HotkeyCyclingSummaryPresentation => FormatHotkeyCyclingSummary;
    private string FormatHotkeyCyclingSummary(LocalizationService localization) =>
        string.IsNullOrWhiteSpace(HotkeyCycleGroup) ? localization["Routine_NoCycleGroup"] : localization.FormatKey("Routine_EditorGroup", HotkeyCycleGroup.Trim());

    public string ConditionsSummary => FormatConditionsSummary(LocalizationService.English);
    public Func<LocalizationService, string> ConditionsSummaryPresentation => FormatConditionsSummary;
    private string FormatConditionsSummary(LocalizationService localization) => FormatConditionsSummary(localization, preview: false);

    private string FormatConditionsSummary(LocalizationService localization, bool preview)
    {
        if (localization.SpeakTimes && !RequireTimeWindow) return string.Empty;
        string? error = ValidateTimeCondition() is { } timeError ? localization.Format(timeError)
            : MissingRequiredApplication ? localization["Message_RequiredApplicationMustBeAFullExe"]
            : InvalidForegroundTitle ? localization["Message_TitlePatternRegexIsInvalid"]
            : InvalidRequiredWebsite ? localization["Routine_WebsiteInvalid"]
            : ConflictingDefaultMuteField != null ? localization["Message_RoutineMuteConflict"]
            : MissingRequiredDevice ? localization["Routine_ChooseTheRequiredAudioDevice"]
            : null;
        string prefix = preview ? "• " : string.Empty;
        if (error != null) return prefix + error;
        var conditions = BuildConditions();
        return conditions.HasRequirements
            ? prefix + conditions.BuildSummary(ResolvedRequiredApplicationName, localization, preview ? PreviewSeparator : "; ")
            : localization["Routine_NoRequirements"];
    }

    private void NotifySectionSummaryChanged(string? propertyName)
    {
        string? summary = propertyName switch
        {
            nameof(SelectedCommunicationsOutputIndex) or nameof(SelectedCommunicationsInputIndex) => nameof(CommunicationsSummary),
            nameof(OutputVolumeMode) or nameof(AppVolumeMode) or nameof(OutputVolumePercentText) or nameof(InputVolumePercentText) or nameof(AppVolumePercentText) or nameof(OutputMuteAction) or nameof(InputMuteAction) or nameof(AppMuteAction) or nameof(InputMonitoringAction) or nameof(RouteToApplication) => nameof(VolumeTargetsSummary),
            nameof(HotkeyCycleGroup) => nameof(HotkeyCyclingSummary),
            nameof(RequireTimeWindow) or nameof(ConditionAllDay) or nameof(ConditionStart) or nameof(ConditionEnd) or nameof(ConditionTimeZoneId)
                or nameof(ConditionSunday) or nameof(ConditionMonday) or nameof(ConditionTuesday) or nameof(ConditionWednesday)
                or nameof(ConditionThursday) or nameof(ConditionFriday) or nameof(ConditionSaturday)
                or nameof(RequireInputDevice) or nameof(SelectedRequiredInput) or nameof(RequiredInputStateIndex)
                or nameof(RequiredDeviceMuteIndex) or nameof(RequiredInputMuteIndex)
                or nameof(RequireDefaultOutputMute) or nameof(DefaultOutputMuteIndex)
                or nameof(RequireDefaultInputMute) or nameof(DefaultInputMuteIndex)
                or nameof(RequireWebsite) or nameof(RequiredWebsite) or nameof(RequiredWebsiteStateIndex)
                or nameof(RequireObs) or nameof(RequiredObs)
                or nameof(RequirePower) or nameof(RequiredPowerIndex) or nameof(RequireActivity)
                or nameof(SelectedRequiredActivity) or nameof(RequiredActivityStateIndex)
                or nameof(RequireDevice) or nameof(SelectedRequiredDevice) or nameof(RequiredDeviceStateIndex)
                or nameof(ForegroundTitlePattern) or nameof(ForegroundTitleMatchIndex)
                or nameof(RequiredApplicationPath) or nameof(RequiredNetworkName) or nameof(RequiredApplicationStateIndex)
                or nameof(RequiredNetworkStateIndex) => nameof(ConditionsSummary),
            _ => null,
        };
        if (summary != null) OnSummaryChanged(summary);
    }

    private void OnSummaryChanged(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public string EditorSummary => FormatEditorSummary(LocalizationService.English);
    public Func<LocalizationService, string> EditorSummaryPresentation => FormatEditorSummary;

    private string FormatPendingActionHint(LocalizationService localization) =>
        PendingAppAudioRuleHint is { } hint ? localization.Format(hint) : localization["Routine_ChooseAtLeastOneAudioAction"];

    private string FormatEditorSummary(LocalizationService localization)
    {
        AudioRoutine routine = CreateRoutineSnapshot();
        List<string> lines =
        [
            routine.HasExecutionTarget ? localization.FormatKey("Routine_EditorChanges", FormatEditorActions(routine, localization, "; ")) : FormatPendingActionHint(localization),
            localization.FormatKey("Routine_EditorRuns", FormatEditorTriggers(routine, localization, "; ")),
        ];
        if (!TryParseOptionalVolumePercent(OutputVolumePercentText, out _) || !TryParseOptionalVolumePercent(InputVolumePercentText, out _) || (RouteToApplication && !TryParseOptionalVolumePercent(AppVolumePercentText, out _)))
            lines.Add(localization["Routine_EnterVolumeLevelsFrom0To100"]);
        if (ValidateTimeCondition() is { } timeError) lines.Add(localization.Format(timeError));
        else if (MissingRequiredApplication) lines.Add(localization["Message_RequiredApplicationMustBeAFullExe"]);
        else if (InvalidForegroundTitle) lines.Add(localization["Message_TitlePatternRegexIsInvalid"]);
        else if (InvalidRequiredWebsite) lines.Add(localization["Routine_WebsiteInvalid"]);
        else if (ConflictingDefaultMuteField != null) lines.Add(localization["Message_RoutineMuteConflict"]);
        else if (routine.Conditions.HasRequirements) lines.Add(localization.FormatKey("Routine_EditorOnlyWhen", routine.Conditions.BuildSummary(ResolvedRequiredApplicationName, localization)));
        if (MissingRequiredDevice) lines.Add(localization["Routine_ChooseTheRequiredAudioDeviceText"]);
        if (IsEditingAutomaticTrigger) lines.Add(localization["Routine_TheTriggerBeingEditedIsNotIncluded"]);
        return string.Join(Environment.NewLine, lines);
    }

    private void OnSummaryHotkeyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HotkeyViewModel.DisplayText))
        {
            OnPropertyChanged(nameof(EditorSummary));
            NotifyWorkspaceStateChanged();
        }
    }
}
