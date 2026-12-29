using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Configuration
{
    internal static class SettingsTransferService
    {
        internal const string SettingsArchiveEntryName = AppConstants.Files.SettingsFileName;
        private static readonly HashSet<string> AllowedTopLevelPropertyNames = SettingsJson.GetImportPropertyNames<Settings>();
        private static readonly HashSet<string> LocalStateFiles =
        [
            with(StringComparer.OrdinalIgnoreCase),
            AppConstants.Files.WindowPlacementFileName,
            AppConstants.Files.QuickPanelLayoutsFileName,
            AppConstants.Files.MicrophoneHoldRecoveryFileName,
            AppConstants.Files.UpdateCheckFileName,
            AppConstants.Files.UpdateNotificationFileName,
        ];

        internal static bool IsKnownSection(string name) => AllowedTopLevelPropertyNames.Contains(name);

        internal static bool IsSameActiveSettingsPath(string exportPath, string activeSettingsPath)
        {
            if (string.IsNullOrWhiteSpace(exportPath) || string.IsNullOrWhiteSpace(activeSettingsPath))
            {
                return false;
            }

            string fullExport = Path.GetFullPath(exportPath);
            string fullActive = Path.GetFullPath(activeSettingsPath);
            if (string.Equals(fullExport, fullActive, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string? resolvedExport = Cli.CliPathPolicy.ResolveExistingAncestors(fullExport);
            string? resolvedActive = Cli.CliPathPolicy.ResolveExistingAncestors(fullActive);
            return resolvedExport != null
                && resolvedActive != null
                && string.Equals(resolvedExport, resolvedActive, StringComparison.OrdinalIgnoreCase);
        }

        internal static void EnsureNotActiveSettingsPath(string exportPath, string activeSettingsPath)
        {
            if (IsSameActiveSettingsPath(exportPath, activeSettingsPath))
            {
                throw SettingsFailure.WithPresentation(
                    new InvalidDataException("Cannot export directly over the active settings.json file. Choose a different destination."),
                    "Validation_CannotExportOverActiveSettings");
            }
        }

        // A fallback can become authoritative again. Protect both owned locations, including
        // local window and recovery records, without reserving filenames in unrelated folders.
        internal static bool IsProfileFile(string path)
        {
            string name = Path.GetFileName(path);
            bool settings = name.Equals(AppConstants.Files.SettingsFileName, StringComparison.OrdinalIgnoreCase);
            if (!settings && !LocalStateFiles.Contains(name)) return false;

            var profile = AppDataPaths.ResolveProfile();
            bool Matches(string root) => IsSameActiveSettingsPath(path, Path.Combine(root, name));
            return settings || profile.Portable
                ? Matches(profile.Primary) || Matches(profile.Fallback)
                : Matches(AppDataPaths.GetLocalStateRoot());
        }

        internal static void ExportSettings(Settings settings, string path)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            string fullPath = Path.GetFullPath(path);
            bool isZip = IsZipPath(fullPath);
            bool isJson = IsJsonPath(fullPath);
            if (!isZip && !isJson)
            {
                throw SettingsFailure.WithPresentation(new NotSupportedException("Only .json and .zip settings files are supported."), "Validation_SettingsFileType");
            }

            SettingsSchema.EnsureWritableVersion(settings.SchemaVersion);
            if (isJson && IsProfileFile(fullPath))
                throw SettingsFailure.WithPresentation(new InvalidDataException("AudioPilot uses this file to store settings or local state. Choose a different export destination."),
                    "Validation_ExportProfileFile");
            string payload = SerializeSettings(settings);
            // Reject exports that our own import limits would reject, even when ZIP compression makes the file small.
            EnsureTransferTextSizeAllowed(payload);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (isZip)
            {
                AtomicFileWriter.Write(fullPath, tempPath =>
                {
                    ExportSettingsArchive(payload, tempPath);
                    EnsureImportFileSizeAllowed(tempPath);
                });
                return;
            }

            AtomicFileWriter.WriteAllText(fullPath, payload);
        }

        internal static string ReadImportText(string path, Func<string, string>? textFileReader = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);

            string fullPath = Path.GetFullPath(path);
            EnsureImportFileSizeAllowed(fullPath);

            if (IsZipPath(fullPath))
            {
                return ReadSettingsArchive(fullPath);
            }

            if (IsJsonPath(fullPath))
            {
                string text = (textFileReader ?? ReadTextFile)(fullPath);
                EnsureTransferTextSizeAllowed(text);
                return text;
            }

            throw SettingsFailure.WithPresentation(new NotSupportedException("Only .json and .zip settings files are supported."), "Validation_SettingsFileType");
        }

        internal static Settings ParseImportedSettings(string importJson, Settings? current, bool replaceImport)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(importJson);
            SettingsTransferService.EnsureTransferTextSizeAllowed(importJson);

            using JsonDocument document = SettingsJson.ParseDocument(importJson);
            JsonElement importDocument = document.RootElement;
            ValidateImportDocument(importDocument, replaceImport);

            Settings imported;
            if (replaceImport)
            {
                imported = importDocument.Deserialize<Settings>(SettingsJson.ImportOptions) ?? new Settings();
            }
            else
            {
                Settings baseline = current ?? new Settings();
                SettingsSchema.EnsureWritableVersion(baseline.SchemaVersion);
                JsonObject currentToken = JsonSerializer.SerializeToNode(baseline, SettingsJson.Options)!.AsObject();
                JsonNode? originalItems = currentToken[nameof(Settings.Routines)]?[nameof(RoutinesSettings.Items)];
                MergeSettings(currentToken, importDocument);
                // A local block may be preserved precisely because it fails strict import.
                // Never re-import it when the selected groups leave routines untouched.
                bool preserveItems = originalItems is JsonArray
                    && currentToken[nameof(Settings.Routines)] is JsonObject routines
                    && ReferenceEquals(originalItems, routines[nameof(RoutinesSettings.Items)])
                    && baseline.Routines.Items.Any(static item => item?.Conditions.Unreadable.HasValue == true);
                if (preserveItems) originalItems!.Parent!.AsObject().Remove(nameof(RoutinesSettings.Items));
                imported = currentToken.Deserialize<Settings>(SettingsJson.ImportOptions) ?? new Settings();
                if (preserveItems) imported.Routines.Items = RoutinesSettings.Clone(baseline.Routines).Items;
            }

            // Normalization recovers local files by resetting invalid IDs to Automatic.
            // An explicit import must not silently redirect commands to a different app.
            if (imported.Hotkeys?.Media?.PreferredPlayer is { Length: > 0 } player && !MediaPlayerPreference.IsValid(player))
                throw SettingsFailure.WithPresentation(new InvalidDataException("Invalid Hotkeys.Media.PreferredPlayer. Use a Windows media source ID or an empty string."),
                    "Validation_PreferredPlayerInvalid");
            SettingsValidationService.Normalize(imported);
            return imported;
        }

        internal static string SerializeSettings(Settings settings)
        {
            return JsonSerializer.Serialize(settings, SettingsJson.Options);
        }

        private static void MergeSettings(JsonObject target, JsonElement imported)
        {
            string? previousListenMonitorId = TryGetJsonString(target, nameof(HotkeysListenSettings.MonitorOutputDeviceId));
            bool importedListenMonitorId = false;
            bool importedListenMonitorStableId = false;

            foreach (JsonProperty property in imported.EnumerateObject())
            {
                string name = property.Name;
                JsonElement value = property.Value;
                string targetName = target.ContainsKey(name)
                    ? name
                    : target.FirstOrDefault(candidate => string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase)).Key ?? name;

                if (string.Equals(targetName, nameof(HotkeysListenSettings.MonitorOutputDeviceId), StringComparison.OrdinalIgnoreCase))
                {
                    importedListenMonitorId = value.ValueKind != JsonValueKind.Null;
                }
                else if (string.Equals(targetName, nameof(HotkeysListenSettings.MonitorOutputDeviceStableId), StringComparison.OrdinalIgnoreCase))
                {
                    importedListenMonitorStableId = true;
                }

                if (value.ValueKind == JsonValueKind.Null && target.ContainsKey(targetName))
                {
                    if (string.Equals(targetName, nameof(HotkeysListenSettings.MonitorOutputDeviceStableId), StringComparison.OrdinalIgnoreCase))
                    {
                        target[targetName] = null;
                    }

                    continue;
                }

                if (value.ValueKind == JsonValueKind.Object && target[targetName] is JsonObject targetObject)
                {
                    MergeSettings(targetObject, value);
                }
                else
                {
                    target[targetName] = value.Deserialize<JsonNode>();
                }
            }

            if (importedListenMonitorId && !importedListenMonitorStableId
                && target.ContainsKey(nameof(HotkeysListenSettings.MonitorOutputDeviceStableId)))
            {
                string? updatedListenMonitorId = TryGetJsonString(target, nameof(HotkeysListenSettings.MonitorOutputDeviceId));
                if (!string.Equals(previousListenMonitorId, updatedListenMonitorId, StringComparison.OrdinalIgnoreCase))
                {
                    target[nameof(HotkeysListenSettings.MonitorOutputDeviceStableId)] = null;
                }
            }
        }

        private static string? TryGetJsonString(JsonObject obj, string key)
        {
            return obj.TryGetPropertyValue(key, out JsonNode? node) && node is JsonValue value && value.TryGetValue(out string? text)
                ? text
                : null;
        }

        private static bool IsJsonPath(string path)
        {
            return string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsZipPath(string path)
        {
            return string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);
        }

        private static void ExportSettingsArchive(string payload, string fullPath)
        {
            using var stream = new FileStream(fullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            ZipArchiveEntry entry = archive.CreateEntry(SettingsArchiveEntryName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(payload);
        }

        private static string ReadSettingsArchive(string fullPath)
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            EnsureImportFileSizeAllowed(stream.Length);

            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            List<ZipArchiveEntry> entries = [.. archive.Entries
                .Where(entry =>
                    !string.IsNullOrEmpty(entry.Name)
                    && string.Equals(entry.FullName, SettingsArchiveEntryName, StringComparison.OrdinalIgnoreCase))];

            if (entries.Count == 0)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"The selected archive does not contain {SettingsArchiveEntryName} at the archive root."), "Message_TheSelectedArchiveDoesNotContain0", SettingsArchiveEntryName);
            }

            if (entries.Count > 1)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"The selected archive contains multiple {SettingsArchiveEntryName} entries."), "Message_TheSelectedArchiveContainsMultiple0Entries", SettingsArchiveEntryName);
            }

            if (entries[0].Length > AppConstants.Limits.MaxSettingsImportArchiveEntryBytes)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"The settings.json entry exceeds the {AppConstants.Limits.MaxSettingsImportArchiveEntryBytes / 1024} KB import limit."), "Message_TheSettingsJsonEntryExceedsThe0", AppConstants.Limits.MaxSettingsImportArchiveEntryBytes / 1024);
            }

            using Stream entryStream = entries[0].Open();
            return ReadBoundedText(entryStream, AppConstants.Limits.MaxSettingsImportArchiveEntryBytes);
        }

        internal static string ReadTextFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadBoundedText(stream, AppConstants.Limits.MaxSettingsImportFileBytes);
        }

        private static string ReadBoundedText(Stream stream, int maxBytes)
        {
            using var buffer = new MemoryStream();
            Span<byte> chunk = stackalloc byte[8192];
            while (true)
            {
                int count = stream.Read(chunk[..Math.Min(chunk.Length, maxBytes - (int)buffer.Length + 1)]);
                if (count == 0) break;
                if (buffer.Length + count > maxBytes)
                    throw SettingsFailure.WithPresentation(new InvalidDataException($"The selected data exceeds the {maxBytes / 1024} KB import limit."), "Message_TheSelectedDataExceedsThe0KB", maxBytes / 1024);
                buffer.Write(chunk[..count]);
            }
            string text = DecodeText(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
            EnsureTransferTextSizeAllowed(text);
            return text;
        }

        internal static string DecodeText(ReadOnlySpan<byte> data)
        {
            Encoding encoding = new UTF8Encoding(false, true);
            if (data.StartsWith<byte>([0xFF, 0xFE, 0x00, 0x00]))
            {
                encoding = new UTF32Encoding(false, false, true);
                data = data[4..];
            }
            else if (data.StartsWith<byte>([0x00, 0x00, 0xFE, 0xFF]))
            {
                encoding = new UTF32Encoding(true, false, true);
                data = data[4..];
            }
            else if (data.StartsWith<byte>([0xFF, 0xFE]))
            {
                encoding = new UnicodeEncoding(false, false, true);
                data = data[2..];
            }
            else if (data.StartsWith<byte>([0xFE, 0xFF]))
            {
                encoding = new UnicodeEncoding(true, false, true);
                data = data[2..];
            }
            else if (data.StartsWith<byte>([0xEF, 0xBB, 0xBF]))
            {
                data = data[3..];
            }
            try
            {
                return encoding.GetString(data);
            }
            catch (DecoderFallbackException ex)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException("The selected file contains invalid text encoding. Save it as UTF-8 and try again.", ex), "Message_TheSelectedFileContainsInvalidTextEncoding");
            }
        }

        internal static void EnsureTransferTextSizeAllowed(string payload)
        {
            if (Encoding.UTF8.GetByteCount(payload) > AppConstants.Limits.MaxSettingsImportFileBytes)
                throw SettingsFailure.WithPresentation(new InvalidDataException($"The selected data exceeds the {AppConstants.Limits.MaxSettingsImportFileBytes / 1024} KB transfer limit."), "Message_TheSelectedDataExceedsThe0KBText", AppConstants.Limits.MaxSettingsImportFileBytes / 1024);
        }

        private static void EnsureImportFileSizeAllowed(string fullPath) => EnsureImportFileSizeAllowed(new FileInfo(fullPath).Length);

        private static void EnsureImportFileSizeAllowed(long fileBytes)
        {
            if (fileBytes > AppConstants.Limits.MaxSettingsImportFileBytes)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"The selected file exceeds the {AppConstants.Limits.MaxSettingsImportFileBytes / 1024} KB import limit."), "Message_TheSelectedFileExceedsThe0KB", AppConstants.Limits.MaxSettingsImportFileBytes / 1024);
            }
        }

        private static void ValidateImportDocument(JsonElement document, bool replaceImport)
        {
            if (document.ValueKind != JsonValueKind.Object)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException("Imported settings must be a JSON object."), "Message_ImportedSettingsMustBeAJSONObject");
            }

            ValidateTopLevelProperties(document);
            ValidateSchema(document, replaceImport);
            ValidateImportedConstrainedValues(document);
        }

        private static void ValidateImportedConstrainedValues(JsonElement document)
        {
            if (SettingsJson.TryGetProperty(document, nameof(Settings.Diagnostics), out JsonElement diagnostics)
                && diagnostics.ValueKind == JsonValueKind.Object
                && SettingsJson.TryGetProperty(diagnostics, nameof(DiagnosticsSettings.LogLevel), out JsonElement logLevelElement)
                && logLevelElement.ValueKind == JsonValueKind.String)
            {
                string? rawLevel = logLevelElement.GetString()?.Trim();
                if (string.IsNullOrEmpty(rawLevel)
                    || rawLevel.Contains(',', StringComparison.Ordinal)
                    || rawLevel[0] is '+' or '-' or (>= '0' and <= '9')
                    || !Enum.TryParse(rawLevel, ignoreCase: true, out LogLevel parsedLevel)
                    || !Enum.IsDefined(parsedLevel))
                {
                    throw new InvalidDataException($"Imported settings contain an invalid Diagnostics.LogLevel value: '{rawLevel}'.");
                }
            }

            if (SettingsJson.TryGetProperty(document, nameof(Settings.DeviceSwitching), out JsonElement switching)
                && switching.ValueKind == JsonValueKind.Object)
            {
                foreach (string flowName in new[] { nameof(DeviceSwitchingSettings.Output), nameof(DeviceSwitchingSettings.Input) })
                {
                    if (!SettingsJson.TryGetProperty(switching, flowName, out JsonElement flow) || flow.ValueKind != JsonValueKind.Object) continue;
                    if (!SettingsJson.TryGetProperty(flow, nameof(DeviceSwitchingOutputSettings.SwitchRoles), out JsonElement roles) || roles.ValueKind != JsonValueKind.Array) continue;
                    foreach (JsonElement roleElement in roles.EnumerateArray())
                    {
                        string? role = roleElement.ValueKind == JsonValueKind.String ? roleElement.GetString()?.Trim() : null;
                        if (string.IsNullOrEmpty(role)
                            || (!role.Equals("Multimedia", StringComparison.OrdinalIgnoreCase)
                                && !role.Equals("Communications", StringComparison.OrdinalIgnoreCase)
                                && !role.Equals("Console", StringComparison.OrdinalIgnoreCase)))
                        {
                            throw new InvalidDataException($"Imported settings contain an invalid {flowName} switch role: '{roleElement}'.");
                        }
                    }
                }
            }

            if (SettingsJson.TryGetProperty(document, nameof(Settings.Routines), out JsonElement routines)
                && routines.ValueKind == JsonValueKind.Object
                && SettingsJson.TryGetProperty(routines, nameof(RoutinesSettings.DefaultTimeZoneId), out JsonElement tzElement)
                && tzElement.ValueKind == JsonValueKind.String)
            {
                string? tz = tzElement.GetString()?.Trim();
                if (!string.IsNullOrEmpty(tz))
                {
                    try
                    {
                        _ = TimeZoneInfo.FindSystemTimeZoneById(tz);
                    }
                    catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
                    {
                        throw new InvalidDataException($"Imported settings contain an invalid Routines.DefaultTimeZoneId value: '{tz}'.");
                    }
                }
            }
        }

        private static void ValidateTopLevelProperties(JsonElement document)
        {
            foreach (JsonProperty property in document.EnumerateObject())
            {
                if (!AllowedTopLevelPropertyNames.Contains(property.Name))
                {
                    throw SettingsFailure.WithPresentation(new InvalidDataException($"Imported settings contain an unsupported top-level property: {property.Name}."), "Message_ImportedSettingsContainAnUnsupportedTopLevel", property.Name);
                }
            }
        }

        private static void ValidateSchema(JsonElement document, bool replaceImport)
        {
            if (!SettingsJson.TryGetProperty(document, nameof(Settings.SchemaVersion), out JsonElement schemaToken))
            {
                if (replaceImport)
                {
                    throw SettingsFailure.WithPresentation(new InvalidDataException("Imported settings must include a valid SchemaVersion."), "Message_ImportedSettingsMustIncludeAValidSchemaVersion");
                }

                return;
            }

            if (schemaToken.ValueKind != JsonValueKind.String)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException("Imported settings SchemaVersion must be a string."), "Message_ImportedSettingsSchemaVersionMustBeAString");
            }

            string? schemaValue = schemaToken.GetString();
            if (string.IsNullOrWhiteSpace(schemaValue))
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException("Imported settings SchemaVersion cannot be empty."), "Message_ImportedSettingsSchemaVersionCannotBeEmpty");
            }

            Version importedSchemaVersion = ParseSchemaVersion(schemaValue, nameof(Settings.SchemaVersion));
            if (importedSchemaVersion > SettingsSchema.Current)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"Imported settings use unsupported schema version {schemaValue}. Current supported version is {Settings.CurrentSchemaVersion}."), "Message_ImportedSettingsUseUnsupportedSchemaVersion0", schemaValue, Settings.CurrentSchemaVersion);
            }

            if (importedSchemaVersion != SettingsSchema.Current)
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"Imported settings use unsupported schema version {schemaValue}. Expected {Settings.CurrentSchemaVersion}."), "Message_ImportedSettingsUseUnsupportedSchemaVersion0Text", schemaValue, Settings.CurrentSchemaVersion);
            }
        }

        private static Version ParseSchemaVersion(string value, string fieldName)
        {
            if (!Version.TryParse(value, out Version? parsed))
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"Imported settings {fieldName} must be a valid version string."), "Message_ImportedSettings0MustBeAValid", fieldName);
            }

            return parsed;
        }
    }
}
