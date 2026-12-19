using System.Text.Json.Serialization;

namespace AudioPilot.Models;

/// <summary>Optional level gate on a running application playback stream, measured in dBFS.</summary>
public sealed record PlaybackSignalSettings
{
    public const int MinimumThresholdDb = -60;
    public const int MaximumThresholdDb = -1;
    public const int MinimumQuietMilliseconds = 100;
    public const int MaximumQuietMilliseconds = 10000;
    public const int MaximumActiveMilliseconds = 5000;
    public const int MaximumCooldownMilliseconds = 30000;
    public const int HysteresisDb = 3;

    public const int MinimumReleaseThresholdDb = MinimumThresholdDb - HysteresisDb;

    public int ThresholdDb { get; init; } = -35;
    /// <summary>Null follows the activation threshold. Release requires a strictly lower level.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReleaseThresholdDb { get; init; }

    [JsonIgnore]
    public int EffectiveReleaseThresholdDb => ReleaseThresholdDb ?? ThresholdDb - HysteresisDb;

    internal string LevelSummary => ReleaseThresholdDb.HasValue
        ? $"≥ {ThresholdDb} / < {EffectiveReleaseThresholdDb} dBFS" : $"≥ {ThresholdDb} dBFS";

    public int QuietMilliseconds { get; init; } = 750;
    public int MinimumActiveMilliseconds { get; init; } = 100;
    public int CooldownMilliseconds { get; init; }

    internal bool HasValidThresholds => ThresholdDb is >= MinimumThresholdDb and <= MaximumThresholdDb
        && EffectiveReleaseThresholdDb >= MinimumReleaseThresholdDb && EffectiveReleaseThresholdDb < ThresholdDb;

    internal static bool IsTimingValid(int quiet, int minimum, int cooldown) =>
        quiet is >= MinimumQuietMilliseconds and <= MaximumQuietMilliseconds
        && minimum is >= 0 and <= MaximumActiveMilliseconds
        && cooldown is >= 0 and <= MaximumCooldownMilliseconds;

    [JsonIgnore]
    public bool IsValid => HasValidThresholds && IsTimingValid(QuietMilliseconds, MinimumActiveMilliseconds, CooldownMilliseconds);
}
