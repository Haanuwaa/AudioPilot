namespace AudioPilot.Services.Audio;

// Only visit processes that own a playback session. No process polling or whole-system scan.
internal sealed class SpecificAppTarget(string target, long capturedUtcTicks)
{
    internal readonly record struct Identity(string? Path, long? Started, int? Parent, string? AppId);

    private readonly bool _packaged = RoutineTriggerPathHelper.LooksLikePackagedAppId(target);
    private readonly Dictionary<int, (long Started, string Target)> _matched = [];
    private readonly HashSet<string>? _members;

    internal SpecificAppTarget(IEnumerable<string> members, long capturedUtcTicks) : this(string.Empty, capturedUtcTicks)
    {
        _members = new(members, StringComparer.OrdinalIgnoreCase);
    }

    internal int TotalMembers => _members?.Count ?? 0;
    internal int AvailableMembers(IEnumerable<int> readable) => _members == null ? 0 :
        readable.Select(pid => _matched[pid].Target).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    // Group membership is attached to a verified playback owner. A packaged owner
    // contributes a single identity even if the group also lists its executable.
    internal static string? MemberIdentity(Identity identity, long expectedStart) =>
        expectedStart > 0 && identity.Started == expectedStart &&
        RoutineTriggerPathHelper.TryClassifyTriggerTarget(
            RoutineTriggerPathHelper.LooksLikePackagedAppId(identity.AppId) ? identity.AppId : identity.Path,
            out string normalized, out _) ? normalized : null;

    internal bool Matches(int pid) => Matches(pid, ReadIdentity);

    internal static Identity ReadIdentity(int pid)
    {
        var (path, started, parent, appId) = ProcessEnumerationHelper.TryGetRoutineProcessIdentity(pid, true, true);
        return new(path, started, parent, appId);
    }

    internal bool Matches(int pid, Func<int, Identity> read)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        long latest = capturedUtcTicks;
        long sessionStart = 0;
        int current = pid;
        string? folder = null;
        for (int depth = 0; current > 0 && depth < 16; ++depth)
        {
            var identity = read(current);
            if (identity.Started is not > 0 || identity.Started.Value > latest ||
                string.IsNullOrWhiteSpace(identity.Path) || !Path.IsPathFullyQualified(identity.Path)) return false;
            latest = identity.Started.Value;
            if (_members != null)
            {
                if (MemberIdentity(identity, latest) is not { } member || !_members.Contains(member)) return false;
                _matched[pid] = (latest, member);
                return true;
            }
            if (depth == 0) sessionStart = latest;
            folder ??= Path.GetDirectoryName(identity.Path);
            if (!string.Equals(folder, Path.GetDirectoryName(identity.Path), comparison)) return false;

            if (string.Equals(_packaged ? identity.AppId : identity.Path, target, comparison))
            {
                _matched[pid] = (sessionStart, target);
                return true;
            }

            // Accept unlabelled helper processes only in the same installation directory,
            // with a live ancestor. Never cross another app identity or a same-name mismatch.
            if (!string.IsNullOrEmpty(identity.AppId) || identity.Parent is not > 0 ||
                (!_packaged && (!string.Equals(folder, Path.GetDirectoryName(target), comparison) ||
                 string.Equals(Path.GetFileName(target), Path.GetFileName(identity.Path), comparison)))) return false;
            current = identity.Parent.Value;
        }
        return false;
    }

    internal bool IsCurrent(int pid) =>
        ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks((uint)pid, out long started, out _) && IsCurrent(pid, started);

    internal bool IsCurrent(int pid, long? started) => _matched.TryGetValue(pid, out var expected) && expected.Started == started;
}
