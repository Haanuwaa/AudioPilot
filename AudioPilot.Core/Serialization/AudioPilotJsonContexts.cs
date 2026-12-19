using System.Text.Json.Serialization;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Updates;

namespace AudioPilot.Serialization
{
    [JsonSourceGenerationOptions(
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(SingleInstanceCommandResult))]
    internal sealed partial class AudioPilotPipeResponseJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(CliCommand.PipePayloadEnvelope))]
    internal sealed partial class AudioPilotPipeRequestJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions]
    [JsonSerializable(typeof(SavedWindowPlacement))]
    [JsonSerializable(typeof(QuickPanelLayouts))]
    [JsonSerializable(typeof(UpdateCheckSnapshot))]
    internal sealed partial class AudioPilotLocalStateJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(
        PropertyNameCaseInsensitive = true,
        WriteIndented = true)]
    [JsonSerializable(typeof(Settings))]
    [JsonSerializable(typeof(AudioRoutine))]
    [JsonSerializable(typeof(List<AudioRoutine>))]
    [JsonSerializable(typeof(IReadOnlyList<AudioRoutine>))]
    [JsonSerializable(typeof(IEnumerable<AudioRoutine>))]
    [JsonSerializable(typeof(List<MidiVolumeMapping>))]
    internal sealed partial class AudioPilotSettingsJsonContext : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(List<MidiVolumeMapping>))]
    internal sealed partial class AudioPilotMidiControlsJsonContext : JsonSerializerContext;
}
