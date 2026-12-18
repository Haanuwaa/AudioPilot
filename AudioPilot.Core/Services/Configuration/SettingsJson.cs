using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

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

        internal static void ConfigureRoutineTriggerSerialization(JsonTypeInfo typeInfo)
        {
            if (typeInfo.Type != typeof(Models.RoutineTrigger))
            {
                return;
            }

            foreach (JsonPropertyInfo property in typeInfo.Properties)
            {
                property.ShouldSerialize = property.Name switch
                {
                    nameof(Models.RoutineTrigger.Device) or nameof(Models.RoutineTrigger.DeviceTransition) =>
                        static (obj, _) => obj is Models.RoutineTrigger { Kind: Models.RoutineTriggerKind.DeviceAvailability },
                    nameof(Models.RoutineTrigger.Website) =>
                        static (obj, _) => obj is Models.RoutineTrigger
                        {
                            Kind: Models.RoutineTriggerKind.Application,
                            ApplicationMode: Models.ApplicationTriggerMode.WebsiteActive,
                        },
                    nameof(Models.RoutineTrigger.AppPath) =>
                        static (obj, _) => obj is Models.RoutineTrigger
                        {
                            Kind: Models.RoutineTriggerKind.Application,
                            ApplicationMode: not Models.ApplicationTriggerMode.WebsiteActive,
                        },
                    nameof(Models.RoutineTrigger.ApplicationMode) =>
                        static (obj, _) => obj is Models.RoutineTrigger { Kind: Models.RoutineTriggerKind.Application },
                    nameof(Models.RoutineTrigger.TitlePattern) or nameof(Models.RoutineTrigger.TitleMatchMode) =>
                        static (obj, _) => obj is Models.RoutineTrigger
                        {
                            Kind: Models.RoutineTriggerKind.Application,
                            ApplicationMode: Models.ApplicationTriggerMode.ProcessFocus,
                        },
                    nameof(Models.RoutineTrigger.Time) or nameof(Models.RoutineTrigger.Days)
                        or nameof(Models.RoutineTrigger.TimeZoneId) or nameof(Models.RoutineTrigger.NotifyBeforeRun) =>
                        static (obj, _) => obj is Models.RoutineTrigger { Kind: Models.RoutineTriggerKind.Scheduled },
                    nameof(Models.RoutineTrigger.NetworkName) or nameof(Models.RoutineTrigger.NetworkDirection) =>
                        static (obj, _) => obj is Models.RoutineTrigger { Kind: Models.RoutineTriggerKind.Network },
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
