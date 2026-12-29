using System.Text.RegularExpressions;

namespace AudioPilot.Localization;

/// <summary>Projects existing app messages for the UI while keeping the text used by logs and automation stable.</summary>
internal static partial class AppMessages
{
    public static string Translate(string message, LocalizationService localization)
    {
        if (message.Length == 0) return message;
        if (!message.Contains('\n', StringComparison.Ordinal)) return TranslateLine(message, localization);
        return string.Join('\n', message.Split('\n').Select(line =>
        {
            bool crlf = line.EndsWith('\r');
            return crlf ? TranslateLine(line[..^1], localization) + "\r" : TranslateLine(line, localization);
        }));
    }

    internal static bool CanTranslateOverlayHeading(string heading) => FindKey(heading) != null
        || heading.StartsWith("Input monitoring could not be changed (", StringComparison.Ordinal)
        || heading.StartsWith("Output volume ", StringComparison.Ordinal)
        || heading.StartsWith("Input volume ", StringComparison.Ordinal)
        || heading.StartsWith("App volume: ", StringComparison.Ordinal)
        || heading.StartsWith("Reconnecting input device (attempt ", StringComparison.Ordinal)
        || heading.StartsWith("Reconnecting output device (attempt ", StringComparison.Ordinal);

    private static string TranslateLine(string line, LocalizationService localization)
    {
        if (FindKey(line) is { } exact) return localization[exact];
        if (TryTranslateBuiltInHotkeyLabel(line, localization) is { } hotkeyLabel) return hotkeyLabel;
        if (line.StartsWith("Conflicting actions: ", StringComparison.Ordinal)
            && line.EndsWith(". Choose a different hotkey.", StringComparison.Ordinal))
        {
            string rawActions = line["Conflicting actions: ".Length..^". Choose a different hotkey.".Length];
            string translatedActions = string.Join(", ", rawActions.Split(", ").Select(action => TranslateLine(action, localization)));
            return localization.FormatKey("Message_ConflictingActions0ChooseADifferentHotkey", translatedActions);
        }
        if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("• ", StringComparison.Ordinal))
            return line[..2] + TranslateLine(line[2..], localization);
        if (line.StartsWith("  Imported: ", StringComparison.Ordinal))
            return "  " + TranslateLine(line[2..], localization);
        if (line.StartsWith("Unsaved: ", StringComparison.Ordinal) && line.EndsWith('.'))
        {
            string labels = line["Unsaved: ".Length..^1];
            int moreIndex = labels.LastIndexOf(", and ", StringComparison.Ordinal);
            string more = string.Empty;
            int countStart = moreIndex + ", and ".Length;
            int countEnd = labels.Length - " more".Length;
            if (moreIndex >= 0 && countStart < countEnd && labels.EndsWith(" more", StringComparison.Ordinal) &&
                int.TryParse(labels.AsSpan(countStart, countEnd - countStart), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count))
            {
                more = localization.FormatKey("Message_MoreSettingsChanges", count);
                labels = labels[..moreIndex];
            }
            return localization.FormatKey("Message_UnsavedChangesList",
                string.Join(", ", labels.Split(", ").Select(label => TranslateLine(label, localization))) + more);
        }
        if (line.StartsWith("Routine disabled. Next scheduled trigger:", StringComparison.Ordinal)
            || line.StartsWith("Routine disabled. Current schedule ends at ", StringComparison.Ordinal))
            return localization.FormatKey("Message_SchedulePrefix", TranslateLine("Routine disabled.", localization), TranslateLine(line["Routine disabled. ".Length..], localization));
        if (line.StartsWith("Automatic routines paused. Next scheduled trigger:", StringComparison.Ordinal)
            || line.StartsWith("Automatic routines paused. Current schedule ends at ", StringComparison.Ordinal))
            return localization.FormatKey("Message_SchedulePrefix", TranslateLine("Automatic routines paused.", localization), TranslateLine(line["Automatic routines paused. ".Length..], localization));
        if (line.StartsWith("Enabled, ", StringComparison.Ordinal))
            return localization["Routine_Enabled"] + ", " + TranslateLine(line["Enabled, ".Length..], localization);
        if (line.StartsWith("Disabled, ", StringComparison.Ordinal))
            return localization["Routine_Disabled"] + ", " + TranslateLine(line["Disabled, ".Length..], localization);

        foreach (var pattern in Patterns)
            if (pattern.TryTranslate(line, localization) is { } text) return text;
        return line;
    }

    private static string? TryTranslateBuiltInHotkeyLabel(string label, LocalizationService localization)
    {
        if (localization.EffectiveLanguage == "en")
        {
            return null;
        }

        if (label.StartsWith("App ", StringComparison.Ordinal) && label.IndexOf(' ', 4) is > 4 and var space && int.TryParse(label.AsSpan(4, space - 4), out int row))
        {
            string? key = label[(space + 1)..] switch
            {
                "volume up" => "Ui_VolumeUp",
                "volume down" => "Ui_VolumeDown",
                "mute" => "Ui_ToggleMute",
                _ => null,
            };
            if (key != null) return $"{localization["Ui_App"]} {row} · {localization[key].TrimEnd(':', '：', ' ')}";
        }

        foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
        {
            if (string.Equals(descriptor.DiagnosticActionName, label, StringComparison.Ordinal)
                || string.Equals(descriptor.ConflictLabel, label, StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(descriptor.SearchLabelUiKey))
                {
                    string localized = localization[descriptor.SearchLabelUiKey];
                    return descriptor.TrimSearchLabelColon ? localized.TrimEnd(':', '：', ' ') : localized;
                }

                return localization[descriptor.ValidationUiKey];
            }
        }

        return null;
    }

    private sealed partial class MessagePattern(string resource, int localizedArguments, string? sourceFormat = null)
    {
        private readonly string _prefix = LocalizationService.English[resource].Split('{', 2)[0];
        private readonly string _suffix = ExtractSuffix(LocalizationService.English[resource]);
        private readonly string? _sourcePrefix = sourceFormat?.Split('{', 2)[0];
        private readonly string? _sourceSuffix = sourceFormat == null ? null : ExtractSuffix(sourceFormat);
        private readonly Lazy<Regex> _matcher = new(() => new Regex(
            @"\A(?:" + Pattern(LocalizationService.English[resource])
            + (sourceFormat == null ? string.Empty : "|" + Pattern(sourceFormat)) + @")\z",
            RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking));

        public string? TryTranslate(string message, LocalizationService localization)
        {
            bool matchesPrimary = message.StartsWith(_prefix, StringComparison.Ordinal)
                && (_suffix.Length == 0 || message.EndsWith(_suffix, StringComparison.Ordinal));
            bool matchesSource = _sourcePrefix != null
                && message.StartsWith(_sourcePrefix, StringComparison.Ordinal)
                && (string.IsNullOrEmpty(_sourceSuffix) || message.EndsWith(_sourceSuffix, StringComparison.Ordinal));
            if (!matchesPrimary && !matchesSource) return null;
            // UI wording may differ from the stable diagnostic source, including in English.
            if (localization.EffectiveLanguage == "en" && localizedArguments == 0 && sourceFormat == null) return null;
            Match match = _matcher.Value.Match(message);
            if (!match.Success) return null;
            var arguments = new object?[match.Groups.Count - 1];
            for (int index = 0; index < arguments.Length; index++)
            {
                string value = match.Groups[$"arg{index}"].Value;
                arguments[index] = (localizedArguments & (1 << index)) != 0 ? TranslateLine(value, localization) : value;
            }
            return localization.FormatKey(resource, arguments);
        }

        private static string ExtractSuffix(string format)
        {
            int lastBrace = format.LastIndexOf('}');
            return lastBrace >= 0 && lastBrace + 1 < format.Length ? format[(lastBrace + 1)..] : string.Empty;
        }

        private static string Pattern(string format) => FormatPlaceholderRegex().Replace(Regex.Escape(format), @"(?<arg$1>.+?)");

        [GeneratedRegex(@"\\\{([0-9]+)}")]
        private static partial Regex FormatPlaceholderRegex();
    }
}
