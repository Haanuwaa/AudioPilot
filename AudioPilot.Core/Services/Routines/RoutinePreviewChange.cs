using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Services.Routines;

/// <summary>Display values only. No process, endpoint or session identifiers cross this boundary.</summary>
internal sealed record RoutinePreviewChange(string Area, string? Target, object? Before, object? After, string Status,
    int FadeMilliseconds = 0, string? Role = null, bool WasDefault = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UsesDefault = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ReturnFadeMilliseconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? MaximumPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? DuckPercent = null)
{
    internal RoutinePreviewChange Redact() => this with
    {
        Target = Target == null ? null : "<redacted>",
        Before = Before is string ? "<redacted>" : Before,
        After = After is string ? "<redacted>" : After,
    };

    internal string Format(LocalizationService localization)
    {
        string label = localization[Area switch
        {
            "output" => "RoutinePreview_Output",
            "input" => "RoutinePreview_Input",
            "communications-output" => "RoutinePreview_CommsOutput",
            "communications-input" => "RoutinePreview_CommsInput",
            "output-volume" => "RoutinePreview_OutputVolume",
            "input-volume" => "RoutinePreview_InputVolume",
            "output-mute" => "RoutinePreview_OutputMute",
            "input-mute" => "RoutinePreview_InputMute",
            "input-monitoring" => "RoutinePreview_Monitor",
            "input-monitoring-output" => "RoutinePreview_MonitorOutput",
            "app-volume" => "RoutinePreview_AppVolume",
            "app-mute" => "RoutinePreview_AppMute",
            _ => "RoutinePreview_App",
        }];
        if (Role != null) label += $" · {localization[Role == "console" ? "RoutinePreview_Console" : "RoutinePreview_Media"]}";
        if (!string.IsNullOrWhiteSpace(Target)) label += $" · {Target}";
        if (MaximumPercent is decimal maximum) label += $" · {localization["Routine_LowerToAtMost"]} {maximum:0.#}%";
        if (DuckPercent is decimal duck) label += $" · −{duck:0.#}%";
        if (Status == "skipped") return $"{label} · {localization["RoutinePreview_Skipped"]}";
        if (Status == "waiting") return $"{label} · {localization["RoutinePreview_Waiting"]}";
        if (Status == "overlap") return $"{label} · {localization["RoutinePreview_Overlap"]}";
        if (Area == "app" || (MaximumPercent.HasValue && Status == "unknown")) return $"{label} · {localization["RoutinePreview_Unknown"]}";
        string after = UsesDefault ? localization["RoutinePreview_Default"] : Value(After);
        string transition = Status == "unchanged"
            ? $"{after} ({localization["RoutinePreview_Unchanged"]})"
            : localization.FormatTransition(WasDefault ? localization["RoutinePreview_Default"] : Value(Before), after);
        if (ReturnFadeMilliseconds is int restore) transition += $" · {FadeMilliseconds} → {restore} ms";
        else if (FadeMilliseconds > 0) transition += $" · {FadeMilliseconds} ms";
        return $"{label} · {transition}";

        string Value(object? value) => value switch
        {
            string name when !string.IsNullOrWhiteSpace(name) => name,
            bool enabled => localization[enabled ? "RoutinePreview_On" : "RoutinePreview_Off"],
            decimal volume => $"{volume:0.##}%",
            _ => localization["RoutinePreview_Unknown"],
        };
    }
}
