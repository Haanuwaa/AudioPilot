using AudioPilot.Localization;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Cli;

internal static partial class CliAppRoutingOperation
{
    private static CliExecutionResult Explain(CliCommand command, ApplicationRoutingCheck report)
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
        var language = LocalizationService.English;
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
        if (command.JsonOutput) return new(0, CliOutputFormatter.SerializeCliJson(data));
        string active = data.ActiveDevices.Length == 0 ? report.Complete ? "none observed" : "unknown"
            : string.Join(", ", data.ActiveDevices.Select(d => d.Name ?? d.Id));
        List<string> lines = [$"{data.ProcessName} ({data.Direction}) · {data.Role}", $"Active on: {active}"];
        foreach (var row in data.Roles)
        {
            string preference = row.PreferenceState == "device" ? row.PreferenceName ?? (data.ObservationComplete ? "unavailable" : "unknown") :
                row.PreferenceState == "default" ? "Windows default" : "unknown";
            lines.Add($"{row.Role}: {row.DefaultName ?? "unknown"} · App preference: {preference}");
        }
        lines.Add(data.Message);
        if (finding != RoutingFinding.Matches || data.Guidance != language["Routing_Generic"]) lines.Add(data.Guidance);
        return new(0, string.Join(Environment.NewLine, lines));
    }
}
