using System.Text.Json.Serialization;

namespace AudioPilot.Models;

[JsonConverter(typeof(JsonStringEnumConverter<MidiIndicatorState>))]
public enum MidiIndicatorState
{
    Routine,
    AutomaticPaused,
    Deafen,
}

/// <summary>Output-only Note On indicator. A routine uses its persisted ID, independent of the display name.</summary>
public sealed record MidiIndicator(
    string Port, int Channel, int Note, MidiIndicatorState State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RoutineId = null)
{
    internal const int Limit = 32;

    internal bool IsValid => !string.IsNullOrWhiteSpace(Port) && Port.Length <= 31 && !Port.Any(char.IsControl)
        && Channel is >= 1 and <= 16 && Note is >= 0 and <= 127 && Enum.IsDefined(State)
        && (State == MidiIndicatorState.Routine
            ? !string.IsNullOrWhiteSpace(RoutineId) && RoutineId.Length <= 128 && !RoutineId.Any(char.IsControl)
            : RoutineId == null);

    internal uint Message(bool on) => MidiFeedbackMessages.Led((byte)Channel, Note, on);

    internal static bool ValidSet(IReadOnlyList<MidiIndicator>? indicators, IReadOnlyList<MidiVolumeMapping>? mappings)
    {
        if (indicators is not { Count: > 0 }) return true;
        if (indicators.Count > Limit) return false;
        for (int i = 0; i < indicators.Count; i++)
        {
            var led = indicators[i];
            if (led == null || !led.IsValid) return false;
            for (int j = 0; j < i; j++)
            {
                var other = indicators[j];
                if (led.Channel == other.Channel && led.Note == other.Note &&
                    string.Equals(led.Port.Trim(), other.Port.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            }

            if (mappings == null) continue;
            foreach (var mapping in mappings)
            {
                if (mapping is { Enabled: true } && led.Note == mapping.MuteNote &&
                    string.Equals(led.Port.Trim(), mapping.FeedbackPort?.Trim(), StringComparison.OrdinalIgnoreCase)
                    && MidiContinuousControlSyntax.TryParse(mapping.Control, out var binding)
                    && led.Channel == binding.Channel) return false;
            }
        }
        return true;
    }
}
