using System.IO.Compression;
using System.Text.Json;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Configuration;

public sealed class SettingsTransferServiceTests : IDisposable
{
    private readonly TestSettingsWorkspace _workspace;

    public SettingsTransferServiceTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(SettingsTransferServiceTests));
    }

    [Theory]
    [InlineData("99.0.0", "json")]
    [InlineData("99.0.0", "zip")]
    [InlineData("0.9.0", "json")]
    [InlineData("invalid", "zip")]
    public void ExportSettings_RejectsUnsupportedSchemaWithoutTouchingDestination(string schema, string extension)
    {
        var settings = new Settings { SchemaVersion = schema };
        string path = Path.Combine(_workspace.Root, $"existing.{extension}");
        File.WriteAllText(path, "keep original");
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.ExportSettings(settings, path));
        Assert.Equal("keep original", File.ReadAllText(path));

        string directory = Path.Combine(_workspace.Root, "not-created");
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.ExportSettings(settings, Path.Combine(directory, $"export.{extension}")));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void EnsureNotActiveSettingsPath_RejectsJunctionAliasToSettingsDirectory()
    {
        string targetDir = Path.Combine(_workspace.Root, "real-settings");
        Directory.CreateDirectory(targetDir);
        string activeSettings = Path.Combine(targetDir, "settings.json");
        File.WriteAllText(activeSettings, "{}");

        string junctionDir = Path.Combine(_workspace.Root, "linked-settings");
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionDir}\" \"{targetDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        Assert.NotNull(process);
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);

        string aliasedPath = Path.Combine(junctionDir, "settings.json");
        Assert.True(SettingsTransferService.IsSameActiveSettingsPath(aliasedPath, activeSettings));
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.EnsureNotActiveSettingsPath(aliasedPath, activeSettings));
    }

    [Fact]
    public void ReadTextFile_EnforcesLimitWithoutRelyingOnAnEarlierFileSizeCheck()
    {
        string path = Path.Combine(_workspace.Root, "oversized.json");
        File.WriteAllText(path, new string('x', AppConstants.Limits.MaxSettingsImportFileBytes + 1));
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.ReadTextFile(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadImportText_RejectsInvalidUtf8InsteadOfReplacingData(bool byteOrderMark)
    {
        string path = Path.Combine(_workspace.Root, "invalid.json");
        File.WriteAllBytes(path, byteOrderMark ? [0xEF, 0xBB, 0xBF, 0x22, 0xC3, 0x28, 0x22] : [0x22, 0xC3, 0x28, 0x22]);
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ReadImportText(path));
        Assert.IsType<System.Text.DecoderFallbackException>(error.InnerException);
    }

    [Theory]
    [InlineData(65001, false)]
    [InlineData(1200, false)]
    [InlineData(1200, true)]
    [InlineData(1201, true)]
    [InlineData(12000, false)]
    [InlineData(12001, true)]
    public void ReadImportText_PreservesUnicodeForJsonAndZip(int codePage, bool zip)
    {
        const string payload = "{\"Label\":\"Écoute \\uD83C\\uDFA7\",\"App\":{\"Theme\":\"Dark\"}}";
        string path = Path.Combine(_workspace.Root, zip ? "unicode.zip" : "unicode.json");
        if (zip)
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry("settings.json").Open(), System.Text.Encoding.GetEncoding(codePage));
            writer.Write(payload);
        }
        else File.WriteAllText(path, payload, System.Text.Encoding.GetEncoding(codePage));
        Assert.Equal(payload, SettingsTransferService.ReadImportText(path));
    }

    [Theory]
    [InlineData("json")]
    [InlineData("zip")]
    public void LargeRoutineCollection_ExportsAndImportsWithinTheSameLimit(string extension)
    {
        var settings = new Settings
        {
            Routines = new()
            {
                Items = [.. Enumerable.Range(0, 250).Select(index => new AudioRoutine
            {
                Id = $"routine-{index}", Name = $"Écoute {index}", MasterVolumePercent = 45,
                Triggers = [.. Enumerable.Range(0, 16).Select(trigger => new RoutineTrigger
                {
                    Id = $"trigger-{trigger}", Kind = RoutineTriggerKind.Network, NetworkName = $"Network {trigger}",
                })],
            })]
            },
        };
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(SettingsTransferService.SerializeSettings(settings)) > 256 * 1024);
        string path = Path.Combine(_workspace.Root, $"large.{extension}");
        SettingsTransferService.ExportSettings(settings, path);
        Settings imported = SettingsTransferService.ParseImportedSettings(SettingsTransferService.ReadImportText(path), null, true);
        Assert.Equal(250, imported.Routines.Items.Count);
        Assert.All(imported.Routines.Items, routine => Assert.Equal(16, routine.Triggers.Count));
        Assert.Equal("Écoute 249", imported.Routines.Items[^1].Name);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("zip")]
    public void OversizedExport_DoesNotReplaceExistingDestination(string extension)
    {
        string path = Path.Combine(_workspace.Root, $"existing.{extension}");
        File.WriteAllText(path, "keep original");
        var settings = new Settings { Routines = new() { Items = [new() { Name = new string('é', AppConstants.Limits.MaxSettingsImportFileBytes / 2 + 1) }] } };
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.ExportSettings(settings, path));
        Assert.Equal("keep original", File.ReadAllText(path));
        string atLimit = new('é', AppConstants.Limits.MaxSettingsImportFileBytes / 2);
        SettingsTransferService.EnsureTransferTextSizeAllowed(atLimit);
        Assert.Throws<InvalidDataException>(() => SettingsTransferService.EnsureTransferTextSizeAllowed(atLimit + "x"));
    }

    [Fact]
    public void ExportSettings_WritesJsonFile()
    {
        var settings = BuildSettings();
        string jsonPath = Path.Combine(_workspace.Root, AppConstants.Files.SettingsFileName);

        SettingsTransferService.ExportSettings(settings, jsonPath);

        Assert.True(File.Exists(jsonPath));
        string json = File.ReadAllText(jsonPath);
        Assert.Contains("\"Theme\": \"Dark\"", json, StringComparison.Ordinal);
        Assert.Contains("\"DeviceSwitching\":", json, StringComparison.Ordinal);
        Assert.Contains("\"Routines\":", json, StringComparison.Ordinal);
        Assert.Contains("\"PlayAppSounds\": false", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportSettings_WritesZipArchiveWithSettingsEntry()
    {
        var settings = BuildSettings();
        string zipPath = Path.Combine(_workspace.Root, "settings-export.zip");

        SettingsTransferService.ExportSettings(settings, zipPath);

        Assert.True(File.Exists(zipPath));

        using var archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry entry = Assert.Single(archive.Entries, archiveEntry => archiveEntry.FullName == SettingsTransferService.SettingsArchiveEntryName);

        using var reader = new StreamReader(entry.Open());
        string json = reader.ReadToEnd();
        using var exported = JsonDocument.Parse(json);
        Assert.True(exported.RootElement.GetProperty("Startup").GetProperty("Enabled").GetBoolean());
        Assert.Contains("\"Routine 1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"PlayAppSounds\": false", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadImportText_ReadsSettingsJsonFromZipArchive()
    {
        string zipPath = Path.Combine(_workspace.Root, "settings-import.zip");

        using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry(SettingsTransferService.SettingsArchiveEntryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{\"App\":{\"Theme\":\"Light\"},\"Startup\":{\"Enabled\":true}}");
        }

        string json = SettingsTransferService.ReadImportText(zipPath);

        Assert.Contains("\"Theme\":\"Light\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadImportText_ThrowsWhenZipMissingSettingsEntry()
    {
        string zipPath = Path.Combine(_workspace.Root, "invalid-settings.zip");

        using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("nested/settings.json");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("{}");
        }

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ReadImportText(zipPath));

        Assert.Contains(SettingsTransferService.SettingsArchiveEntryName, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadImportText_ThrowsWhenJsonFileExceedsSizeLimit()
    {
        string jsonPath = Path.Combine(_workspace.Root, "oversized-settings.json");
        string oversizedContent = new('a', AppConstants.Limits.MaxSettingsImportFileBytes + 1);
        File.WriteAllText(jsonPath, oversizedContent);

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ReadImportText(jsonPath));

        Assert.Contains("import limit", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadImportText_ThrowsWhenZipEntryExceedsSizeLimit()
    {
        string zipPath = Path.Combine(_workspace.Root, "oversized-settings.zip");

        using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry(SettingsTransferService.SettingsArchiveEntryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(new string('a', AppConstants.Limits.MaxSettingsImportArchiveEntryBytes + 1));
        }

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ReadImportText(zipPath));

        Assert.Contains("settings.json entry exceeds", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseImportedSettings_ReplaceModeNormalizesImportedSettings()
    {
        const string importJson = """
        {
          "SchemaVersion": "1.0.0",
          "DeviceSwitching": {
            "Output": {
              "SwitchRoles": []
            }
          },
          "Routines": {
            "Items": [
              {
                "Id": "routine-1",
                "Name": "Routine 1",
                "Enabled": true,
                "OutputDeviceId": "out-1",
                "OutputDeviceName": "Speakers",
                "Hotkey": "Ctrl+Alt+R"
              }
            ]
          },
          "App": {
            "Theme": "Light"
          },
          "Startup": {
            "Enabled": true
          }
        }
        """;

        Settings imported = SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: true);

        Assert.Equal(AppTheme.Light, imported.App.Theme);
        Assert.True(imported.Startup.Enabled);
        Assert.True(imported.App.PlayAppSounds);
        Assert.Equal(["Multimedia", "Communications", "Console"], imported.DeviceSwitching.Output.SwitchRoles);
        AudioRoutine routine = Assert.Single(imported.Routines.Items);
        Assert.Equal("Routine 1", routine.Name);
        Assert.Equal("Ctrl+Alt+R", routine.Hotkey);
    }

    [Fact]
    public void ParseImportedSettings_ReplaceMode_RejectsOlderSchemaVersion()
    {
        const string importJson = """
        {
          "SchemaVersion": "0.9.0",
          "App": {
            "Theme": "Light"
          },
          "Startup": {
            "Enabled": true
          }
        }
        """;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: true));

        Assert.Contains("unsupported schema version", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseImportedSettings_MergeMode_ReplacesRoutinesFromImport()
    {
        const string importJson = """
        {
            "Routines": {
                "Items": [
                    {
                        "Id": "routine-imported",
                        "Name": "Imported Routine",
                        "Enabled": true,
                        "InputDeviceId": "in-2",
                        "InputDeviceName": "Boom Mic",
                        "Hotkey": "Ctrl+Alt+I"
                    }
                ]
            }
        }
        """;

        Settings imported = SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: false);

        AudioRoutine routine = Assert.Single(imported.Routines.Items);
        Assert.Equal("routine-imported", routine.Id);
        Assert.Equal("Imported Routine", routine.Name);
        Assert.Equal("Ctrl+Alt+I", routine.Hotkey);
        Assert.Equal("in-2", routine.InputDeviceId);
        Assert.False(imported.App.PlayAppSounds);
    }

    [Theory]
    [InlineData("Routines", "items")]
    [InlineData("routines", "Items")]
    [InlineData("routines", "items")]
    public void ParseImportedSettings_MergeMode_ReplacesArraysRegardlessOfPropertyCasing(string rootProperty, string itemsProperty)
    {
        Settings current = BuildSettings();
        string importJson = $$"""
        {
            "{{rootProperty}}": {
                "{{itemsProperty}}": []
            }
        }
        """;

        Settings imported = SettingsTransferService.ParseImportedSettings(importJson, current, replaceImport: false);

        Assert.Empty(imported.Routines.Items);
        Assert.Single(current.Routines.Items);
        Assert.Equal(current.DeviceSwitching.Output.CycleDevices.Count, imported.DeviceSwitching.Output.CycleDevices.Count);
    }

    [Fact]
    public void ParseImportedSettings_MergeMode_ClearsNullableMonitorOutputStableIdWhenImportSetsNull()
    {
        Settings current = BuildSettings();
        current.Hotkeys.Listen.MonitorOutputDeviceId = "out-1";
        current.Hotkeys.Listen.MonitorOutputDeviceName = "Speakers";
        current.Hotkeys.Listen.MonitorOutputDeviceStableId = "stable-out-1";

        const string importJson = """
        {
          "Hotkeys": {
            "Listen": {
              "MonitorOutputDeviceId": "",
              "MonitorOutputDeviceName": "",
              "MonitorOutputDeviceStableId": null
            }
          }
        }
        """;

        Settings imported = SettingsTransferService.ParseImportedSettings(importJson, current, replaceImport: false);

        Assert.Equal(string.Empty, imported.Hotkeys.Listen.MonitorOutputDeviceId);
        Assert.Equal(string.Empty, imported.Hotkeys.Listen.MonitorOutputDeviceName);
        Assert.Null(imported.Hotkeys.Listen.MonitorOutputDeviceStableId);
    }

    [Fact]
    public void ParseImportedSettings_MergeMode_RejectsOlderSchemaVersion_WhenProvided()
    {
        const string importJson = """
        {
          "SchemaVersion": "0.9.0",
          "App": {
            "Theme": "Light"
          }
        }
        """;

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: false));

        Assert.Contains("unsupported schema version", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseImportedSettings_ThrowsWhenSchemaVersionMissingForReplaceImport()
    {
        const string importJson = """
        {
          "App": {
            "Theme": "Light"
          }
        }
        """;

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: true));

        Assert.Contains("SchemaVersion", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseImportedSettings_ThrowsWhenSchemaVersionIsNewerThanSupported()
    {
        const string importJson = """
        {
          "SchemaVersion": "99.0.0",
          "App": {
            "Theme": "Light"
          }
        }
        """;

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: true));

        Assert.Contains("unsupported schema version", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseImportedSettings_ThrowsWhenUnknownTopLevelPropertyIsPresent()
    {
        const string importJson = """
        {
          "SchemaVersion": "1.0.0",
          "UnexpectedProperty": true,
          "App": {
            "Theme": "Light"
          }
        }
        """;

        var exception = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replaceImport: true));

        Assert.Contains("unsupported top-level property", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExportSettings_RejectsUnsupportedExtensionWithoutCreatingDirectory()
    {
        string directory = Path.Combine(_workspace.Root, "unsupported-ext-dir");
        string path = Path.Combine(directory, "settings.txt");

        Assert.Throws<NotSupportedException>(() => SettingsTransferService.ExportSettings(BuildSettings(), path));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public void EnsureNotActiveSettingsPath_RejectsExportingOverActiveSettingsFile()
    {
        string activePath = Path.Combine(_workspace.Root, AppConstants.Files.SettingsFileName);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => SettingsTransferService.EnsureNotActiveSettingsPath(activePath, activePath));
        string dialogText = SettingsFailure.ForDialog(ex, new("Message_FailedToExportSettingsTo0", "settings.json"), includeContext: true)(AudioPilot.Localization.LocalizationService.English);
        Assert.Contains("active settings.json", dialogText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Only .json and .zip", dialogText, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidPlayerCannotSilentlyChangeRoutingToAutomatic(bool replace)
    {
        var current = BuildSettings();
        current.Hotkeys.Media.PreferredPlayer = "MSEdge";
        foreach (string id in new[] { " ", " player", "player\nid", "Private;PrivateBrowsingAUMID", new string('x', 513) })
        {
            string json = JsonSerializer.Serialize(new { SchemaVersion = Settings.CurrentSchemaVersion, hotkeys = new { media = new { preferredplayer = id } } });
            var error = Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(json, current, replace));
            Assert.Contains("Hotkeys.Media.PreferredPlayer", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Private", error.Message, StringComparison.Ordinal);
        }
        Assert.Equal("MSEdge", current.Hotkeys.Media.PreferredPlayer);
        var automatic = SettingsTransferService.ParseImportedSettings("""{"SchemaVersion":"1.0.0","Hotkeys":{"Media":{"PreferredPlayer":""}}}""", current, replace);
        Assert.Empty(automatic.Hotkeys.Media.PreferredPlayer);
    }

    [Theory]
    [InlineData("""{"SchemaVersion":"1.0.0","Diagnostics":{"LogLevel":"Verbose"}}""")]
    [InlineData("""{"SchemaVersion":"1.0.0","Diagnostics":{"LogLevel":"Info, Error"}}""")]
    [InlineData("""{"SchemaVersion":"1.0.0","Diagnostics":{"LogLevel":"Debug, Info"}}""")]
    [InlineData("""{"SchemaVersion":"1.0.0","DeviceSwitching":{"Output":{"SwitchRoles":["InvalidRole"]}}}""")]
    [InlineData("""{"SchemaVersion":"1.0.0","DeviceSwitching":{"Input":{"SwitchRoles":["Bogus"]}}}""")]
    [InlineData("""{"SchemaVersion":"1.0.0","Routines":{"DefaultTimeZoneId":"Not/A_Real_Zone"}}""")]
    public void ParseImportedSettings_RejectsInvalidConstrainedStringValues(string importJson)
    {
        foreach (bool replace in new[] { false, true })
        {
            Assert.Throws<InvalidDataException>(() => SettingsTransferService.ParseImportedSettings(importJson, BuildSettings(), replace));
        }
    }

    [Fact]
    public void Normalize_StripsNullCycleDevicesAndHandlesNullTriggerDays()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices = [null!, new CycleDevice { Id = " out-1 ", Name = " Speakers " }];
        settings.Routines.Items =
        [
            new AudioRoutine
            {
                Id = "r1",
                Name = "Schedule",
                MasterVolumePercent = 50,
                Triggers = [new RoutineTrigger { Id = "t1", Kind = RoutineTriggerKind.Scheduled, Days = null! }],
            }
        ];

        SettingsValidationService.Normalize(settings);

        CycleDevice device = Assert.Single(settings.DeviceSwitching.Output.CycleDevices);
        Assert.Equal("out-1", device.Id);
        Assert.Equal("Speakers", device.Name);
        Assert.NotNull(settings.Routines.Items[0].Triggers[0].Days);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }

    private static Settings BuildSettings()
    {
        return new Settings
        {
            SchemaVersion = Settings.CurrentSchemaVersion,
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    SwitchHotkey = "Ctrl+Alt+.",
                    ReverseSwitchHotkey = "Ctrl+Alt+,",
                    CycleDevices =
                    [
                        new CycleDevice { Id = "out-1", Name = "Speakers" }
                    ],
                    SwitchRoles = ["Multimedia", "Communications", "Console"]
                },
                Input = new DeviceSwitchingInputSettings
                {
                    CycleDevices =
                    [
                        new CycleDevice { Id = "in-1", Name = "Microphone" }
                    ],
                    SwitchRoles = ["Multimedia", "Communications", "Console"]
                }
            },
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "routine-1",
                        Name = "Routine 1",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Speakers",
                        Hotkey = "Ctrl+Alt+R"
                    }
                ]
            },
            App = new() { Theme = AppTheme.Dark, PlayAppSounds = false },
            Startup = new() { Enabled = true }
        };
    }
}
