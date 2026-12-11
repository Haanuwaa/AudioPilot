using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Configuration;

internal readonly record struct SettingsCommitValidationResult(
    bool HasBlockingIssues,
    IReadOnlyList<string> BlockingMessages)
{
    internal Func<LocalizationService, string>? MessagePresentation { get; init; }
}

/// <summary>
/// Pure settings commit validation, duplicate hotkey detection, and routine cloning helpers
/// shared across GUI ViewModels, headless CLI, and coordinators without WPF coupling.
/// </summary>
internal static class SettingsCommitValidator
{
    internal static List<AudioRoutine> CloneRoutines(IEnumerable<AudioRoutine>? routines)
    {
        if (routines == null)
        {
            return [];
        }

        var cloned = new List<AudioRoutine>();
        int displayOrder = 1;
        foreach (AudioRoutine? routine in routines)
        {
            if (routine == null)
            {
                continue;
            }

            AudioRoutine clone = routine.Clone();
            clone.DisplayOrder = displayOrder++;
            cloned.Add(clone);
        }

        return cloned;
    }

    internal static IEnumerable<(int Id, string Label, string? Hotkey)> GetGlobalBindings(Settings settings, bool switchOnly = false)
    {
        foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
        {
            if (switchOnly && descriptor.Category != HotkeyCategory.Switch)
            {
                continue;
            }

            yield return (descriptor.Id, descriptor.ConflictLabel, descriptor.GetEffectiveBinding(settings));
        }
    }

    internal static SettingsCommitValidationResult Validate(Settings candidate)
    {
        var blocking = new List<string>();
        var displayIssues = new List<SettingsDiagnostic>();

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(
            candidate,
            activeOutputDevices: null,
            activeInputDevices: null,
            includeDeviceAvailability: false);

        foreach (SettingsDiagnostic warning in diagnostics.Warnings)
        {
            if (warning.IsBlocking)
            {
                blocking.Add($"- {warning.Message}");
                displayIssues.Add(warning);
            }
        }

        foreach (string duplicate in BuildDuplicateHotkeyConflicts(candidate))
        {
            blocking.Add($"- Duplicate hotkey: {duplicate}");
            displayIssues.Add(new("duplicate-hotkey", $"Duplicate hotkey: {duplicate}", string.Empty)
            {
                IsBlocking = true,
                UiMessage = new("Validation_DuplicateShortcut", duplicate),
            });
        }

        return new SettingsCommitValidationResult(
            HasBlockingIssues: blocking.Count > 0,
            BlockingMessages: blocking)
        {
            MessagePresentation = language => string.Join("\n", displayIssues.Select(issue => "- " +
                (issue.UiMessage == null ? AppMessages.Translate(issue.Message, language) : language.Format(issue.UiMessage)))),
        };
    }

    internal static bool TryValidateConfigMutation(Settings previous, Settings candidate, out string? error)
    {
        return TryValidateIntroducedBlockingIssues(previous, candidate, "Invalid config change", out error);
    }

    internal static bool TryValidateRoutineStateMutation(Settings previous, Settings candidate, out string? error)
    {
        return TryValidateIntroducedBlockingIssues(previous, candidate, "Cannot enable routine", out error);
    }

    private static bool TryValidateIntroducedBlockingIssues(Settings previous, Settings candidate, string header, out string? error)
    {
        SettingsCommitValidationResult candidateValidation = Validate(candidate);
        if (!candidateValidation.HasBlockingIssues)
        {
            error = null;
            return true;
        }

        SettingsCommitValidationResult previousValidation = Validate(previous);
        var previousNonDuplicateMessages = new HashSet<string>(
            previousValidation.BlockingMessages.Where(static message => !message.StartsWith("- Duplicate hotkey: ", StringComparison.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);

        var introducedIssues = new List<string>();
        foreach (string message in candidateValidation.BlockingMessages)
        {
            if (message.StartsWith("- Duplicate hotkey: ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!previousNonDuplicateMessages.Contains(message))
            {
                introducedIssues.Add(message);
            }
        }

        Dictionary<string, List<string>> previousDuplicates = BuildDuplicateHotkeyLabels(previous);
        Dictionary<string, List<string>> candidateDuplicates = BuildDuplicateHotkeyLabels(candidate);
        foreach (string hotkey in candidateDuplicates.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            List<string> candidateLabels = candidateDuplicates[hotkey];
            bool isIntroduced = !previousDuplicates.TryGetValue(hotkey, out List<string>? previousLabels)
                || candidateLabels.Any(label => !previousLabels.Contains(label, StringComparer.OrdinalIgnoreCase));
            if (isIntroduced)
            {
                introducedIssues.Add($"- Duplicate hotkey: {hotkey} ({string.Join(", ", candidateLabels)})");
            }
        }

        if (introducedIssues.Count == 0)
        {
            error = null;
            return true;
        }

        error = $"{header}:{Environment.NewLine}{string.Join(Environment.NewLine, introducedIssues)}";
        return false;
    }

    internal static List<string> BuildDuplicateHotkeyConflicts(Settings settings) => [.. BuildDuplicateHotkeyLabels(settings)
        .Select(entry => $"{entry.Key} ({string.Join(", ", entry.Value)})")
        .Order(StringComparer.OrdinalIgnoreCase)];

    internal static Dictionary<string, List<string>> BuildDuplicateHotkeyLabels(Settings settings)
    {
        List<(string Label, string Hotkey)> assignments = [];

        void Add(string label, string? rawHotkey)
        {
            if (!TryNormalizeHotkey(rawHotkey, out string normalized) || string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            assignments.Add((label, normalized));
        }

        foreach (var (_, label, hotkey) in GetGlobalBindings(settings))
        {
            Add(label, hotkey);
        }

        List<(string Label, string Hotkey)> routineAssignments = [];
        foreach (AudioRoutine routine in RoutineHotkeyGroups.Representatives(settings.Routines.Items))
        {
            if (!TryNormalizeHotkey(routine.Hotkey, out string normalized) || string.IsNullOrWhiteSpace(normalized))
            {
                continue;
            }

            string label = string.IsNullOrWhiteSpace(routine.Name)
                ? "Routine"
                : $"Routine: {routine.Name}";
            routineAssignments.Add((label, normalized));
        }

        var labelsByHotkey = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < assignments.Count; index++)
        {
            var (label, hotkey) = assignments[index];
            if (!labelsByHotkey.TryGetValue(hotkey, out var labels))
            {
                labels = [];
                labelsByHotkey[hotkey] = labels;
            }

            labels.Add(label);
        }

        foreach (var (_, hotkey) in routineAssignments)
        {
            if (!labelsByHotkey.TryGetValue(hotkey, out var labels))
            {
                labels = [];
                labelsByHotkey[hotkey] = labels;
            }
        }

        List<(string Label, MidiContinuousControl Control)> midiVolumeCcAssignments = [];
        List<MidiVolumeMapping>? midiVolumeControls = settings.Hotkeys?.Volume?.MidiControls;
        if (midiVolumeControls != null)
        {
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
                    string volumeLabel = string.IsNullOrWhiteSpace(mapping.Name)
                        ? $"MIDI volume control #{i + 1}"
                        : $"MIDI volume control: {mapping.Name}";
                    midiVolumeCcAssignments.Add((volumeLabel, parsed));
                }
            }
        }

        var conflicts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in labelsByHotkey)
        {
            bool hasBuiltInConflict = entry.Value.Count > 1;
            int routineConflictCount = routineAssignments.Count(routine => string.Equals(routine.Hotkey, entry.Key, StringComparison.OrdinalIgnoreCase));
            bool hasRoutineConflict = routineConflictCount > 0;
            bool hasDuplicateRoutineConflict = routineConflictCount > 1;

            List<string>? midiVolumeConflictLabels = null;
            if (midiVolumeCcAssignments.Count > 0
                && HotkeySyntax.Parse(entry.Key) is { MainInput: { Kind: HotkeyMainInputKind.Midi, MidiTrigger: { Kind: MidiTriggerKind.ControlChange } parsedTrigger } })
            {
                foreach ((string volumeLabel, MidiContinuousControl volumeControl) in midiVolumeCcAssignments)
                {
                    if (volumeControl.Number == parsedTrigger.Number
                        && (volumeControl.IsAnyChannel || parsedTrigger.IsAnyChannel || volumeControl.Channel == parsedTrigger.Channel))
                    {
                        midiVolumeConflictLabels ??= [];
                        midiVolumeConflictLabels.Add(volumeLabel);
                    }
                }
            }

            bool hasMidiVolumeConflict = midiVolumeConflictLabels != null && midiVolumeConflictLabels.Count > 0;
            if (!hasBuiltInConflict && !hasDuplicateRoutineConflict && !(entry.Value.Count > 0 && hasRoutineConflict) && !hasMidiVolumeConflict)
            {
                continue;
            }

            List<string> labels = [.. entry.Value];
            labels.AddRange(routineAssignments
                .Where(routine => string.Equals(routine.Hotkey, entry.Key, StringComparison.OrdinalIgnoreCase))
                .Select(static routine => routine.Label));
            if (midiVolumeConflictLabels != null)
            {
                labels.AddRange(midiVolumeConflictLabels);
            }

            if (labels.Count <= 1)
            {
                continue;
            }

            conflicts.Add(entry.Key, labels);
        }

        return conflicts;
    }

    internal static bool TryNormalizeHotkey(string? rawHotkey, out string normalized) =>
        HotkeySyntax.TryNormalize(rawHotkey, out normalized, canonicalModifierOrder: true);
}
