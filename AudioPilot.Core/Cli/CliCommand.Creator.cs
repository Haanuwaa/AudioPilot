using System.Globalization;

namespace AudioPilot.Cli;

public sealed partial class CliCommand
{
    private static bool TryParseCreatorCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
    {
        command = new();
        error = $"Invalid command. See help {tokens[0]}.";
        if (tokens.Length < 2) return false;
        var action = (tokens[0], tokens[1]) switch
        {
            ("open", _) => CliAction.OpenPanel,
            ("mix", "get") => CliAction.MixGet,
            ("mix", "set") => CliAction.MixSet,
            ("mix", "adjust") => CliAction.MixAdjust,
            ("mix", "reset") => CliAction.MixReset,
            ("target", "adjust") => CliAction.TargetAdjust,
            ("target", "mute") => CliAction.TargetMute,
            _ => (CliAction)(-1)
        };
        bool target = action is CliAction.TargetAdjust or CliAction.TargetMute;
        int start = target ? 4 : action is CliAction.MixAdjust or CliAction.MixSet ? 3 : 2;
        if (tokens.Length < start || action == CliAction.OpenPanel && tokens.Length != 2) return false;
        string? key = target ? args[2].Trim() : action == CliAction.OpenPanel ? tokens[1] : null;
        string? value = start > 2 ? tokens[start - 1] : null;
        if (!ValidCreatorRequest(action, key, value) ||
            !CliOutputFlagParser.TryParse(tokens, args, start, out bool json, out bool redact, out error)) return false;
        command = new() { Action = action, Key = key, Value = value, JsonOutput = json, RedactOutput = redact };
        return true;
    }

    internal static bool ValidCreatorRequest(CliAction action, string? key, string? value) => action switch
    {
        CliAction.OpenPanel => value == null && key is "picker" or "mixer" or "settings" or "routines" or "routing" or "mix",
        CliAction.MixGet or CliAction.MixReset => key == null && value == null,
        CliAction.MixSet or CliAction.MixAdjust => key == null &&
            int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) &&
            n is >= -100 and <= 100 && (action == CliAction.MixSet || n != 0),
        CliAction.TargetAdjust when IsOutputTarget(key) || IsInputTarget(key) =>
            CliGroupOperation.TryDelta(value, out decimal delta) && Models.VolumePercent.IsValidStep(Math.Abs(delta)),
        CliAction.TargetMute when IsOutputTarget(key) || IsInputTarget(key) => value is "on" or "off" or "toggle",
        CliAction.TargetAdjust or CliAction.TargetMute =>
            (string.Equals(key, "foreground", StringComparison.OrdinalIgnoreCase) ||
                RoutineTriggerPathHelper.TryClassifyTriggerTarget(key, out _, out _)) &&
            (action == CliAction.TargetAdjust ? CliGroupOperation.TryDelta(value, out _) : value is "on" or "off" or "toggle"),
        _ => false
    };

    internal static bool IsOutputTarget(string? key) => string.Equals(key, "output", StringComparison.OrdinalIgnoreCase);
    internal static bool IsInputTarget(string? key) => string.Equals(key, "input", StringComparison.OrdinalIgnoreCase);
}
