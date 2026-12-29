using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    private readonly record struct InvalidDraftFields(bool OutputVolume, bool InputVolume, bool AppVolume, bool TriggerDelay);

    private LocalizedText? ValidateName()
    {
        if (string.IsNullOrWhiteSpace(Name)) return new("Message_RoutineNameIsRequired");
        return Name.Length > AudioRoutine.MaxNameLength ? new("Validation_RoutineNameLength", AudioRoutine.MaxNameLength) : null;
    }

    private bool InvalidApplicationTarget(AudioRoutine current, bool includeMissing)
    {
        if (!current.RouteToApplication) return false;
        if (string.IsNullOrWhiteSpace(TargetAppPath)) return includeMissing;
        return !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(TargetAppPath)
            || (includeMissing && !current.HasOutputTarget && !current.HasInputTarget && !current.HasAppAudioTarget);
    }

    private bool MissingAction(AudioRoutine current) => !current.HasExecutionTarget && !HasPendingAppAudioRuleDraft;

    private static bool HasSpeechTrigger(AudioRoutine current) => current.Triggers.Exists(static trigger => trigger.Speech != null);

    public string? Validate() => ValidateMessage() is { } message ? LocalizationService.English.Format(message) : null;

    internal LocalizedText? ValidateMessage() => ValidateMessage(out _);

    // Save, Check and Test use the exact snapshot that passed validation. Live feedback never commits a trigger draft.
    internal LocalizedText? ValidateMessage(out AudioRoutine routine)
    {
        routine = BuildRoutine(out var invalid);
        if (_isEditingAutomaticTrigger) return new("Message_FinishOrCancelTheTriggerEditBefore");
        if (ValidateTimeCondition() is { } timeError) return timeError;
        if (ValidateName() is { } nameError) return nameError;
        if (invalid.OutputVolume || invalid.InputVolume || invalid.AppVolume) return new("Validation_RoutineVolumeLevels");
        if (invalid.TriggerDelay) return new("Validation_RoutineTriggerDelayRange");
        if (InvalidApplicationTarget(routine, includeMissing: true)) return new("Message_ApplicationAudioRoutingRequiresATargetExe");
        if (MissingAction(routine))
            return HasSpeechTrigger(routine) ? new("Routine_SpeechDuckingOnly") : new("Message_ChooseAnOutputDeviceInputDeviceVolume");

        if (ValidateAppAudioRulesMessage() is { } appError) return appError;
        if (HotkeyConflictMessage is { } hotkeyError) return hotkeyError;
        if (_selectedTriggerDraft.ValidateCurrentFields() is { } triggerError) return triggerError;
        if (RestorePreviousAudioOnDeactivate && !IsStatefulTriggerSelected) return new("Message_RestoreOnDeactivateIsOnlyAvailableFor");

        return RoutineHotkeyGroups.ValidateMessage(routine, [])
            ?? routine.ValidateCommunicationsTargetsMessage()
            ?? routine.Conditions.ValidateMessage()
            ?? routine.ValidateTriggersMessage();
    }

    private List<RoutineValidationIssue> CollectValidationIssues()
    {
        List<RoutineValidationIssue> issues = [];

        AudioRoutine current = CreateRoutineSnapshot(out var invalid);
        if (ValidateName() is { } nameError)
            issues.Add(new(RoutineEditorSection.Actions, "RoutineName", nameError));
        if (invalid.OutputVolume)
            issues.Add(new(RoutineEditorSection.Actions, "OutputVolume", new("Validation_RoutineVolumeLevels")));
        if (invalid.InputVolume)
            issues.Add(new(RoutineEditorSection.Actions, "InputVolume", new("Validation_RoutineVolumeLevels")));
        if (invalid.AppVolume)
            issues.Add(new(RoutineEditorSection.Actions, "AppVolume", new("Validation_RoutineVolumeLevels")));

        if (InvalidApplicationTarget(current, includeMissing: _hasAttemptedValidation))
            issues.Add(new(RoutineEditorSection.Actions, "TargetApp", new("Message_ApplicationAudioRoutingRequiresATargetExe")));

        // Speech has a more specific issue below which links to the incompatible action.
        if ((IsEditingExistingRoutine || _hasAttemptedValidation) && MissingAction(current) && !HasSpeechTrigger(current))
            issues.Add(new(RoutineEditorSection.Actions, "OutputDevice", new("Message_ChooseAnOutputDeviceInputDeviceVolume")));

        if (ValidateAppAudioRulesMessage() is { } appAudioRulesIssue
            && (!HasPendingAppAudioRuleDraft || _hasAttemptedValidation || SelectedSection != RoutineEditorSection.Actions || appAudioRulesIssue.Key is not ("Routine_AppAudioRulePendingDraft" or "Routine_AppAudioRulePendingEdit")))
            issues.Add(new(RoutineEditorSection.Actions, "AppAudioRules", appAudioRulesIssue));

        if (current.ValidateCommunicationsTargetsMessage() is { } commsError)
            issues.Add(new(RoutineEditorSection.Actions, "Communications", commsError));

        if (HotkeyConflictMessage is { } hotkeyConflict)
            issues.Add(new(RoutineEditorSection.Triggers, "Hotkey", hotkeyConflict));

        if (RoutineHotkeyGroups.ValidateMessage(current, []) is { } groupError)
            issues.Add(new(RoutineEditorSection.Triggers, "HotkeyCycleGroup", groupError));

        if (invalid.TriggerDelay)
            issues.Add(new(RoutineEditorSection.Triggers, "TriggerDelay", new("Validation_RoutineTriggerDelayRange")));

        if (_isEditingAutomaticTrigger)
        {
            if (_hasAttemptedValidation || SelectedSection != RoutineEditorSection.Triggers)
                issues.Add(new(RoutineEditorSection.Triggers, "TriggerEditor", new("Message_FinishOrCancelTheTriggerEditBefore")));
        }
        else if (current.ValidateTriggersMessage() is { } triggerError)
        {
            if (triggerError.Key is "Routine_WebsiteNeedsRestore" or "Routine_SignalNeedsRestore" or "Routine_ActivityNeedsRestore" or "Routine_ObsNeedsRestore")
                issues.Add(new(RoutineEditorSection.Triggers, "RestorePreviousAudio", triggerError));
            else if (triggerError.Key == "Routine_ObsConflict")
                issues.Add(new(RoutineEditorSection.Conditions, "RequiredObs", triggerError));
            else if (triggerError.Key == "Routine_ActivityFeedback")
            {
                // An unrelated action in the opposite direction can safely stay configured.
                bool playback = current.Triggers.Any(static t => t.Activity is { Playback: true });
                bool capture = current.Triggers.Any(static t => t.Activity is { Playback: false });
                string field = playback && PlaySoundAfterApplying ? "PlayCompletionSound"
                    : current.HasInputMonitoringTarget ? "InputMonitoring"
                    : playback && current.HasOutputTarget ? "OutputDevice"
                    : capture && current.HasInputTarget ? "InputDevice"
                    : playback && current.CommunicationsOutput != null ? "Communications"
                    : capture && current.CommunicationsInput != null ? "CommunicationsInput"
                    : "AppAudioRules";
                issues.Add(new(RoutineEditorSection.Actions, field, triggerError));
            }
            else if (triggerError.Key == "Routine_SpeechDuckingOnly")
            {
                // Send the user to the incompatible action, not back to a valid trigger.
                if (!RestorePreviousAudioOnDeactivate)
                    issues.Add(new(RoutineEditorSection.Triggers, "RestorePreviousAudio", triggerError));
                else
                {
                    string field = PlaySoundAfterApplying ? "PlayCompletionSound"
                        : current.HasOutputTarget || RouteToApplication ? "OutputDevice"
                        : current.HasInputTarget ? "InputDevice"
                        : current.HasCommunicationsTarget ? "Communications"
                        : current.HasOutputVolumeTarget ? "OutputVolume"
                        : current.HasInputVolumeTarget ? "InputVolume"
                        : OutputMuteAction != RoutineMuteAction.Unchanged ? "OutputMute"
                        : InputMuteAction != RoutineMuteAction.Unchanged ? "InputMute"
                        : current.HasInputMonitoringTarget ? "InputMonitoring"
                        : "AppAudioRules";
                    issues.Add(new(RoutineEditorSection.Actions, field, triggerError));
                }
            }
            else issues.Add(new(RoutineEditorSection.Triggers, "TriggerEditor", triggerError));
        }

        if (ValidateTimeCondition() is { } timeError)
            issues.Add(new(RoutineEditorSection.Conditions, "TimeCondition", timeError));

        if (RequireDevice && SelectedRequiredDevice == null && (_hasAttemptedValidation || SelectedSection != RoutineEditorSection.Conditions))
            issues.Add(new(RoutineEditorSection.Conditions, "RequiredDevice", new("Routine_ChooseTheRequiredAudioDeviceText")));

        if (RequireInputDevice && SelectedRequiredInput == null && (_hasAttemptedValidation || SelectedSection != RoutineEditorSection.Conditions))
            issues.Add(new(RoutineEditorSection.Conditions, "RequiredInput", new("Routine_ChooseTheRequiredAudioDeviceText")));

        if (ConflictingDefaultMuteField is { } muteField)
            issues.Add(new(RoutineEditorSection.Conditions, muteField, new("Message_RoutineMuteConflict")));

        if (InvalidRequiredWebsite && (!string.IsNullOrWhiteSpace(RequiredWebsite) || _hasAttemptedValidation || SelectedSection != RoutineEditorSection.Conditions))
            issues.Add(new(RoutineEditorSection.Conditions, "RequiredWebsite", new("Routine_WebsiteInvalid")));

        if (MissingRequiredApplication && (_hasAttemptedValidation || SelectedSection != RoutineEditorSection.Conditions)
            || !string.IsNullOrWhiteSpace(RequiredApplicationPath) && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(RequiredApplicationPath))
            issues.Add(new(RoutineEditorSection.Conditions, "RequiredApplication", new("Message_RequiredApplicationMustBeAFullExe")));

        if (InvalidForegroundTitle)
            issues.Add(new(RoutineEditorSection.Conditions, "ForegroundTitle", new("Message_TitlePatternRegexIsInvalid")));

        return issues;
    }
}
