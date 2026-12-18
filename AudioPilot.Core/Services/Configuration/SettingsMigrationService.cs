using AudioPilot.Models;

namespace AudioPilot.Services.Configuration
{
    public readonly record struct SettingsMigrationResult(
        string OriginalSchemaVersion,
        string FinalSchemaVersion,
        IReadOnlyList<string> AppliedMigrations,
        bool IsSourceSchemaNewerThanCurrent)
    {
        public bool HasChanges => AppliedMigrations.Count > 0;
    }

    public static class SettingsMigrationService
    {
        private static readonly Version CurrentVersion = Version.Parse(Settings.CurrentSchemaVersion);

        internal static bool SupportsVersion(Version version) => version == CurrentVersion;

        internal static bool IsNewerVersion(string? schemaVersion) =>
            Version.TryParse(schemaVersion, out Version? version) && version > CurrentVersion;

        /// <summary>
        /// The initial schema has no upgrade steps. Reject older versions and report newer ones
        /// without rewriting their data. Writers must also call <see cref="EnsureWritableVersion"/>.
        /// </summary>
        public static SettingsMigrationResult MigrateToCurrent(Settings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            string originalVersion = settings.SchemaVersion ?? string.Empty;

            Version parsedOriginalVersion = ParseSchemaVersion(settings.SchemaVersion, nameof(Settings.SchemaVersion));
            bool sourceSchemaNewerThanCurrent = parsedOriginalVersion > CurrentVersion;

            if (parsedOriginalVersion < CurrentVersion)
            {
                throw SettingsFailure.WithPresentation(
                    new InvalidDataException($"Settings schema version {settings.SchemaVersion} is unsupported. Expected {Settings.CurrentSchemaVersion}."),
                    "Validation_SettingsSchemaUnsupported", settings.SchemaVersion, Settings.CurrentSchemaVersion);
            }

            return new SettingsMigrationResult(
                OriginalSchemaVersion: originalVersion,
                FinalSchemaVersion: settings.SchemaVersion ?? string.Empty,
                AppliedMigrations: [],
                IsSourceSchemaNewerThanCurrent: sourceSchemaNewerThanCurrent);
        }

        internal static void EnsureWritableVersion(string? schemaVersion)
        {
            Version sourceVersion = ParseSchemaVersion(schemaVersion, nameof(Settings.SchemaVersion));
            if (sourceVersion > CurrentVersion)
            {
                throw SettingsFailure.WithPresentation(
                    new InvalidDataException($"Settings schema {schemaVersion} belongs to a newer AudioPilot version. Update AudioPilot before saving these settings. This version supports schema {Settings.CurrentSchemaVersion}."),
                    "Validation_SettingsSchemaNewer", schemaVersion, Settings.CurrentSchemaVersion);
            }
        }

        private static Version ParseSchemaVersion(string? value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value) || !Version.TryParse(value, out Version? parsed))
            {
                throw SettingsFailure.WithPresentation(new InvalidDataException($"Settings {fieldName} must be a valid version string."),
                    "Validation_SettingsVersionInvalid", fieldName);
            }

            return parsed;
        }
    }
}
