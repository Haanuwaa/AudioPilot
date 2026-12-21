using AudioPilot.Models;

namespace AudioPilot.Services.Configuration;

internal static class SettingsSchema
{
    internal static readonly Version Current = Version.Parse(Settings.CurrentSchemaVersion);

    internal static bool IsNewerVersion(string? schemaVersion) =>
        schemaVersion != Settings.CurrentSchemaVersion && Version.TryParse(schemaVersion, out Version? version) && version > Current;

    // A future document can be opened read-only. Only the initial schema can be edited or exported.
    internal static void EnsureWritableVersion(string? schemaVersion)
    {
        if (schemaVersion == Settings.CurrentSchemaVersion) return;
        if (!Version.TryParse(schemaVersion, out Version? version))
        {
            throw SettingsFailure.WithPresentation(new InvalidDataException($"Settings {nameof(Settings.SchemaVersion)} must be a valid version string."),
                "Validation_SettingsVersionInvalid", nameof(Settings.SchemaVersion));
        }

        if (version > Current)
        {
            throw SettingsFailure.WithPresentation(
                new InvalidDataException($"Settings schema {schemaVersion} belongs to a newer AudioPilot version. Update AudioPilot before saving these settings. This version supports schema {Settings.CurrentSchemaVersion}."),
                "Validation_SettingsSchemaNewer", schemaVersion, Settings.CurrentSchemaVersion);
        }

        if (version < Current)
        {
            throw SettingsFailure.WithPresentation(
                new InvalidDataException($"Settings schema version {schemaVersion} is unsupported. Expected {Settings.CurrentSchemaVersion}."),
                "Validation_SettingsSchemaUnsupported", schemaVersion, Settings.CurrentSchemaVersion);
        }
    }
}
