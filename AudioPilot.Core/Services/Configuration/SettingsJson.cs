using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using AudioPilot.Models;
using AudioPilot.Serialization;

namespace AudioPilot.Services.Configuration
{
    internal static class SettingsJson
    {
        internal static JsonSerializerOptions Options { get; } = CreateOptions(forImport: false);
        internal static JsonSerializerOptions ImportOptions { get; } = CreateOptions(forImport: true);

        // Derive preflight checks from the same JSON contract that reads the document.
        // This respects ignored members and JSON names without scanning CLR properties.
        internal static HashSet<string> GetImportPropertyNames<T>() =>
            ImportOptions.GetTypeInfo<T>().Properties.Select(static p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        private static JsonSerializerOptions CreateOptions(bool forImport)
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                WriteIndented = true,
                AllowDuplicateProperties = false,
                UnmappedMemberHandling = forImport ? JsonUnmappedMemberHandling.Disallow : JsonUnmappedMemberHandling.Skip,
                Converters = { new DefinedEnumJsonConverterFactory() },
            };
            if (!forImport) options.Converters.Add(new LocalConditionsConverter());
            options.TypeInfoResolver = JsonTypeInfoResolver.Combine(
                    new AudioPilotSettingsJsonContext(new JsonSerializerOptions(options)),
                    new DefaultJsonTypeInfoResolver())
                .WithAddedModifier(ConfigureRoutineTriggerSerialization);
            if (forImport)
            {
                // Ignored properties and extension data must not absorb invalid imports.
                options.TypeInfoResolver = options.TypeInfoResolver.WithAddedModifier(static typeInfo =>
                {
                    for (int index = typeInfo.Properties.Count - 1; index >= 0; index--)
                    {
                        JsonPropertyInfo property = typeInfo.Properties[index];
                        if (typeInfo.Type == typeof(AudioRoutine) && property.Name == nameof(AudioRoutine.Conditions))
                            property.Set = static (target, value) => ((AudioRoutine)target).Conditions =
                                value as RoutineConditions ?? throw new JsonException("Expected a routine conditions object.");
                        if (property.IsExtensionData || (property.Get == null && property.Set == null))
                        {
                            typeInfo.Properties.RemoveAt(index);
                        }
                    }
                });
            }
            options.MakeReadOnly();
            return options;
        }

        // Local profiles tolerate unrelated unknown settings. Dropping even one
        // requirement, including a nested one, could let an action run unexpectedly.
        // Keep an unreadable block intact across canonical rewrites and autosaves.
        private sealed class LocalConditionsConverter : JsonConverter<RoutineConditions>
        {
            public override bool HandleNull => true;

            public override RoutineConditions Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                var start = reader;
                try
                {
                    // Keep checks with missing targets on the same recovery path as
                    // unknown fields. Strict imports still validate the incoming values.
                    if (JsonSerializer.Deserialize(ref reader, ImportOptions.GetTypeInfo<RoutineConditions>()) is { RequiresRepair: false } conditions)
                        return conditions;
                }
                catch (JsonException)
                {
                    // Preserve only the invalid block. Never include its contents in diagnostics.
                }

                reader = start;
                JsonElement original = JsonElement.ParseValue(ref reader);
                ValidatePropertyNames(original);
                // The published desktop always wrote both fields, even when no
                // application was required. Only this exact empty pair is inert.
                if (original.ValueKind == JsonValueKind.Object &&
                    original.TryGetProperty("RunningAppPath", out var path) && path.ValueKind == JsonValueKind.String && path.ValueEquals("") &&
                    original.TryGetProperty("ApplicationMustBeRunning", out var required) && required.ValueKind == JsonValueKind.True)
                {
                    JsonObject remaining = original.Deserialize<JsonObject>()!;
                    remaining.Remove("RunningAppPath");
                    remaining.Remove("ApplicationMustBeRunning");
                    try
                    {
                        if (remaining.Deserialize(ImportOptions.GetTypeInfo<RoutineConditions>()) is { RequiresRepair: false } conditions)
                            return conditions;
                    }
                    catch (JsonException) { /* Preserve the full block if any other requirement is unreadable. */ }
                }
                return new RoutineConditions { Unreadable = original };
            }

            public override void Write(Utf8JsonWriter writer, RoutineConditions value, JsonSerializerOptions options)
            {
                if (value.Unreadable is { } original) original.WriteTo(writer);
                else JsonSerializer.Serialize(writer, value, ImportOptions.GetTypeInfo<RoutineConditions>());
            }
        }

        internal static void ConfigureRoutineTriggerSerialization(JsonTypeInfo typeInfo)
        {
            if (typeInfo.Type == typeof(RoutineConditions))
            {
                foreach (var property in typeInfo.Properties)
                {
                    if (property.Name is nameof(RoutineConditions.ForegroundTitlePattern) or nameof(RoutineConditions.ForegroundTitleMatchMode))
                        property.ShouldSerialize = static (obj, _) => ((RoutineConditions)obj).ForegroundTitlePattern.Length != 0;
                }
                return;
            }
            if (typeInfo.Type != typeof(RoutineTrigger))
            {
                return;
            }

            foreach (JsonPropertyInfo property in typeInfo.Properties)
            {
                property.ShouldSerialize = property.Name switch
                {
                    nameof(RoutineTrigger.EndTime) =>
                        static (obj, value) => value != null && obj is RoutineTrigger { Kind: RoutineTriggerKind.Scheduled },
                    nameof(RoutineTrigger.Activity) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.DeviceActivity },
                    nameof(RoutineTrigger.PowerSource) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.PowerSource },
                    nameof(RoutineTrigger.Device) or nameof(RoutineTrigger.DeviceTransition) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.DeviceAvailability },
                    nameof(RoutineTrigger.Website) =>
                        static (obj, _) => obj is RoutineTrigger
                        {
                            Kind: RoutineTriggerKind.Application,
                            ApplicationMode: ApplicationTriggerMode.WebsiteActive,
                        },
                    nameof(RoutineTrigger.AppPath) =>
                        static (obj, _) => obj is RoutineTrigger
                        {
                            Kind: RoutineTriggerKind.Application,
                            ApplicationMode: not ApplicationTriggerMode.WebsiteActive,
                        },
                    nameof(RoutineTrigger.ApplicationMode) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.Application },
                    nameof(RoutineTrigger.TitlePattern) or nameof(RoutineTrigger.TitleMatchMode) =>
                        static (obj, _) => obj is RoutineTrigger
                        {
                            Kind: RoutineTriggerKind.Application,
                            ApplicationMode: ApplicationTriggerMode.ProcessFocus,
                        },
                    nameof(RoutineTrigger.Time) or nameof(RoutineTrigger.Days)
                        or nameof(RoutineTrigger.TimeZoneId) or nameof(RoutineTrigger.NotifyBeforeRun) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.Scheduled },
                    nameof(RoutineTrigger.NetworkName) or nameof(RoutineTrigger.NetworkDirection) =>
                        static (obj, _) => obj is RoutineTrigger { Kind: RoutineTriggerKind.Network },
                    _ => property.ShouldSerialize,
                };
            }
        }

        /// <summary>Validates import property names without materializing a mutable tree. The caller owns the returned document.</summary>
        internal static JsonDocument ParseDocument(string json)
        {
            JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            try
            {
                ValidatePropertyNames(document.RootElement);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }

        private static void ValidatePropertyNames(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty property in node.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                    {
                        throw SettingsFailure.WithPresentation(new JsonException($"Duplicate JSON property: {property.Name}."),
                            "Validation_DuplicateJsonProperty", property.Name);
                    }

                    ValidatePropertyNames(property.Value);
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in node.EnumerateArray())
                {
                    ValidatePropertyNames(item);
                }
            }
        }

        internal static bool TryGetProperty(JsonElement document, string name, out JsonElement value)
        {
            foreach (JsonProperty property in document.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }
    }
}
