namespace AudioPilot.Cli;

internal static partial class CliMessages
{
    private static string? ParseMessage(string text)
    {
        if (text.StartsWith("Use: ", StringComparison.Ordinal))
        {
            if (text.StartsWith("Use: app route list ", StringComparison.Ordinal))
                return $"{Usage}: app route list output|input [--include-idle] [--voicemeeter]; "
                    + "app route get|set|clear output|input --pid <id>|--process <name>. "
                    + "get: [--explain [--role communications|multimedia|console] [--voicemeeter]]. "
                    + $"set: --device <name> / --device-id <id>. {MoreHelp("help app")}";
            if (text.StartsWith("Use: app group list", StringComparison.Ordinal))
                return $"{Usage}: app group list|get <group>|adjust <group> <delta>|mute <group> on|off|toggle. <group> = {Ui["Groups_Name"]} / id:<group-id>. {MoreHelp("help app")}";
            if (text.EndsWith(". See help app.", StringComparison.Ordinal)) return $"{Usage}: {text[5..^". See help app.".Length]}. {MoreHelp("help app")}";
            return $"{Usage}: {text[5..]}";
        }

        // Literal arguments may contain "Use:" or quotes. Split only the final usage suffix;
        // never run substitutions inside a quoted value or read raw argv after redaction.
        const string marker = " Use: ";
        int usageAt = text.LastIndexOf(marker, StringComparison.Ordinal);
        string issue = usageAt < 0 ? text : text[..usageAt];
        string? explanation = ParseIssue(issue);
        return explanation == null || usageAt < 0 ? explanation : $"{explanation} {Usage}: {text[(usageAt + marker.Length)..]}";
    }

    private static string? ParseIssue(string text)
    {
        if (text.StartsWith("Unknown ", StringComparison.Ordinal) && text.IndexOf('\'') > 8)
        {
            int first = text.IndexOf('\'');
            string subject = text[8..first].TrimEnd(' ', ':');
            string? label = subject switch
            {
                "command" => UnknownCommand,
                "help topic" => $"{UnknownCommand} (help)",
                "config key" or "runtime key" or "key" => subject == "key" ? UnknownKey : $"{UnknownKey} ({subject.Split(' ')[0]})",
                "window option" or "flag" or "switch flag" or "wait flag" or "export flag" => UnknownOption,
                "completion shell" or "startup mode" or "mute mode" or "mute target" or "volume target" or
                "switch target" or "devices target" or "cycle target" => $"{Invalid} ({subject.Split(' ')[0]})",
                "config command" or "runtime command" or "cycle command" or "devices command" or "diagnostics command" or
                "listen command" or "media command" or "network command" or "routine command" or "volume command" => $"{UnknownCommand} ({subject[..^8]})",
                _ => null,
            };
            if (label == null) return null;
            string value = text[first..];
            const string suggest = "'. Did you mean '";
            int at = value.LastIndexOf(suggest, StringComparison.Ordinal);
            if (at > 0 && value.EndsWith("'?", StringComparison.Ordinal))
                return $"{label}: {value[..(at + 1)]}. {Suggest}: {value[(at + suggest.Length - 1)..^1]}.";
            if (value.EndsWith("' for diagnostics history.", StringComparison.Ordinal))
                return $"diagnostics history: {label}: {value[..^" for diagnostics history.".Length]}";
            return $"{label}: {value}";
        }

        if (Between(text, "Duplicate --", " flag.") is { } option) return $"{Duplicate}: --{option}.";
        if (Between(text, "Repeated option: '", "'.") is { } repeated) return $"{Duplicate}: '{repeated}'.";
        if (Between(text, "Too many arguments for ", " command.") is { } command) return $"{Extra}: {command}.";
        if (Between(text, "Missing ", ".") is { } missing)
        {
            if (missing == "command") return MissingCommand;
            string? item = missing switch
            {
                "config key" or "runtime key" => "<key>",
                "config value" or "runtime value" => "<value>",
                "cycle device id" or "wait device id" or "cycle reorder device ids" => "<device-id>",
                "device selector" or "cycle device selector" => "<device>",
                "device search query" or "search query" => "<query>",
                "routine selector" => "<routine>",
                "listen mode" => "toggle|on|off",
                "operation id for diagnostics history-detail" or "diagnostics history operation id" => "<opId>",
                "device ID for --device-id" => "--device-id <id>",
                "device ID for --require-current" => "--require-current <id>",
                "device ID for --wait-for-device" or "--wait-for-device <id> for wait command" => "--wait-for-device <id>",
                "device name for --device" => "--device <name>",
                "volume adjustment" => "<delta>",
                "volume percent" => "<percent>",
                "volume cap value (1-100 or off)" => "1–100 / off",
                "stereo balance value (-100 to 100 or center)" => "-100…100 / center",
                "completion shell" => "<shell>",
                _ when missing.StartsWith("value for --", StringComparison.Ordinal) => missing["value for ".Length..],
                _ when missing.EndsWith(" path", StringComparison.Ordinal) => "<path>",
                _ when missing.EndsWith(" command", StringComparison.Ordinal) || missing.EndsWith(" arguments", StringComparison.Ordinal)
                    || missing.EndsWith(" target", StringComparison.Ordinal) || missing == "startup mode" => missing.Split(' ')[0],
                _ => null,
            };
            return item == null ? null : $"{Missing}: {item}.";
        }

        if (Between(text, "Invalid command. See help ", ".") is { } topic) return $"{BadCommand}. {MoreHelp($"help {topic}")}";
        if (Between(text, "Invalid timeout value. Use milliseconds (0 to ", ").") is { } timeout && Number(timeout))
            return $"{Invalid}: --timeout. {Allowed}: 0–{timeout} ms.";
        if (text.StartsWith("Invalid --lang. Use one of: ", StringComparison.Ordinal))
            return $"{Invalid}: --lang. {Allowed}: {text["Invalid --lang. Use one of: ".Length..]}";
        if (Between(text, "", " requires an integer in physical pixels.") is { } pixels) return $"{pixels}: {Integer} (px).";
        // Windows argument exceptions may append a localized parameter name.
        if (text.StartsWith("Provide at least one position or size option.", StringComparison.Ordinal))
            return $"{Missing}: --x / --y / --width / --height.";
        if (text.StartsWith("Coordinates must be between -1000000 and 1000000 pixels.", StringComparison.Ordinal))
            return $"{Invalid}: --x / --y. {Integer}: -1000000…1000000 px.";
        if (text.StartsWith("Dimensions must be between 1 and 32768 pixels.", StringComparison.Ordinal))
            return $"{Invalid}: --width / --height. {Integer}: 1–32768 px.";
        if (Between(text, "Invalid ", ".") is { } field)
        {
            int integer = field.IndexOf(". Use an integer between ", StringComparison.Ordinal);
            if (integer < 0) integer = field.IndexOf(". Use a whole number between ", StringComparison.Ordinal);
            if (integer > 0)
            {
                string[] bounds = field[(field.IndexOf(" between ", integer, StringComparison.Ordinal) + 9)..].Split(" and ");
                if (bounds.Length == 2 && Number(bounds[0]) && Number(bounds[1]))
                    return $"{Invalid}. {Integer}: {bounds[0]}…{bounds[1]}.";
            }
        }
        if (text.StartsWith("Invalid stereo balance '", StringComparison.Ordinal)) return $"{Invalid}. {Integer}: -100…100 / center.";
        if (text.StartsWith("Invalid volume cap '", StringComparison.Ordinal)) return $"{Invalid}. {Allowed}: 1.0–100.0 / off.";
        if (text.StartsWith("Invalid time zone '", StringComparison.Ordinal)) return $"{Invalid}. {Allowed}: auto / <Windows time zone ID> (Pacific Standard Time, UTC).";
        if (text.StartsWith("Media ", StringComparison.Ordinal) && text.EndsWith(" does not support --redact. Its output contains no media metadata.", StringComparison.Ordinal))
            return $"{Unsupported}: --redact.";
        if (text.StartsWith("Unsupported diagnostics ", StringComparison.Ordinal) && text.EndsWith(". Use summary or manifest.", StringComparison.Ordinal))
            return $"{Invalid}: --detail. {Allowed}: summary / manifest.";
        if (text.StartsWith("Unsupported history type ", StringComparison.Ordinal)) return $"{Invalid}: --type. {Allowed}: routine / switch / media / mute.";
        return text switch
        {
            "Invalid CLI usage." or "Unsupported command." or "Unsupported cycle action." or "Unsupported media command." or
            "Unsupported diagnostics command." or "Unsupported routine or diagnostics command." or "Unsupported audio command." or
            "Unsupported device/config command." => BadCommand,
            "Invalid group command." or "Unknown application audio command. See help app." or "Invalid application audio command. See help app." or
            "Invalid application routing command. See help app." => $"{BadCommand}. {MoreHelp("help app")}",
            "Unknown or incomplete update option." => $"{UnknownOption}: update.",
            "apply/resume require an exact --version and --approve. Other commands accept only --json." =>
                $"apply/resume · {Requires}: --version <version> + --approve.",
            "Unknown mute target." => $"{Invalid}: mute.",
            "Live streaming requires AudioPilot.Cli.exe watch --json." => $"{Usage}: AudioPilot.Cli.exe watch --json",
            "Use config validate [--file <path.json|path.zip>] [--json] [--redact] [--allow-any-path]." => $"{Usage}: {text[4..]}",
            "Invalid volume percent. Use a number between 0 and 100." or "Use a volume from 0 to 100 percent." => $"{Invalid}. {Allowed}: 0–100%.",
            "Invalid volume adjustment. Use a number between -100 and 100." or "Use an adjustment from -100 to 100 percentage points." =>
                $"{Invalid}. {Allowed}: -100…100.",
            "Invalid boolean value. Use true/false." => $"{Invalid}. {Allowed}: true / false.",
            "Invalid theme value." or "Invalid switch roles value." or "Invalid language." or "Invalid overlay monitor." or "Invalid overlay position." or
            "Invalid startup tray behavior." or "Invalid minimize button behavior." or "Invalid close button behavior." or "Invalid log level." or
            "Invalid tray double-click action." or "Invalid tray left-click action." or "Invalid tray middle-click action." or "Invalid value." => Invalid,
            "Invalid overlay duration. Use a number between 0.5 and 10." or "Invalid overlay duration range. Use a value between 0.5 and 10." =>
                $"{Invalid}. {Allowed}: 0.5–10.",
            "Invalid switch roles value. Use a comma-separated subset of Multimedia,Communications,Console or 'all'." =>
                $"{Invalid}. {Allowed}: Multimedia,Communications,Console / all.",
            "Use an exact process name, without a path or wildcard." => ProcessName,
            "diagnostics export-bundle is redacted by default. Use --include-sensitive only for local, private troubleshooting." => $"diagnostics export-bundle: {Bundle}",
            "Use a positive process ID." => $"--pid: {Positive}.",
            "Invalid value for --limit. Use a positive integer." => $"--limit: {Positive}.",
            "Missing value for --detail. Use summary or manifest." => $"{Missing}: --detail summary|manifest.",
            "Missing value for --type. Use routine, switch, media, or mute." => $"{Missing}: --type routine|switch|media|mute.",
            "Missing setting value. Place the value before any output flags." => $"{Missing}: <value> [--json] [--redact].",
            "Use either --merge or --replace, not both." or "Duplicate import mode flag." => $"{One}: --merge / --replace.",
            "Use only one device selector: --device or --device-id." or "Conflicting device selector flags. Use either --device-id or --device." =>
                $"{One}: --device / --device-id.",
            "Wait command supports only one scope: --output or --input." => $"{One}: --output / --input.",
            "Unexpected or duplicate argument. Use one --pid or --process selector. See help app." or
            "Specify --pid <id> or --process <name>. Use app list to find playback processes." => $"{One}: --pid <id> / --process <name>. {MoreHelp("help app")}",
            "Repeated option." => Duplicate,
            "Specify one file path after --file." => $"{Requires}: --file <path>.",
            "--allow-any-path requires --file." => $"--allow-any-path · {Requires}: --file.",
            "--reverse cannot be combined with a direct device selector." => $"{One}: --reverse / --device / --device-id.",
            "Input switching supports --reverse, --dry-run, and --require-current, but not --mute-input, --mute-output, or --deafen." =>
                $"switch input · {Unsupported}: --mute-input, --mute-output, --deafen.",
            "Mute commands do not support --redact." or "Seek step commands do not support --redact." or
            "Seek commands do not support --redact; their output contains no media metadata." or "Refresh commands do not support --redact." or
            "diagnostics reset-per-app-audio does not support --redact." or "Exit does not support --redact." => $"{Unsupported}: --redact.",
            "Use media seek step, cycle or reset." => $"{Usage}: media seek step|cycle|reset.",
            Models.MediaSeekStep.InputHelp => $"{Allowed}: 0.1 s – 60 min (Δ 0.1 s). 100ms / 1.5s / 1.5m / 1m30s / 1:30.",
            "Pause duration must be a whole number from 1 to 1440 minutes." => $"{Integer}: 1–1440 min.",
            "Volume cap must be between 1 and 100, or off." => $"{Allowed}: 1–100 / off.",
            "Stereo balance must be an integer between -100 and 100, or center." => $"{Integer}: -100…100 / center.",
            _ => null,
        };
    }
}
