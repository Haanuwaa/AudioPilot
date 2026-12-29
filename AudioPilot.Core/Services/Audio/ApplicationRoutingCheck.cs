using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal sealed record RoutingProcess(uint Id, long Started, string Name);
internal sealed record RoutingRole(Role Role, string? DefaultId, ApplicationDevicePreference Preference);

// Keep only the settings read from the session. No COM references, session IDs, or window metadata.
internal sealed record RoutingSession(string DeviceId, bool Active, float? Percent = null, bool? Muted = null);
internal sealed record RoutingApp(RoutingProcess Process, RoutingSession[] Sessions)
{
    internal bool Active => Sessions.Any(s => s.Active);
    internal bool MixedVolume => HasDifferentValues(static s => s.Percent);
    internal bool MixedMute => HasDifferentValues(static s => s.Muted);

    private bool HasDifferentValues<T>(Func<RoutingSession, T?> read) where T : struct, IEquatable<T>
    {
        if (Sessions.Length < 2) return false;
        T? first = null;
        foreach (var session in Sessions)
        {
            if (read(session) is not T value) continue;
            if (first is T previous && !value.Equals(previous)) return true;
            first = value;
        }
        return false;
    }
}

internal sealed record RoutingEndpoint(string Label, Role[] Defaults, RoutingApp[] Applications, bool SharedInput);

internal sealed record DeviceRoutingSnapshot(bool Output, IReadOnlyList<CycleDevice> Devices,
    RoutingRole[] Roles, RoutingApp[] Applications, bool Complete)
{
    internal IEnumerable<RoutingEndpoint> ByDevice(bool includeIdle)
    {
        var labels = ApplicationRoutingCheck.CreateDeviceLabels(Devices);
        var sessions = Applications.SelectMany(app => app.Sessions.Where(s => includeIdle || s.Active)
            .Select(session => (app.Process, Session: session)))
            .ToLookup(row => row.Session.DeviceId, StringComparer.OrdinalIgnoreCase);
        foreach (var device in Devices.OrderBy(d => labels[d.Id], StringComparer.OrdinalIgnoreCase))
        {
            var apps = sessions[device.Id].GroupBy(row => row.Process)
                .Select(group => new RoutingApp(group.Key, [.. group.Select(row => row.Session).OrderByDescending(s => s.Active)]))
                .OrderByDescending(app => app.Active).ThenBy(app => app.Process.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(app => app.Process.Id).ToArray();
            var defaults = Roles.Where(r => string.Equals(r.DefaultId, device.Id, StringComparison.OrdinalIgnoreCase));
            yield return new(labels[device.Id], [.. defaults.Select(r => r.Role)], apps, !Output && apps.Count(app => app.Active) > 1);
        }
    }
}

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

    internal RoutingSession[] Sessions { get; init; } = [];

    internal Dictionary<string, string> CreateDeviceLabels() => CreateDeviceLabels(Devices);

    internal static Dictionary<string, string> CreateDeviceLabels(IReadOnlyList<CycleDevice> devices)
    {
        // Keep the same numbering across the picker, report and CLI without displaying endpoint IDs.
        var names = new Dictionary<string, string>(devices.Count, StringComparer.OrdinalIgnoreCase);
        var groups = devices.ToLookup(d => d.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (group.Count() == 1)
            {
                var only = group.First();
                names[only.Id] = only.Name;
                continue;
            }
            int number = 0;
            foreach (var device in group.OrderBy(d => d.Id, StringComparer.OrdinalIgnoreCase))
            {
                // Windows or the user may already have named a different endpoint "Speakers (1)".
                string label;
                do { label = $"{device.Name} ({++number})"; }
                while (groups.Contains(label));
                names[device.Id] = label;
            }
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
