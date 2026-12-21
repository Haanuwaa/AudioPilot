using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal enum RoutineAppAudioRulesFailureKind
{
    None,
    LimitExceeded,
    InvalidRule,
    DuplicateTarget,
}

internal readonly record struct RoutineAppAudioRulesValidationResult(
    bool IsValid,
    RoutineAppAudioRulesFailureKind FailureKind = RoutineAppAudioRulesFailureKind.None,
    int? FirstInvalidRuleIndex = null,
    int? FirstDuplicateRuleIndex = null,
    bool LimitExceeded = false);

/// <summary>Single source of truth for semantic routine validation shared by settings diagnostics, readiness checks, and the routine editor.</summary>
internal static class RoutineValidator
{
    internal static bool HasUndefinedMuteAction(AudioRoutine routine) =>
        !Enum.IsDefined(routine.OutputMuteAction)
        || !Enum.IsDefined(routine.InputMuteAction)
        || !Enum.IsDefined(routine.AppMuteAction)
        || (routine.AppAudioRules != null && routine.AppAudioRules.Any(static rule => rule != null && !Enum.IsDefined(rule.MuteAction)));

    internal static bool HasUndefinedInputMonitoringAction(AudioRoutine routine) =>
        !Enum.IsDefined(routine.InputMonitoringAction);

    internal static string GetPrimaryAppAudioTargetKey(AudioRoutine routine)
    {
        if (!routine.RouteToApplication) return string.Empty;
        string key = RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath);
        return routine.HasAppAudioTarget || routine.AppAudioRules?.Exists(rule => rule is { HasRoute: true }
            && string.Equals(rule.NormalizedTargetKey, key, StringComparison.OrdinalIgnoreCase)) == true ? key : string.Empty;
    }

    internal static RoutineAppAudioRulesValidationResult ValidateAppAudioRules(
        IReadOnlyList<RoutineAppAudioRule?>? rules,
        string? primaryAppTargetKey)
    {
        if (rules == null || rules.Count == 0)
        {
            return new RoutineAppAudioRulesValidationResult(IsValid: true);
        }

        bool limitExceeded = rules.Count > AudioRoutine.MaxAppAudioRules;
        HashSet<string> seenTargets = [with(StringComparer.OrdinalIgnoreCase)];
        string normalizedPrimaryKey = primaryAppTargetKey ?? string.Empty;
        int? firstInvalidIndex = null;
        int? firstDuplicateIndex = null;

        for (int index = 0; index < rules.Count; index++)
        {
            RoutineAppAudioRule? rule = rules[index];
            if (rule == null
                || !rule.ValidRoutes
                || !rule.ValidTransition
                || !rule.HasValidTarget
                || !rule.HasAction
                || (rule.VolumePercent is decimal level && !VolumePercent.IsValidLevel(level)))
            {
                firstInvalidIndex = index;
                break;
            }

            string key = rule.NormalizedTargetKey;
            if (!seenTargets.Add(key)
                || (!string.IsNullOrEmpty(normalizedPrimaryKey) && string.Equals(key, normalizedPrimaryKey, StringComparison.OrdinalIgnoreCase)))
            {
                firstDuplicateIndex ??= index;
            }
        }

        if (limitExceeded)
        {
            return new RoutineAppAudioRulesValidationResult(
                IsValid: false,
                FailureKind: RoutineAppAudioRulesFailureKind.LimitExceeded,
                FirstInvalidRuleIndex: firstInvalidIndex,
                FirstDuplicateRuleIndex: firstDuplicateIndex,
                LimitExceeded: true);
        }

        if (firstInvalidIndex.HasValue)
        {
            return new RoutineAppAudioRulesValidationResult(
                IsValid: false,
                FailureKind: RoutineAppAudioRulesFailureKind.InvalidRule,
                FirstInvalidRuleIndex: firstInvalidIndex);
        }

        if (firstDuplicateIndex.HasValue)
        {
            return new RoutineAppAudioRulesValidationResult(
                IsValid: false,
                FailureKind: RoutineAppAudioRulesFailureKind.DuplicateTarget,
                FirstDuplicateRuleIndex: firstDuplicateIndex);
        }

        return new RoutineAppAudioRulesValidationResult(IsValid: true);
    }

    internal static void AddReadinessActionChecks(AudioRoutine routine, List<RoutineReadinessItem> checks)
    {
        if (!routine.HasExecutionTarget)
        {
            checks.Add(new("actions", "blocked", "routine-has-no-targets", "The routine has no configured actions."));
        }

        if (routine.RouteToApplication
            && string.IsNullOrWhiteSpace(routine.OutputDeviceId)
            && string.IsNullOrWhiteSpace(routine.InputDeviceId)
            && !routine.HasAppAudioTarget)
        {
            checks.Add(new("actions", "blocked", "routine-app-audio-only-missing-target",
                "Application audio routing requires an output device, input device, or app audio target.", routine.TargetAppPath));
        }

        if (routine.ValidateCommunicationsTargetsMessage() is { } communicationsError)
        {
            checks.Add(new("actions", "blocked", "routine-invalid-communications", LocalizationService.English.Format(communicationsError))
            {
                UiMessage = communicationsError,
            });
        }

        if (HasUndefinedMuteAction(routine))
        {
            checks.Add(new("actions", "blocked", "routine-invalid-mute", "The routine contains an unknown mute action."));
        }

        RoutineAppAudioRulesValidationResult appRulesValidation = ValidateAppAudioRules(routine.AppAudioRules, GetPrimaryAppAudioTargetKey(routine));
        if (!appRulesValidation.IsValid)
        {
            switch (appRulesValidation.FailureKind)
            {
                case RoutineAppAudioRulesFailureKind.LimitExceeded:
                    checks.Add(new("actions", "blocked", "routine-invalid-app-audio-rules", $"The routine exceeds the limit of {AudioRoutine.MaxAppAudioRules} per-app audio rules."));
                    break;
                case RoutineAppAudioRulesFailureKind.InvalidRule:
                    checks.Add(new("actions", "blocked", "routine-invalid-app-audio-rules", "The routine has an incomplete or invalid per-app audio rule."));
                    break;
                case RoutineAppAudioRulesFailureKind.DuplicateTarget:
                    checks.Add(new("actions", "blocked", "routine-duplicate-app-audio-rules", "The routine targets the same application more than once in per-app audio rules."));
                    break;
            }
        }

        if (HasUndefinedInputMonitoringAction(routine))
        {
            checks.Add(new("actions", "blocked", "routine-invalid-input-monitoring", "The routine contains an unknown input monitoring action."));
        }
    }

    internal static void AddDiagnostics(IReadOnlyList<AudioRoutine> routines, List<SettingsDiagnostic> warnings)
    {
        for (int index = 0; index < routines.Count; index++)
        {
            AudioRoutine routine = routines[index];
            if (RoutineHotkeyGroups.ValidateMessage(routine, routines) is { } groupError)
            {
                warnings.Add(new SettingsDiagnostic($"invalid-routine-cycle-group-{index}", LocalizationService.English.Format(groupError), "Choose one hotkey for all members of the group, or leave the group blank.")
                {
                    IsBlocking = true,
                    UiMessage = groupError,
                    UiSuggestedAction = new("Validation_RoutineGroupGuidance"),
                });
            }

            LocalizedText? triggerError = routine.ValidateTriggersMessage();
            if (triggerError != null)
            {
                warnings.Add(new SettingsDiagnostic($"invalid-routine-triggers-{index}", LocalizationService.English.Format(triggerError), "Edit the routine automatic triggers.")
                {
                    IsBlocking = true,
                    UiMessage = triggerError,
                    UiSuggestedAction = new("Validation_RoutineTriggersGuidance"),
                });
            }
            if (routine.Conditions.ValidateMessage() is { } conditionError)
            {
                var guidance = new LocalizedText("Validation_RoutineConditionsGuidance", index + 1);
                warnings.Add(new SettingsDiagnostic($"invalid-routine-conditions-{index}",
                    LocalizationService.English.Format(conditionError), LocalizationService.English.Format(guidance))
                {
                    // Preserved blocks already prevent execution. Don't stop unrelated
                    // edits or require all affected routines to be repaired at once.
                    IsBlocking = !routine.Conditions.Unreadable.HasValue,
                    UiMessage = conditionError,
                    UiSuggestedAction = guidance,
                });
            }

            string routineLabel = string.IsNullOrWhiteSpace(routine.Name)
                ? $"Routine #{index + 1}"
                : $"Routine '{routine.Name}'";
            var routineText = string.IsNullOrWhiteSpace(routine.Name)
                ? new LocalizedText("Validation_RoutineNumber", index + 1)
                : new LocalizedText("Validation_RoutineName", routine.Name);

            if (string.IsNullOrWhiteSpace(routine.Name))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-name-{index}",
                    Message: $"{routineLabel} must have a name.",
                    SuggestedAction: "Give the routine a name before saving routines.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineNeedsName", routineText),
                    UiSuggestedAction = new("Validation_RoutineNameGuidance"),
                });
            }

            if (routine.Name?.Length > AudioRoutine.MaxNameLength)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-name-{index}",
                    Message: $"Routine name must be {AudioRoutine.MaxNameLength} characters or fewer.",
                    SuggestedAction: "Shorten the routine name before saving routines.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineNameLength", AudioRoutine.MaxNameLength),
                    UiSuggestedAction = new("Validation_RoutineNameLengthGuidance"),
                });
            }

            if (routine.ValidateCommunicationsTargetsMessage() is { } communicationsError)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-communications-{index}",
                    Message: LocalizationService.English.Format(communicationsError),
                    SuggestedAction: "Select a device of the matching kind or leave the target unchanged.")
                {
                    IsBlocking = true,
                    UiMessage = communicationsError,
                    UiSuggestedAction = new("Validation_RoutineCommunicationsGuidance"),
                });
            }

            bool hasOutputTarget = !string.IsNullOrWhiteSpace(routine.OutputDeviceId);
            bool hasInputTarget = !string.IsNullOrWhiteSpace(routine.InputDeviceId);
            if (HasUndefinedMuteAction(routine))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-mute-{index}",
                    Message: $"{routineLabel} contains an unknown mute action.",
                    SuggestedAction: "Choose Unchanged, Mute, or Unmute for each endpoint.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineUnknownMute", routineText),
                    UiSuggestedAction = new("Validation_RoutineMuteGuidance"),
                });
            }

            AddAppAudioRuleDiagnostics(routine, index, routineLabel, routineText, warnings);

            if (HasUndefinedInputMonitoringAction(routine))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-input-monitoring-{index}",
                    Message: $"{routineLabel} contains an unknown input monitoring action.",
                    SuggestedAction: "Choose Unchanged, Enable, or Disable for input monitoring.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineUnknownInputMonitoring", routineText),
                    UiSuggestedAction = new("Validation_RoutineInputMonitoringGuidance"),
                });
            }

            if (!routine.HasExecutionTarget)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-target-{index}",
                    Message: $"{routineLabel} must target at least one output device, input device, volume target, or mute action.",
                    SuggestedAction: "Choose an output device, input device, endpoint volume target, or mute action before saving routines.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineNeedsTarget", routineText),
                    UiSuggestedAction = new("Validation_RoutineTargetGuidance"),
                });
            }

            if (routine.RestorePreviousAudioOnDeactivate && !routine.HasStatefulTriggers)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-stateful-options-{index}",
                    Message: $"{routineLabel} can only restore on exit for stateful triggers.",
                    SuggestedAction: "Use an Application or Steam Big Picture trigger, or turn off restore on exit.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineStatefulRestore", routineText),
                    UiSuggestedAction = new("Validation_RoutineStatefulGuidance"),
                });
            }

            if (routine.RestorePreviousAudioOnDeactivate && !routine.HasExecutionTarget)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-stateful-restore-target-{index}",
                    Message: $"{routineLabel} must change at least one device, volume target, or mute action before restore on exit can apply.",
                    SuggestedAction: "Add an output device, input device, endpoint volume target, or mute action, or turn off restore on exit.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineRestoreTarget", routineText),
                    UiSuggestedAction = new("Validation_RoutineRestoreTargetGuidance"),
                });
            }

            if (routine.TriggerKind == RoutineTriggerKind.Application && routine.Speech?.Source != SpeechSource.Microphone
                && routine.ApplicationTriggerMode != ApplicationTriggerMode.WebsiteActive
                && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(routine.TriggerAppPath))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-trigger-app-path-{index}",
                    Message: $"{routineLabel} must use a full .exe path or packaged app AUMID for Application triggers.",
                    SuggestedAction: "Choose an executable with Browse, pick a packaged app, or enter a full .exe path or packaged app AUMID.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineApplicationPath", routineText),
                    UiSuggestedAction = new("Validation_RoutinePathGuidance"),
                });
            }

            if (routine.TriggerKind == RoutineTriggerKind.Network
                && routine.NetworkTriggerDirection != NetworkTriggerDirection.Disconnect
                && string.IsNullOrWhiteSpace(routine.TriggerNetworkName))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-trigger-network-name-{index}",
                    Message: $"{routineLabel} must specify a network name for network triggers.",
                    SuggestedAction: "Enter the exact network name that should trigger the routine.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineNetworkName", routineText),
                    UiSuggestedAction = new("Validation_RoutineNetworkGuidance"),
                });
            }

            if (routine.RouteToApplication
                && (!(hasOutputTarget || hasInputTarget || routine.HasAppAudioTarget)
                    || !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(routine.TargetAppPath)))
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"invalid-routine-app-audio-only-{index}",
                    Message: $"{routineLabel} requires a target application and at least one output or input device for application routing.",
                    SuggestedAction: "Choose a target executable or packaged app, and an output or input device, or turn off application audio routing.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineRoutingTarget", routineText),
                    UiSuggestedAction = new("Validation_RoutineRoutingGuidance"),
                });
            }

            if (!routine.Enabled || string.IsNullOrWhiteSpace(routine.Hotkey))
            {
                continue;
            }

            HotkeyValidationResult validation = SettingsValidationService.ValidateHotkey(routine.Hotkey);
            if (validation.IsValid)
            {
                continue;
            }

            if (validation.IsReserved)
            {
                warnings.Add(new SettingsDiagnostic(
                    Code: $"reserved-routine-hotkey-{index}",
                    Message: $"{routineLabel} hotkey value '{routine.Hotkey}' uses reserved Windows shortcut '{validation.ReservedShortcutName}'.",
                    SuggestedAction: "Set a different routine hotkey that is not reserved by Windows or the shell.")
                {
                    IsBlocking = true,
                    UiMessage = new("Validation_RoutineReservedShortcut", routineText, routine.Hotkey, validation.ReservedShortcutName),
                    UiSuggestedAction = new("Validation_ReservedShortcutGuidance"),
                });
                continue;
            }

            warnings.Add(new SettingsDiagnostic(
                Code: $"invalid-routine-hotkey-{index}",
                Message: $"{routineLabel} hotkey value '{routine.Hotkey}' is invalid.",
                SuggestedAction: "Set a valid hotkey such as Ctrl+Shift+R.")
            {
                IsBlocking = true,
                UiMessage = new("Validation_RoutineInvalidShortcut", routineText, routine.Hotkey),
                UiSuggestedAction = new("Validation_RoutineShortcutGuidance"),
            });
        }
    }

    private static void AddAppAudioRuleDiagnostics(
        AudioRoutine routine,
        int routineIndex,
        string routineLabel,
        LocalizedText routineText,
        List<SettingsDiagnostic> warnings)
    {
        RoutineAppAudioRulesValidationResult result = ValidateAppAudioRules(routine.AppAudioRules, GetPrimaryAppAudioTargetKey(routine));
        if (result.IsValid)
        {
            return;
        }

        if (result.LimitExceeded)
        {
            warnings.Add(new SettingsDiagnostic(
                Code: $"invalid-routine-app-audio-rules-limit-{routineIndex}",
                Message: $"{routineLabel} exceeds the limit of {AudioRoutine.MaxAppAudioRules} per-app audio rules.",
                SuggestedAction: $"Keep at most {AudioRoutine.MaxAppAudioRules} per-app audio rules on one routine.")
            {
                IsBlocking = true,
                UiMessage = new("Validation_RoutineAppAudioRulesLimit", routineText, AudioRoutine.MaxAppAudioRules),
                UiSuggestedAction = new("Validation_RoutineAppAudioRulesLimitGuidance", AudioRoutine.MaxAppAudioRules),
            });
        }

        if (result.FirstInvalidRuleIndex is int invalidIndex)
        {
            warnings.Add(new SettingsDiagnostic(
                Code: $"invalid-routine-app-audio-rule-{routineIndex}-{invalidIndex}",
                Message: $"{routineLabel} has an incomplete or invalid per-app audio rule.",
                SuggestedAction: "Choose an application and a valid device, volume (0 to 100%) or mute action.")
            {
                IsBlocking = true,
                UiMessage = new("Validation_RoutineAppAudioRuleInvalid", routineText),
                UiSuggestedAction = new("Validation_RoutineAppAudioRuleInvalidGuidance"),
            });
        }
        else if (result.FirstDuplicateRuleIndex is int duplicateIndex)
        {
            warnings.Add(new SettingsDiagnostic(
                Code: $"invalid-routine-app-audio-rule-duplicate-{routineIndex}-{duplicateIndex}",
                Message: $"{routineLabel} targets the same application more than once in per-app audio rules.",
                SuggestedAction: "Keep one audio rule per application in each routine.")
            {
                IsBlocking = true,
                UiMessage = new("Validation_RoutineAppAudioRuleDuplicate", routineText),
                UiSuggestedAction = new("Validation_RoutineAppAudioRuleDuplicateGuidance"),
            });
        }
    }
}
