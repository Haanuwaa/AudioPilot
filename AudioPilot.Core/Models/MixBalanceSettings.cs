namespace AudioPilot.Models;

// Store the pair and its bindings only. A live attenuation must never survive as a startup instruction.
public sealed record MixBalanceSettings(string Left, string Right, string FavorLeft = "", string FavorRight = "", string Reset = "")
{
    internal static bool IsGroup(string? value) => value?.StartsWith("id:", StringComparison.Ordinal) == true &&
        SpecificAppHotkeys.ValidGroupId(value[3..]);

    internal static bool IsTarget(string? value) => IsGroup(value) ||
        RoutineTriggerPathHelper.TryClassifyTriggerTarget(value, out _, out _);

    internal bool Valid => IsTarget(Left) && IsTarget(Right) && !string.Equals(Left, Right, StringComparison.OrdinalIgnoreCase);

    internal static HashSet<string>? Resolve(string value, List<SpecificAppHotkeys>? apps)
    {
        if (!IsGroup(value))
            return RoutineTriggerPathHelper.TryClassifyTriggerTarget(value, out string normalized, out _)
                ? new([normalized], StringComparer.OrdinalIgnoreCase) : null;
        if (apps == null) return null;
        var id = value.AsSpan(3);
        SpecificAppHotkeys? match = null;
        foreach (var row in apps)
        {
            if (row?.Members == null || !id.Equals(row.GroupId, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = row;
        }
        return match?.ValidatedGroupMembers();
    }

    internal bool TryResolve(List<SpecificAppHotkeys>? apps, out HashSet<string> left, out HashSet<string> right)
    {
        left = Resolve(Left, apps) ?? [];
        right = Resolve(Right, apps) ?? [];
        return left.Count != 0 && right.Count != 0 && !left.Overlaps(right);
    }
}
