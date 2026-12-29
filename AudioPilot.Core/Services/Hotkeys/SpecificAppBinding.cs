using AudioPilot.Models;

namespace AudioPilot.Services.Hotkeys;

// Keep these IDs disjoint from the built-in slots and the routine cycle range.
// The action is encoded in the ID so input hooks can classify repeats without reading settings.
internal readonly record struct SpecificAppBinding(int Row, int Direction, string Target, string Hotkey,
    SpecificAppHotkeys? Group = null)
{
    private const int FirstId = 9100;
    internal const int MaxApps = 300;
    internal int Id => FirstId + Row * 3 + (Direction switch { 1 => 0, -1 => 1, _ => 2 });
    internal bool IsBalance => Row == -1;
    internal string Label => IsBalance ? Direction switch
    {
        < 0 => "Mix balance left",
        > 0 => "Mix balance right",
        _ => "Mix balance center"
    } : $"App {Row + 1} " + (Direction switch { 1 => "volume up", -1 => "volume down", _ => "mute" });

    internal static bool Contains(int id) => id is >= FirstId - 3 and < FirstId + MaxApps * 3;
    internal static bool IsVolumeStep(int id) => Contains(id) && (id - FirstId + 3) % 3 != 2;

    internal static IEnumerable<SpecificAppBinding> Enumerate(Settings settings)
    {
        if (settings.Hotkeys.Volume.MixBalance is { Valid: true } pair)
        {
            if (!string.IsNullOrWhiteSpace(pair.FavorLeft)) yield return new(-1, -1, "", pair.FavorLeft);
            if (!string.IsNullOrWhiteSpace(pair.FavorRight)) yield return new(-1, 1, "", pair.FavorRight);
            if (!string.IsNullOrWhiteSpace(pair.Reset)) yield return new(-1, 0, "", pair.Reset);
        }
        if (settings.Hotkeys.Volume.SpecificApps is not { } rows) yield break;
        for (int i = 0; i < Math.Min(rows.Count, MaxApps); ++i)
        {
            if (rows[i] is not { } row) continue;
            var group = row.Members == null ? null : row;
            if (!string.IsNullOrWhiteSpace(row.Up)) yield return new(i, 1, row.Target, row.Up, group);
            if (!string.IsNullOrWhiteSpace(row.Down)) yield return new(i, -1, row.Target, row.Down, group);
            if (!string.IsNullOrWhiteSpace(row.Mute)) yield return new(i, 0, row.Target, row.Mute, group);
        }
    }
}
