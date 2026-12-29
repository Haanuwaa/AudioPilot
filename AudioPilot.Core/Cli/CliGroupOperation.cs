using System.Globalization;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli;

public sealed partial class CliCommand
{
    private static bool TryParseGroupCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
    {
        command = new();
        error = "Use: app group list|get <group>|adjust <group> <delta>|mute <group> on|off|toggle. Use a name or id:<group-id>. See help app.";
        if (tokens.Length < 3) return false;
        CliAction action = tokens[2] switch
        {
            "list" => CliAction.AppGroupList,
            "get" => CliAction.AppGroupGet,
            "adjust" => CliAction.AppGroupAdjust,
            "mute" => CliAction.AppGroupMute,
            _ => CliAction.None,
        };
        int start = action == CliAction.AppGroupList ? 3 : action == CliAction.AppGroupGet ? 4 : 5;
        if (action == CliAction.None || tokens.Length < start || (start > 3 && !HasRequiredValue(args, 3)) ||
            (action == CliAction.AppGroupAdjust && !CliGroupOperation.TryDelta(tokens[4], out _)) ||
            (action == CliAction.AppGroupMute && tokens[4] is not ("on" or "off" or "toggle"))) return false;
        if (!CliOutputFlagParser.TryParse(tokens, args, start, out bool json, out bool redact, out error)) return false;
        command = new()
        {
            Action = action,
            Key = start > 3 ? args[3].Trim() : null,
            Value = start == 5 ? tokens[4] : null,
            JsonOutput = json,
            RedactOutput = redact
        };
        return true;
    }
}

internal static class CliGroupOperation
{
    internal static bool TryDelta(string? value, out decimal delta) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out delta)
        && delta is >= -100 and <= 100 and not 0;

    internal static async Task<CliExecutionResult> ExecuteAsync(CliCommand command, IEnumerable<SpecificAppHotkeys> saved,
        ForegroundAudioControlService service, Func<bool> current, CancellationToken token)
    {
        CliExecutionResult Error(int exit, string code, string message) =>
            new(exit, command.JsonOutput ? CliOutputFormatter.SerializeCliErrorJson(exit, code, message) : message);
        var groups = saved.Where(g => g.Members != null && g.HasValidTarget()).ToArray();
        if (command.Action == CliAction.AppGroupList)
        {
            var rows = groups.Select(g => new { Id = command.RedactOutput ? null : g.GroupId, Name = Label(command, g.Target), Members = g.Members!.Value.Length }).ToArray();
            return new(0, command.JsonOutput ? CliOutputFormatter.SerializeCliJson(new { Groups = rows }) :
                string.Join(Environment.NewLine, rows.Select(r => $"{r.Name} ({r.Members})")));
        }
        bool byId = command.Key?.StartsWith("id:", StringComparison.OrdinalIgnoreCase) == true;
        string? selector = byId ? command.Key![3..] : command.Key;
        var matches = groups.Where(g => string.Equals(byId ? g.GroupId : g.Target, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1) return Error(5, "group-unavailable", "No unique saved group matches that name or ID.");
        decimal? delta = null;
        bool? mute = null;
        bool inspect = command.Action == CliAction.AppGroupGet;
        if (command.Action == CliAction.AppGroupAdjust && TryDelta(command.Value, out decimal change)) delta = change;
        else if (command.Action == CliAction.AppGroupMute && command.Value is "on" or "off" or "toggle")
            mute = command.Value == "toggle" ? null : command.Value == "on";
        else if (!inspect || command.Value != null) return Error(2, "group-invalid", "Invalid group command.");
        var group = matches[0];
        var result = await service.ApplyGroupAsync(group, DateTime.UtcNow.Ticks, delta, current, token, inspect, mute).ConfigureAwait(false);
        return FormatResult(command, group, result);
    }

    private static string Label(CliCommand command, string name) =>
        command.RedactOutput ? $"group[{LogPrivacy.RedactedLabel(name)}]" : name;

    internal static CliExecutionResult FormatResult(CliCommand command, SpecificAppHotkeys group, ForegroundAudioResult result)
    {
        bool inspect = command.Action == CliAction.AppGroupGet;
        bool ok = result.Code == "applied" || (inspect && result.Code is "partial" or "no-audio-session");
        string name = Label(command, group.Target);
        // Availability counts readable members. A failed write can leave only defaults
        // or the successful subset in the aggregate, neither of which describes the group.
        bool observed = ok && result.AvailableMembers > 0 && result.Code != "no-audio-session";
        decimal? maximum = observed ? Math.Round(100m * (decimal)result.Volume, 1) : null;
        string state = !observed ? "unavailable" : command.Action != CliAction.AppGroupMute && result.MixedMute
            ? "mixed" : result.Muted ? "muted" : "unmuted";
        if (!command.JsonOutput && !CliMessages.IsEnglish)
        {
            var language = CliLanguage.Localization;
            string status = language[state switch
            {
                "unavailable" => "Tray_Unavailable",
                "mixed" => "Mix_Different",
                "muted" => "Routing_SessionMuted",
                _ => "Routing_SessionUnmuted",
            }];
            string level = maximum.HasValue ? FormattableString.Invariant($", max {maximum:0.#}%") : "";
            string availability = language.FormatKey("Groups_Available", result.AvailableMembers, result.TotalMembers);
            return new(ok ? 0 : 5, $"{name}: {result.Code}, {availability}, {status}, {CliMessages.Changed}: {result.Changed}{level}");
        }
        string message = $"{name}: {result.Code}, {result.AvailableMembers}/{result.TotalMembers} available, {state}, changed {result.Changed}";
        if (maximum.HasValue) message += FormattableString.Invariant($", max {maximum:0.#}%");
        var data = new { Id = command.RedactOutput ? null : group.GroupId, Name = name, result.Code, result.AvailableMembers, result.TotalMembers, result.Changed, result.Failed, Mute = state, MaximumPercent = maximum };
        return new(ok ? 0 : 5, !command.JsonOutput ? message : ok ? CliOutputFormatter.SerializeCliJson(data) :
            CliOutputFormatter.SerializeCliErrorJson(data, 5, "group-" + result.Code, message));
    }
}
