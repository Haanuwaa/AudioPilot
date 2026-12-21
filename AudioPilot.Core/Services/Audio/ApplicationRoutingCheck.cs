using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal sealed record RoutingProcess(uint Id, long Started, string Name);
internal sealed record RoutingRole(Role Role, string? DefaultId, ApplicationDevicePreference Preference);

internal enum RoutingFinding
{
    Incomplete, Idle, Multiple, Matches, PreferenceMatches, PreferenceUnavailable, Different, OtherDefault,
}

internal sealed record ApplicationRoutingCheck(RoutingProcess Process, bool Output, IReadOnlyList<CycleDevice> Devices,
    RoutingRole[] Roles, string[] ActiveIds, bool ScanComplete)
{
    internal CycleDevice? Device(string? id) => id == null ? null : Devices.FirstOrDefault(d => Same(d.Id, id));
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal bool Complete => ScanComplete && ActiveIds.All(id => Device(id) != null)
        && Roles.All(r => r.DefaultId == null || Device(r.DefaultId) != null);

    internal bool CanChange => Complete && Roles.Length == 3 && Roles.All(r => r.Preference is { Available: true, Mixed: false });
    internal bool HasPreference(string? id) => Roles.All(r => Same(r.Preference.DeviceId, id));

    internal Dictionary<string, string> CreateDeviceLabels()
    {
        // Keep the same numbering across the picker, report and CLI without displaying endpoint IDs.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Devices.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            int number = 0;
            foreach (var device in group.OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase))
                names[device.Id] = group.Count() == 1 ? device.Name : $"{device.Name} ({++number})";
        }
        return names;
    }

    internal RoutingFinding Compare(Role role)
    {
        var expected = Roles.First(r => r.Role == role);
        if (!Complete) return RoutingFinding.Incomplete;
        if (ActiveIds.Length > 1) return RoutingFinding.Multiple;
        if (expected.Preference is { Available: true, DeviceId: { } saved } && Device(saved) == null)
            return RoutingFinding.PreferenceUnavailable;
        if (ActiveIds.Length == 0) return RoutingFinding.Idle;
        if (Device(expected.DefaultId) == null) return RoutingFinding.Incomplete;
        string actual = ActiveIds[0];
        if (Same(actual, expected.DefaultId)) return RoutingFinding.Matches;
        if (!expected.Preference.Available || expected.Preference.Mixed) return RoutingFinding.Incomplete;
        if (Same(actual, expected.Preference.DeviceId)) return RoutingFinding.PreferenceMatches;
        return Roles.Any(r => Same(actual, r.DefaultId)) ? RoutingFinding.OtherDefault : RoutingFinding.Different;
    }

    internal string GuidanceKey(bool redact = false) => (redact ? "" : Process.Name.ToLowerInvariant()) switch
    {
        "ms-teams" or "teams" => "Routing_Teams",
        "discord" or "discordptb" or "discordcanary" => "Routing_Discord",
        "zoom" or "cpthost" => "Routing_Zoom",
        "firefox" or "floorp" or "chrome" or "msedge" or "brave" or "opera" => "Routing_Browser",
        _ => "Routing_Generic",
    };
}
