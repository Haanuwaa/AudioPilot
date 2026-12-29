using System.Text.Json;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class SettingsCompatibilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurrentFeatureSettingsSurviveImportCloneAndConcurrentSave(bool replace)
    {
        const string json = """
        {
          "DeviceSwitching": {
            "Output": { "MuteAllDefaults": true },
            "Input": { "MuteAllDefaults": false },
            "Fallback": {
              "Output": true, "Input": true, "IncludeCommunications": true,
              "ReturnOnReconnect": true, "SkipWhileRecording": false
            }
          },
          "App": { "ShowTrayInputStatus": true },
          "Overlay": { "CheckRoutingAfterSwitch": true },
          "Hotkeys": {
            "Media": { "PreferredPlayer": "MSEdge", "AllowPlayerFallback": true }
          },
          "Midi": {
            "VolumeControls": [{ "Id": "master", "Control": "Midi:Ch1:CC7", "TargetKind": "MainOutput" }],
            "IncludedPorts": ["Desk"],
            "ExcludedPorts": ["Loopback"],
            "Indicators": [{ "Port": "Desk", "Channel": 2, "Note": 45, "State": "Routine", "RoutineId": "music" }]
          },
          "Routines": { "Items": [{
            "Id": "music", "Name": "Music", "RestorePreviousAudioOnDeactivate": true,
            "Triggers": [{
              "Id": "signal", "Kind": "Application", "ApplicationMode": "PlaybackActive", "AppPath": "C:\\Apps\\Player.exe",
              "PlaybackSignal": { "ThresholdDb": -25, "QuietMilliseconds": 500, "MinimumActiveMilliseconds": 200, "CooldownMilliseconds": 250 }
            }],
            "AppAudioRules": [{ "AppPath": "C:\\Apps\\Game.exe", "VolumePercent": 40, "ReturnFadeMilliseconds": 250 }]
          }] }
        }
        """;
        var baseline = new Settings();
        var document = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        document[nameof(Settings.SchemaVersion)] = Settings.CurrentSchemaVersion;
        var imported = SettingsTransferService.ParseImportedSettings(document.ToJsonString(), baseline, replace);
        var patch = SettingsSavePatch.Capture(baseline, imported.Clone());
        var latest = new Settings();
        latest.App.Language = "ja";
        var merged = patch.Apply(latest);
        Assert.Equal("ja", merged.App.Language);
        AssertSavedValues(json, merged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportsRejectMisplacedMidiAndFallbackProperties(bool replaceImport)
    {
        foreach (string json in new[]
        {
            """{"SchemaVersion":"1.0.0","Hotkeys":{"Volume":{"MidiControls":[]}}}""",
            """{"SchemaVersion":"1.0.0","Hotkeys":{"Midi":{"IncludedPorts":[]}}}""",
            """{"SchemaVersion":"1.0.0","DeviceSwitching":{"FallbackOutput":true}}""",
        })
        {
            Assert.Throws<JsonException>(() => SettingsTransferService.ParseImportedSettings(json, new Settings(), replaceImport));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Version100_ImportsPreserveSavedValues(bool replaceImport)
    {
        string fixture = ReadVersion100Fixture();

        Settings imported = SettingsTransferService.ParseImportedSettings(fixture, new Settings(), replaceImport);
        Assert.False(imported.Overlay.CheckRoutingAfterSwitch);
        Assert.False(imported.App.ShowTrayInputStatus);
        Assert.False(imported.DeviceSwitching.Output.MuteAllDefaults);
        Assert.True(imported.DeviceSwitching.Input.MuteAllDefaults);

        AssertSavedValues(fixture, imported.Clone());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Version100_LoadSaveAndReload_PreserveSavedValuesAndOriginalBackup(bool recoverFromBackup)
    {
        using var workspace = new TestSettingsWorkspace(nameof(SettingsCompatibilityTests));
        string fixture = ReadVersion100Fixture();
        string path = Path.Combine(workspace.PrimaryDir, "settings.json");
        string sourcePath = recoverFromBackup ? Path.Combine(workspace.PrimaryDir, "backups", "settings.json.bak") : path;
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        File.WriteAllText(sourcePath, fixture);
        var service = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);

        Settings loaded = service.LoadSettings();
        AssertSavedValues(fixture, loaded);
        service.SaveSettings(loaded);
        string firstSave = File.ReadAllText(path);
        AssertSavedValues(fixture, service.LoadSettings());

        Assert.Equal(firstSave, File.ReadAllText(path));
        Assert.Equal(fixture, File.ReadAllText(Path.Combine(workspace.PrimaryDir, "backups", "settings.json.bak")));
    }

    [Fact]
    public void CanonicalSavePreservesVolumeCeilingAndBacksUpOriginal()
    {
        using var workspace = new TestSettingsWorkspace(nameof(SettingsCompatibilityTests));
        string path = Path.Combine(workspace.PrimaryDir, "settings.json");
        const string json = """
            {
              "schemaVersion": "1.0.0",
              "routines": {
                "items": [{ "Id": "quiet", "Name": "Quiet", "Enabled": true,
                  "OutputVolumePercent": 60, "OutputVolumeLowerOnly": true }]
              },
              "Hotkeys": { "Media": { "NowPlaying": "Ctrl+Alt+Shift+F9" } }
            }
            """;
        File.WriteAllText(path, json);
        var service = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);

        Settings preview = service.LoadSettingsReadOnly(allowRecovery: false);
        Assert.True(Assert.Single(preview.Routines.Items).OutputVolumeLowerOnly);
        Assert.Equal(json, File.ReadAllText(path));

        Settings loaded = service.LoadSettings();
        Assert.Equal(Settings.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal("Ctrl+Alt+Shift+F9", loaded.Hotkeys.Media.NowPlaying);
        Assert.Equal(json, File.ReadAllText(Path.Combine(workspace.PrimaryDir, "backups", "settings.json.bak")));
        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement routines = saved.RootElement.GetProperty("Routines");
        Assert.True(routines.GetProperty("Items")[0].GetProperty("OutputVolumeLowerOnly").GetBoolean());
        AudioRoutine reloaded = Assert.Single(service.LoadSettings().Routines.Items);
        Assert.True(reloaded.OutputVolumeLowerOnly);
        Assert.Equal(60m, reloaded.OutputVolumePercent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FutureSettingsStayReadOnlyAndCannotBeImported(bool replace)
    {
        const string json = """
            {"SchemaVersion":"1.1.0","Routines":{"Items":[{"Name":"Guarded","Enabled":true,"OutputVolumePercent":60}]}}
            """;
        using var workspace = new TestSettingsWorkspace(nameof(SettingsCompatibilityTests));
        string path = Path.Combine(workspace.PrimaryDir, "settings.json");
        File.WriteAllText(path, json);
        var service = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);

        Settings loaded = service.LoadSettings();
        Assert.Equal("1.1.0", loaded.SchemaVersion);
        Assert.Empty(loaded.Routines.Items);
        Assert.Throws<InvalidDataException>(() => service.SaveSettings(new Settings()));
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(json, new Settings(), replace));
        Assert.Equal(json, File.ReadAllText(path));
    }

    private static string ReadVersion100Fixture()
    {
        using Stream stream = typeof(SettingsCompatibilityTests).Assembly.GetManifestResourceStream("AudioPilot.Tests.Fixtures.Settings.1.0.0.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void AssertSavedValues(string fixture, Settings settings)
    {
        using JsonDocument expected = JsonDocument.Parse(fixture);
        using JsonDocument actual = JsonDocument.Parse(SettingsTransferService.SerializeSettings(settings));
        AssertValues(expected.RootElement, actual.RootElement);
    }

    private static void AssertValues(JsonElement expected, JsonElement actual, string path = "$")
    {
        Assert.True(expected.ValueKind == actual.ValueKind, $"{path}: expected {expected.ValueKind}, actual {actual.ValueKind}");
        if (expected.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in expected.EnumerateObject())
            {
                Assert.True(actual.TryGetProperty(property.Name, out JsonElement value), $"Missing persisted key: {path}.{property.Name}");
                AssertValues(property.Value, value, $"{path}.{property.Name}");
            }
        }
        else if (expected.ValueKind == JsonValueKind.Array)
        {
            Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
            for (int index = 0; index < expected.GetArrayLength(); index++)
            {
                AssertValues(expected[index], actual[index], $"{path}[{index}]");
            }
        }
        else
        {
            Assert.True(JsonElement.DeepEquals(expected, actual), $"{path}: expected {expected}, actual {actual}");
        }
    }
}
