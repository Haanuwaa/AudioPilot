using AudioPilot.Localization;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Cli;

internal static partial class CliAppRoutingOperation
{
    private static string SessionSummary(bool active, bool output, float? percent, bool? muted)
    {
        if (!CliMessages.IsEnglish)
        {
            var language = CliLanguage.Localization;
            string status = language[active ? "Routing_SessionActive" : "Routing_SessionIdle"];
            if (!output) return status;
            string level = percent.HasValue ? $"{percent:0.###}%" : $"{language["Ui_ShortcutsGroupVolume"]}: ?";
            string sound = language[muted switch { true => "Routing_SessionMuted", false => "Routing_SessionUnmuted", null => "Diag_Unknown" }];
            return $"{status} · {level} · {sound}";
        }
        string state = active ? "Active" : "Idle";
        if (!output) return state;
        string volume = percent.HasValue ? $"{percent:0.###}%" : "unknown volume";
        string mute = muted switch { true => "muted", false => "unmuted", null => "unknown mute" };
        return $"{state} · {volume} · {mute}";
    }

    private static CliExecutionResult ListDevices(CliCommand command, DeviceRoutingSnapshot snapshot, VoicemeeterReport? mixer)
    {
        bool idle = command.Value == "include-idle";
        string Show(string value) => command.RedactOutput ? LogPrivacy.RedactedLabel(value) : value;
        var data = new
        {
            Success = true,
            DiagCode = "app-route-list",
            Direction = snapshot.Output ? "output" : "input",
            ObservationComplete = snapshot.Complete,
            IncludeIdle = idle,
            Devices = snapshot.ByDevice(idle).Select(device => new
            {
                Name = Show(device.Label),
                DefaultRoles = device.Defaults.Select(role => role.ToString()).ToArray(),
                device.SharedInput,
                Applications = device.Applications.Select(app => new
                {
                    ProcessName = Show(app.Process.Name),
                    ProcessId = command.RedactOutput ? (uint?)null : app.Process.Id,
                    app.MixedVolume,
                    app.MixedMute,
                    Sessions = app.Sessions.Select(s => new { s.Active, s.Percent, s.Muted }).ToArray(),
                }).ToArray(),
            }).ToArray(),
        };
        var inspection = mixer == null ? null : MixerDetails(command, mixer, mixer.For(snapshot),
            ApplicationRoutingCheck.CreateDeviceLabels(snapshot.Devices), list: true);
        if (command.JsonOutput) return new(0, CliOutputFormatter.SerializeCliJson(data, "voicemeeter", inspection));
        var language = CliLanguage.Localization;
        bool english = CliMessages.IsEnglish;
        string direction = english ? data.Direction : language[snapshot.Output ? "Common_Output" : "Common_Input"];
        string scope = english
            ? (idle ? "active and idle" : "active only")
            : (idle ? CliMessages.IncludeIdle : CliMessages.ActiveOnly);
        List<string> lines = [$"{direction} · {scope}"];
        if (!snapshot.Complete) lines.Add(english ? "Incomplete observation. Some devices or sessions may be missing." : language["Routing_Incomplete"]);
        else if (data.Devices.Length == 0) lines.Add(english ? "No active devices found." : language["Routing_NoDevices"]);
        foreach (var device in data.Devices)
        {
            string defaults = device.DefaultRoles.Length == 0 ? "" : $" · {(english ? "Default for" : language["Routing_Inherit"])} {string.Join(", ", device.DefaultRoles)}";
            lines.Add(device.Name + defaults + (device.SharedInput ? " · " + CliMessages.Shared : ""));
            if (device.Applications.Length == 0) lines.Add(english ? "  No matching sessions observed." : "  " + CliMessages.NoSessions);
            foreach (var app in device.Applications)
            {
                string pid = app.ProcessId.HasValue ? $" (PID {app.ProcessId})" : "";
                lines.Add($"  {app.ProcessName}{pid}" + (app.MixedMute || app.MixedVolume ? " · " + language["Mix_Different"] : ""));
                foreach (var session in app.Sessions)
                    lines.Add("    " + SessionSummary(session.Active, snapshot.Output, session.Percent, session.Muted));
            }
        }
        inspection?.AppendTo(lines);
        return new(0, string.Join(Environment.NewLine, lines));
    }

    private static CliExecutionResult Explain(CliCommand command, ApplicationRoutingCheck report, VoicemeeterReport? mixer)
    {
        var role = command.Value switch
        {
            "console" => Role.Console,
            "multimedia" => Role.Multimedia,
            _ => Role.Communications,
        };
        var finding = report.Compare(role);
        string? Show(string? value) => value == null || !command.RedactOutput ? value : LogPrivacy.RedactedLabel(value);
        // JSON already includes stable endpoint IDs and must preserve the original friendly names.
        var labels = command.JsonOutput ? null : report.CreateDeviceLabels();
        string? Name(string? id) => id == null ? null : Show(labels == null ? report.Device(id)?.Name : labels.GetValueOrDefault(id));
        var language = command.JsonOutput ? LocalizationService.English : CliLanguage.Localization;
        var app = new RoutingApp(report.Process, report.Sessions);
        var data = new
        {
            Success = true,
            DiagCode = "app-route-explained",
            ProcessId = command.RedactOutput ? (uint?)null : report.Process.Id,
            ProcessName = Show(report.Process.Name),
            Direction = report.Output ? "output" : "input",
            Role = command.Value,
            Finding = finding.ToString(),
            ObservationComplete = report.Complete,
            app.MixedVolume,
            app.MixedMute,
            Sessions = report.Sessions.Select(s => new { Device = Name(s.DeviceId), s.Active, s.Percent, s.Muted }).ToArray(),
            ActiveDevices = report.ActiveIds.Select(id => new { Id = Show(id), Name = Name(id) }).ToArray(),
            Roles = report.Roles.Select(r => new
            {
                Role = r.Role.ToString(),
                DefaultId = Show(r.DefaultId),
                DefaultName = Name(r.DefaultId),
                PreferenceState = !r.Preference.Available ? "unknown" : r.Preference.DeviceId == null ? "default" : "device",
                PreferenceId = Show(r.Preference.DeviceId),
                PreferenceName = Name(r.Preference.DeviceId),
            }).ToArray(),
            Message = language["Routing_" + finding],
            Guidance = language[report.GuidanceKey(command.RedactOutput)],
        };
        var inspection = mixer == null ? null : MixerDetails(command, mixer, mixer.For(report),
            labels ?? report.CreateDeviceLabels(), list: false);
        if (command.JsonOutput) return new(0, CliOutputFormatter.SerializeCliJson(data, "voicemeeter", inspection));
        bool english = CliMessages.IsEnglish;
        string unknown = english ? "unknown" : language["Diag_Unknown"];
        string none = english ? "none observed" : language["Routing_NoStream"];
        string direction = english ? data.Direction : language[report.Output ? "Common_Output" : "Common_Input"];
        string active = data.ActiveDevices.Length == 0 ? report.Complete ? none : unknown
            : string.Join(", ", data.ActiveDevices.Select(d => d.Name ?? d.Id));
        List<string> lines = [$"{data.ProcessName} ({direction}) · {data.Role}", $"{CliMessages.ActiveOn}: {active}"];
        if (data.MixedMute || data.MixedVolume) lines.Add(english ? "Mixed playback settings" : language["Mix_Different"]);
        foreach (var session in data.Sessions)
            lines.Add($"  {session.Device ?? unknown} · {SessionSummary(session.Active, report.Output, session.Percent, session.Muted)}");
        foreach (var row in data.Roles)
        {
            string preference = row.PreferenceState switch
            {
                "device" when row.PreferenceName != null => row.PreferenceName,
                "device" when data.ObservationComplete => english ? "unavailable" : language["Tray_Unavailable"],
                "default" => language["Mixer_WindowsDefault"],
                _ => unknown,
            };
            lines.Add($"{row.Role}: {row.DefaultName ?? unknown} · {language["Routing_Preference"]}: {preference}");
        }
        lines.Add(data.Message);
        if (finding != RoutingFinding.Matches || data.Guidance != language["Routing_Generic"]) lines.Add(data.Guidance);
        inspection?.AppendTo(lines);
        return new(0, string.Join(Environment.NewLine, lines));
    }
}
