using AudioPilot.Localization;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal sealed record ReadinessCheckRow(string Status,
    Func<LocalizationService, string> DescriptionPresentation, string? Area = null, string? Code = null)
{
    public RoutineIndicator Indicator => Status switch
    {
        "ready" => RoutineIndicator.Succeeded,
        "blocked" => RoutineIndicator.Failed,
        "waiting" => RoutineIndicator.Waiting,
        "preview" or "preview-heading" => RoutineIndicator.None,
        _ => RoutineIndicator.Warning,
    };

    public (RoutineEditorSection Section, string Field)? Destination => Status is "blocked" or "unknown" or "waiting" ? Area switch
    {
        "enabled" => (RoutineEditorSection.Actions, "Enabled"),
        "actions" when Code == "routine-invalid-communications" => (RoutineEditorSection.Actions, "Communications"),
        "actions" when Code is "routine-invalid-app-audio-rules" or "routine-duplicate-app-audio-rules"
            => (RoutineEditorSection.Actions, "AppAudioRules"),
        "actions" when Code == "routine-invalid-input-monitoring" => (RoutineEditorSection.Actions, "InputMonitoring"),
        "actions" when Code == "routine-invalid-mute" => (RoutineEditorSection.Actions, "OutputMute"),
        "actions" when Code is "routine-has-no-targets" or "routine-app-audio-only-missing-target"
            => (RoutineEditorSection.Actions, "OutputDevice"),
        "requirements" => (RoutineEditorSection.Conditions, "Requirements"),
        "output" => (RoutineEditorSection.Actions, "OutputDevice"),
        "input" => (RoutineEditorSection.Actions, "InputDevice"),
        "communications-output" => (RoutineEditorSection.Actions, "Communications"),
        "communications-input" => (RoutineEditorSection.Actions, "CommunicationsInput"),
        "output-mute" => (RoutineEditorSection.Actions, "OutputMute"),
        "input-mute" => (RoutineEditorSection.Actions, "InputMute"),
        "input-monitoring-output" or "input-monitoring-default-input" or "input-monitoring-default-output"
            => (RoutineEditorSection.Actions, "InputMonitoring"),
        "application-routing" => (RoutineEditorSection.Actions, "TargetApp"),
        "app-route" => (RoutineEditorSection.Actions, "AppAudioRules"),
        "time" => (RoutineEditorSection.Conditions, "TimeCondition"),
        "required-device" => (RoutineEditorSection.Conditions, "RequiredFirstDevice"),
        "required-second-device" => (RoutineEditorSection.Conditions, "RequiredSecondDevice"),
        "required-output-mute" => (RoutineEditorSection.Conditions, "DefaultOutputMute"),
        "required-input-mute" => (RoutineEditorSection.Conditions, "DefaultInputMute"),
        "required-obs" => (RoutineEditorSection.Conditions, "RequiredObs"),
        "required-website" => (RoutineEditorSection.Conditions, "RequiredWebsite"),
        "required-power" => (RoutineEditorSection.Conditions, "RequiredPower"),
        "required-activity" => (RoutineEditorSection.Conditions, "RequiredActivity"),
        "required-app" => (RoutineEditorSection.Conditions, "RequiredApplication"),
        "required-network" => (RoutineEditorSection.Conditions, "RequiredNetwork"),
        _ => null,
    } : null;

    public bool CanNavigate => Destination.HasValue;
}

/// <summary>Projects the same completed check into the editor's full and compact lists.</summary>
internal sealed record RoutineReadinessPresentation(
    LocalizedText Heading,
    IReadOnlyList<ReadinessCheckRow> Rows,
    IReadOnlyList<ReadinessCheckRow>? CompactRows)
{
    internal static RoutineReadinessPresentation Create(RoutineReadinessResult result)
    {
        int previewCount = result.Changes.Count == 0 ? 0 : result.Changes.Count + 1;
        var rows = new List<ReadinessCheckRow>(result.Checks.Count + previewCount);
        // Ready routines already include the preview in the compact text summary.
        List<ReadinessCheckRow>? compactRows = result.Ready ? null : [];
        foreach (var check in result.Checks)
        {
            var row = new ReadinessCheckRow(check.Status, check.FormatForUi, check.Area, check.Code);
            rows.Add(row);
            if (check.ShowInSummary) compactRows?.Add(row);
        }

        if (previewCount > 0)
        {
            AddPreview(new("preview-heading", static loc => loc["RoutinePreview_Heading"]));
            foreach (var change in result.Changes)
                AddPreview(new("preview", change.Format));
        }

        return new(new(result.HeadingKey), rows, compactRows);

        void AddPreview(ReadinessCheckRow row)
        {
            rows.Add(row);
            compactRows?.Add(row);
        }
    }
}
