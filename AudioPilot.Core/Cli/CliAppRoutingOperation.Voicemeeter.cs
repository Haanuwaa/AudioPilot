using AudioPilot.Localization;
using AudioPilot.Logging;

namespace AudioPilot.Cli;

internal static partial class CliAppRoutingOperation
{
    internal delegate Task<VoicemeeterReport> InspectMixer(
        Func<bool, CancellationToken, Task<DeviceRoutingSnapshot>>? byDevice, CancellationToken token);

    // Project only the selected ports. The native report contains endpoint IDs, process
    // identities and assignments for unrelated devices that must not enter the CLI response.
    private static MixerReport MixerDetails(CliCommand command, VoicemeeterReport mixer, VoicemeeterRoute[] routes,
        Dictionary<string, string> labels, bool list)
    {
        string Show(string name) => command.RedactOutput ? LogPrivacy.RedactedLabel(name) : name;
        MixerSource Source(VoicemeeterSource source) => new(source.Strip.Number, source.Port, source.Strip.Muted,
            source.Strip.Solo, source.OtherSolo, source.Applications.Length,
            list ? [.. source.Applications.Select(app => Show(app.Name))] : null);
        MixerRoute Route(VoicemeeterRoute route) => new(Show(labels.GetValueOrDefault(route.Id, "Unknown")),
            route.Port, route.Mapping.ToString(), [.. route.Sources.Select(Source)], route.Buses);
        // A Composite patch can include a playback strip even if its ordinary send is off.
        // Keep these warnings separate from the assignments and scope recording to the selected bus.
        VoicemeeterBus[] customModes = mixer.Matrix == null ? [] : [.. mixer.Matrix.Buses.Where(bus =>
            (bus.Composite || !bus.Normal) && routes.Any(route => route.Mapping == VoicemeeterMapping.Matched
                && (route.Output || route.Port == bus.Id)))];
        return new(mixer.Status.ToString(), mixer.Matrix?.Edition, mixer.SessionsComplete, [.. routes.Select(Route)],
            customModes, mixer.Matrix?.A1SampleRateHz);
    }

    private sealed record MixerSource(int Strip, string? Port, bool Muted, bool Solo, bool OtherSolo, int ActiveProcessCount, string[]? Applications);

    private sealed record MixerRoute(string Device, string Port, string Mapping, MixerSource[] Sources, VoicemeeterBus[] Buses);

    private sealed record MixerReport(string Status, string? Edition, bool SessionsComplete, MixerRoute[] Routes,
        VoicemeeterBus[] CustomBusModes, int? A1SampleRateHz)
    {
        internal void AppendTo(List<string> lines)
        {
            var language = CliLanguage.Localization;
            bool english = CliMessages.IsEnglish;
            if (Edition == null && !english)
            {
                lines.Add(Status == nameof(VoicemeeterStatus.NotInstalled) ? $"Voicemeeter: {CliMessages.NotFound}" :
                    language[Status switch
                    {
                        nameof(VoicemeeterStatus.Closed) => "Routing_VmClosed",
                        nameof(VoicemeeterStatus.Busy) => "Routing_VmBusy",
                        nameof(VoicemeeterStatus.Unsupported) => "Routing_VmUnsupported",
                        nameof(VoicemeeterStatus.Untrusted) => "Routing_VmUntrusted",
                        _ => "Routing_VmUnavailable",
                    }]);
                return;
            }
            if (Edition == null)
            {
                lines.Add(Status switch
                {
                    nameof(VoicemeeterStatus.Closed) => "Could not connect to Voicemeeter. Open it or wait for startup to finish, then retry.",
                    nameof(VoicemeeterStatus.NotInstalled) => "No Voicemeeter installation found.",
                    nameof(VoicemeeterStatus.Busy) => "Voicemeeter is busy. Retry when the mixer settles.",
                    nameof(VoicemeeterStatus.Unsupported) => "Voicemeeter inspection is unsupported on this setup.",
                    nameof(VoicemeeterStatus.Untrusted) => "Could not verify the Voicemeeter installation.",
                    _ => "Voicemeeter routing is unavailable.",
                });
                return;
            }
            lines.Add($"Voicemeeter {Edition}");
            if (A1SampleRateHz == 0) lines.Add("  " + language["Routing_VmNoClock"]);
            if (!SessionsComplete) lines.Add(english ? "  Incomplete playback observation. Some active processes may be missing." : "  " + language["Routing_VmIncomplete"]);
            if (Routes.Length == 0 && SessionsComplete) lines.Add("  " + language["Routing_VmNoRoute"]);
            string muted = english ? " · muted" : " · " + language["Routing_VmMuted"];
            foreach (var route in Routes)
            {
                lines.Add($"  {route.Device} · {route.Port}");
                if (route.Mapping != nameof(VoicemeeterMapping.Matched))
                {
                    lines.Add(route.Mapping == nameof(VoicemeeterMapping.OutsideEdition)
                        ? "    " + language.FormatValue(new LocalizedText("Routing_VmOutside", Edition, route.Port))
                        : "    " + language["Routing_VmUnknown"]);
                    continue;
                }
                if (route.Sources.Length == 0) lines.Add("    " + language["Routing_VmNoSources"]);
                if (route.Buses.Length == 0) lines.Add("    " + language["Routing_VmNoSends"]);
                foreach (var source in route.Sources)
                {
                    string mute = source.Muted ? muted : "";
                    string solo = source switch
                    {
                        { Solo: true } => english ? " · solo" : " · " + language["Routing_VmSolo"],
                        { OtherSolo: true } => english ? " · another strip is soloed" : " · " + language["Routing_VmOtherSolo"],
                        _ => "",
                    };
                    string active = !english && source.ActiveProcessCount > 0 ? $" · {CliMessages.ActiveProcesses}: {source.ActiveProcessCount}" : source.ActiveProcessCount switch
                    {
                        0 => "",
                        1 => " · 1 active process",
                        _ => $" · shared by {source.ActiveProcessCount} active processes",
                    };
                    string apps = source.Applications is { Length: > 0 } ? $" ({string.Join(", ", source.Applications)})" : "";
                    string port = source.Port == null ? "" : $" ({source.Port})";
                    lines.Add($"    {language.FormatKey("Routing_VmStrip", source.Strip)}{port}{mute}{solo}{active}{apps}");
                }
                foreach (var bus in route.Buses)
                    lines.Add($"    Bus {bus.Id}{(bus.Muted ? muted : "")}");
            }
            foreach (var bus in CustomBusModes)
                lines.Add($"  {bus.Id} · {language[bus.Composite ? "Routing_VmComposite" : "Routing_VmCustom"]}");
            if (Routes.Length > 0) lines.Add("  " + language["Routing_VmScope"]);
        }
    }
}
