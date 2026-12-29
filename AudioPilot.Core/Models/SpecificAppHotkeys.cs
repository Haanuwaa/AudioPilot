using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace AudioPilot.Models;

// With Members present, Target is a unique display name, never a process selector.
public sealed record SpecificAppHotkeys(string Target, string Up = "", string Down = "", string Mute = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<string>? Members = null,
    string? GroupId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupId { get; init; } = GroupId ?? (Members == null ? null : Guid.NewGuid().ToString("N"));

    internal static bool ValidGroupId(string? id) => id is { Length: 32 } && Guid.TryParseExact(id, "N", out var guid)
        && guid != Guid.Empty && id == guid.ToString("N");

    internal const int MaxGroupName = 64;
    internal const int MaxMembers = 64;

    public bool Equals(SpecificAppHotkeys? other) => other != null && GroupId == other.GroupId && Target == other.Target &&
        Up == other.Up && Down == other.Down && Mute == other.Mute &&
        (Members is { } members ? other.Members is { } saved && members.AsSpan().SequenceEqual(saved.AsSpan()) : other.Members == null);

    public override int GetHashCode() => HashCode.Combine(GroupId, Target, Up, Down, Mute, Members?.Length);

    internal bool HasValidTarget()
    {
        if (Members == null) return GroupId == null && RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(Target);
        return ValidatedGroupMembers() != null;
    }

    internal HashSet<string>? ValidatedGroupMembers()
    {
        if (Members is not { } members || !ValidGroupId(GroupId) || members.IsDefault || members.Length is < 2 or > MaxMembers ||
            string.IsNullOrWhiteSpace(Target) || Target.Length > MaxGroupName || Target.Any(char.IsControl) ||
            Target.IndexOfAny(['\\', '/', ':']) >= 0 || RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(Target)) return null;
        var distinct = new HashSet<string>(members.Length, StringComparer.OrdinalIgnoreCase);
        foreach (string member in members)
            if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(member, out string normalized, out _) ||
                !distinct.Add(normalized)) return null;
        return distinct;
    }

    internal SpecificAppHotkeys Normalize() => new(
        Members == null ? RoutineTriggerPathHelper.NormalizeTriggerTarget(Target) : Target?.Trim() ?? string.Empty,
        Up?.Trim() ?? string.Empty, Down?.Trim() ?? string.Empty, Mute?.Trim() ?? string.Empty,
        Members is { } members ? [.. members.Select(static member => RoutineTriggerPathHelper.NormalizeTriggerTarget(member))] : null, GroupId);
}
