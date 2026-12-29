using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioPilot.Services.Configuration;

/// <summary>Omit an unused choice. When supplied, accept exactly one named option.</summary>
internal sealed class OptionalChoiceJsonConverter<T> : JsonConverter<T?> where T : struct, Enum
{
    public override bool HandleNull => true;

    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // Enum.TryParse alone combines comma-separated values even on non-flags enums.
        // A malformed condition must never turn into a different or absent requirement.
        if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } name &&
            Enum.TryParse<T>(name, ignoreCase: true, out var choice) &&
            string.Equals(name, Enum.GetName(choice), StringComparison.OrdinalIgnoreCase))
            return choice;
        throw new JsonException($"Expected a single {typeof(T).Name} option.");
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value == null) writer.WriteNullValue();
        else writer.WriteStringValue(Enum.GetName(value.Value) ?? throw new JsonException($"Undefined {typeof(T).Name} option."));
    }
}
