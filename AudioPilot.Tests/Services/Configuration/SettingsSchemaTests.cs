using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class SettingsSchemaTests
{
    [Fact]
    public void CurrentVersionIsWritable()
    {
        SettingsSchema.EnsureWritableVersion(Settings.CurrentSchemaVersion);
        Assert.False(SettingsSchema.IsNewerVersion(Settings.CurrentSchemaVersion));
    }

    [Fact]
    public void ImportAcceptsCurrentSchemaAndPreservesWholeAndFractionalAudioValues()
    {
        Settings settings = SettingsTransferService.ParseImportedSettings("""
            {
              "SchemaVersion": "1.0.0",
              "Hotkeys": { "Media": { "SeekStepSeconds": 15 }, "Volume": { "OutputVolumeStepPercent": 7 } },
              "Routines": { "Items": [{ "Id": "quiet", "Name": "Quiet", "OutputVolumePercent": 12 }] }
            }
            """, current: null, replaceImport: true);
        Assert.Equal(Settings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(15m, settings.Hotkeys.Media.SeekStepSeconds);
        Assert.Equal(7m, settings.Hotkeys.Volume.OutputVolumeStepPercent);
        AudioRoutine routine = Assert.Single(settings.Routines.Items);
        Assert.Equal(12m, routine.OutputVolumePercent);

        settings.Hotkeys.Media.SeekStepSeconds = 0.5m;
        settings.Hotkeys.Volume.OutputVolumeStepPercent = 1.5m;
        routine.OutputVolumePercent = 12.5m;
        Settings restored = SettingsTransferService.ParseImportedSettings(
            SettingsTransferService.SerializeSettings(settings), current: null, replaceImport: true);

        Assert.Equal(0.5m, restored.Hotkeys.Media.SeekStepSeconds);
        Assert.Equal(1.5m, restored.Hotkeys.Volume.OutputVolumeStepPercent);
        Assert.Equal(12.5m, Assert.Single(restored.Routines.Items).OutputVolumePercent);
    }

    [Theory]
    [InlineData("1.2.0", true)]
    [InlineData("1.1.0", true)]
    [InlineData("0.9.0", false)]
    public void OnlyFutureVersionsAreReadOnly(string schemaVersion, bool newer)
    {
        Assert.Equal(newer, SettingsSchema.IsNewerVersion(schemaVersion));
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SettingsSchema.EnsureWritableVersion(schemaVersion));
        Assert.Contains(Settings.CurrentSchemaVersion, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-version")]
    public void RejectsInvalidVersion(string? schemaVersion)
    {
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SettingsSchema.EnsureWritableVersion(schemaVersion));
        Assert.Contains("version string", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
