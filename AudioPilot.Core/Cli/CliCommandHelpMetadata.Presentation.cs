using System.Resources;
using System.Text;
using AudioPilot.Localization;

namespace AudioPilot.Cli;

internal static partial class CliCommandHelpMetadata
{
    internal static string BuildOverviewHelp()
    {
        var help = CliLanguage.Reference;
        var text = new StringBuilder($"AudioPilot CLI\n{help?.GetString("usage") ?? "Usage:"}\n  AudioPilot.Cli.exe <command> [options] [--lang <code>]\n  AudioPilot.Cli.exe help <topic>|all [--lang <code>]\n\n{help?.GetString("topics") ?? "Topics:"}\n");
        foreach (var family in CommandFamilies)
            text.AppendLine($"  {family.Topic,-12} {help?.GetString("summary." + family.Topic) ?? family.Summary}");
        text.AppendLine("\n" + (help?.GetString("examples") ?? "Examples:"));
        text.AppendLine("  AudioPilot.Cli.exe devices list output --json --redact");
        text.AppendLine("  AudioPilot.Cli.exe routine check --all --json --redact");
        text.AppendLine("  AudioPilot.Cli.exe help media --lang en");
        text.AppendLine("\n" + (help?.GetString("notes") ?? "Notes:"));
        AppendNote(text, help?.GetString("help") ?? "Use help all for the complete syntax or help <topic> for examples. In PowerShell, run .\\AudioPilot.Cli.exe from its folder or add that folder to PATH.");
        AppendLanguageHelp(text, help);
        AppendNote(text, help?.GetString("running") ?? "Start AudioPilot before using these commands.");
        AppendNote(text, "show, hide, exit, open, startup open, runtime set/reset, routine pause/resume, audio explain, app explain, app group, mix, target, mute deafen, browser status, watch, media open/cycle/unpin, media seek step/cycle/reset");
        AppendNote(text, help?.GetString("privacy") ?? "Where supported, --json returns structured output and --redact masks sensitive values. JSON alone does not redact them.");
        AppendNote(text, help?.GetString("exit") ?? "Exit codes: 0 success, 1 playback, 2 usage, 3 operation, 4 forwarding, 5 precondition, 6 protocol, 7 runtime, 8 output delivery, 70 internal error, 71/73/74/75 launcher. Check state before retrying a write.");
        return text.ToString().TrimEnd();
    }

    internal static string BuildUsageText(ResourceSet? help)
    {
        var text = new StringBuilder($"AudioPilot CLI\n{help?.GetString("usage") ?? "Usage:"}\n");
        foreach (string line in UsageLines) text.AppendLine($"  {line}");
        text.AppendLine($"  AudioPilot.Cli.exe help [{HelpTopicListForUsage}]");
        text.AppendLine("\n" + (help?.GetString("notes") ?? "Notes:"));
        AppendLanguageHelp(text, help);
        return text.ToString().TrimEnd();
    }

    private static void AppendLanguageHelp(StringBuilder text, ResourceSet? help)
    {
        AppendNote(text, help?.GetString("language") ?? "Append --lang <code> for text output. Redirected text defaults to English. JSON stays unchanged.");
        AppendNote(text, "--lang " + string.Join(", ", LocalizationService.Languages.Select(language => language.Code)));
    }

    private static string BuildHelpText(CommandFamilyHelpMetadata family)
    {
        var help = CliLanguage.Reference;
        var text = new StringBuilder($"AudioPilot CLI - {family.Topic}\n{help?.GetString("summary." + family.Topic) ?? family.Summary}\n\n{help?.GetString("usage") ?? "Usage:"}\n");
        foreach (string line in family.UsageLines) text.AppendLine($"  {line}");
        text.AppendLine("\n" + (help?.GetString("notes") ?? "Notes:"));
        if (help == null)
        {
            foreach (string note in family.Notes) AppendNote(text, note);
        }
        else
        {
            if (family.Topic is "browser" or "mix" or "audio" or "target" or "open" or "watch")
                AppendNote(text, help.GetString("requires")!);
            if (family.Topic != "open")
                AppendNote(text, help.GetString("notes." + family.Topic)!);
            if (family.Topic is "mute" or "volume")
                AppendNote(text, help.GetString("requireRunning")!);
        }
        if (family.Examples is { Length: > 0 })
        {
            text.AppendLine("\n" + (help?.GetString("examples") ?? "Examples:"));
            foreach (string example in family.Examples) text.AppendLine($"  {example}");
        }
        return text.ToString().TrimEnd();
    }

    private static void AppendNote(StringBuilder text, string note)
    {
        const int contentWidth = 96;
        string indent = "  - ";
        while (note.Length > contentWidth)
        {
            int boundary = note.LastIndexOf(' ', contentWidth);
            if (boundary <= 0) break;
            text.AppendLine(indent + note[..boundary]);
            indent = "    ";
            note = note[(boundary + 1)..];
        }
        text.AppendLine(indent + note);
    }
}
