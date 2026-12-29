using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using Windows.Media.Control;

namespace AudioPilot.Tests.Cli;

public sealed partial class CliOutputFormatterTests
{
    [Fact]
    public void FormatMediaStatus_Json_UsesCliEnvelopeShape()
    {
        string json = CliOutputFormatter.FormatMediaStatus(
            new MediaOverlaySessionSnapshot(
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                "Fixture Title",
                "Fixture Artist",
                "Fixture Album",
                "fixture-source",
                42),
            jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.True(data["hasSession"]?.GetValue<bool>());
        Assert.Equal("Playing", data["playbackStatus"]?.GetValue<string>());
        Assert.Equal("Fixture Title", data["title"]?.GetValue<string>());
        Assert.Equal("Fixture Artist", data["artist"]?.GetValue<string>());
        Assert.Equal("Fixture Album", data["albumTitle"]?.GetValue<string>());
        Assert.Equal("fixture-source", data["sourceAppUserModelId"]?.GetValue<string>());
        Assert.Equal(42, data["positionSeconds"]?.GetValue<long>());
    }

    [Fact]
    public void FormatMediaStatus_JsonRedact_RedactsUserContent()
    {
        string json = CliOutputFormatter.FormatMediaStatus(
            new MediaOverlaySessionSnapshot(
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused,
                "Fixture Title",
                "Fixture Artist",
                "Fixture Album",
                "fixture-source",
                7),
            jsonOutput: true,
            redactOutput: true);

        JsonObject data = Assert.IsType<JsonObject>(JsonNode.Parse(json)!["data"]);
        Assert.True(data["hasSession"]?.GetValue<bool>());
        Assert.StartsWith("media[", data["title"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("media[", data["artist"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("media[", data["albumTitle"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("source[", data["sourceAppUserModelId"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("Fixture Title", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatMediaStatus_TextWithoutSession_ReturnsNoCurrentMedia()
    {
        string text = CliOutputFormatter.FormatMediaStatus(MediaOverlaySessionSnapshot.Empty, jsonOutput: false);

        Assert.Equal("No media session detected", text);
    }

    [Fact]
    public void FormatMuteStatus_Json_UsesCliEnvelopeShape()
    {
        string json = CliOutputFormatter.FormatMuteStatus(target: "input", enabled: true, jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.True(data["success"]?.GetValue<bool>());
        Assert.Equal("input", data["target"]?.GetValue<string>());
        Assert.True(data["enabled"]?.GetValue<bool>());
        Assert.Equal("mute-input-status", data["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public void FormatVolumeResult_Json_UsesCliEnvelopeAndClampsPercent()
    {
        string json = CliOutputFormatter.FormatVolumeResult(
            kind: "output",
            percent: 150.4f,
            muted: true,
            jsonOutput: true,
            diagCode: "volume-get-success",
            deviceId: "out-1");

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.True(data["success"]?.GetValue<bool>());
        Assert.Equal("output", data["kind"]?.GetValue<string>());
        Assert.Equal("out-1", data["deviceId"]?.GetValue<string>());
        Assert.Equal(100, data["percent"]?.GetValue<double>());
        Assert.True(data["muted"]?.GetValue<bool>());
        Assert.Equal("volume-get-success", data["diagCode"]?.GetValue<string>());
    }

    [Fact]
    public void FormatVolumeResult_Json_PreservesFractionalPercent()
    {
        string json = CliOutputFormatter.FormatVolumeResult(
            kind: "output",
            percent: 72.25f,
            muted: false,
            jsonOutput: true,
            diagCode: "volume-get-success");

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal(72.25, data["percent"]?.GetValue<double>() ?? -1, 3);

        string negZero = CliOutputFormatter.FormatVolumeResult("output", -0.0f, true, jsonOutput: true, diagCode: "volume-set-success");
        Assert.DoesNotContain("-0", negZero, StringComparison.Ordinal);
        string nan = CliOutputFormatter.FormatVolumeResult("output", float.NaN, true, jsonOutput: true, diagCode: "volume-get-success");
        Assert.Equal(0d, JsonNode.Parse(nan)!["data"]?["percent"]?.GetValue<double>());
    }

    [Fact]
    public void DiagnosticsStatus_OnlyListsRecognizedSettingsBackups()
    {
        using var scope = new Helpers.TestScopedDirectory(nameof(DiagnosticsStatus_OnlyListsRecognizedSettingsBackups));
        string backups = Directory.CreateDirectory(Path.Combine(scope.Root, Constants.AppConstants.Files.BackupFolderName)).FullName;
        foreach (string suffix in new[] { "", ".1", ".pending", ".PrivateNotes", ".99999" })
            File.WriteAllText(Path.Combine(backups, "settings.json.bak" + suffix), "");
        string status = CliDiagnosticsOperation.FormatDiagnosticsStatus(new Settings(), Path.Combine(scope.Root, "settings.json"),
            null, new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "test", "off", null, null, null, 0),
            jsonOutput: true, showPaths: false, redactOutput: false);
        var names = JsonNode.Parse(status)!["data"]!["settingsBackupFiles"]!.AsArray();
        Assert.Equal(["settings.json.bak", "settings.json.bak.1", "settings.json.bak.pending"], names.Select(n => n!.GetValue<string>()));
    }

    [Theory]
    [InlineData("Output cycle includes disconnected device: Desk. Reconnect PrivateName. Reconnect that output device.")]
    [InlineData("Input cycle includes disconnected device: Desk\r\nPrivateName. Reconnect that input device.")]
    [InlineData("Duplicate hotkey: Ctrl+R (Routine: routine[len=8 hash=ABCD1234] PrivateName) Choose distinct hotkeys for each action.")]
    [InlineData("Duplicate hotkey: Ctrl+R (Routine: Desk) Choose PrivateName) Choose distinct hotkeys for each action.")]
    [InlineData("MIDI volume control 'Desk\nPrivateName' has an invalid range.")]
    public void RedactedValidationDoesNotTrustEmbeddedDelimiters(string warning)
    {
        foreach (bool json in new[] { false, true })
        {
            Assert.Contains("PrivateName", CliOutputFormatter.FormatConfigValidation([warning], json, redactOutput: false));
            Assert.DoesNotContain("PrivateName", CliOutputFormatter.FormatConfigValidation([warning], json, redactOutput: true));
        }
    }

    [Fact]
    public void RedactDiagnosticText_RedactsDuplicateHotkeyRoutineNamesAndPreservesTrailingGuidance()
    {
        const string warning = "Duplicate hotkey: Ctrl+Alt+H (Show/hide app, Routine: Private Game, Routine: Second Secret) Choose distinct hotkeys for each action.";
        string redacted = CliOutputFormatter.RedactDiagnosticText(warning, redactOutput: true);

        Assert.DoesNotContain("Private Game", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Second Secret", redacted, StringComparison.Ordinal);
        Assert.Contains("Choose distinct hotkeys for each action.", redacted, StringComparison.Ordinal);
        Assert.Contains("Routine: routine[", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatVolumeAdjustment_Text_ShowsTheFractionalLevel()
    {
        string text = CliOutputFormatter.FormatVolumeAdjustment("output", 50f, 50.5f, false,
            jsonOutput: false, deviceId: null, redactOutput: false);
        Assert.Contains("50.5%", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatVolumeError_Text_UsesDiagCodePrefix()
    {
        string text = CliOutputFormatter.FormatVolumeError(
            kind: "output",
            diagCode: "volume-get-failed",
            message: "No output device matched 'desk'.",
            jsonOutput: false,
            deviceId: "out-1");

        Assert.Equal("[diag-code:volume-get-failed] No output device matched 'desk'.", text);
    }

    [Fact]
    public void FormatDeviceGetResult_Json_UsesCliEnvelopeShape()
    {
        string json = CliOutputFormatter.FormatDeviceGetResult(
            kind: "output",
            device: new CycleDevice { Id = "out-3", Name = "Headset" },
            jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("output", data["kind"]?.GetValue<string>());
        Assert.Equal("device-get-success", data["diagCode"]?.GetValue<string>());
        Assert.Equal("out-3", data["device"]?["id"]?.GetValue<string>());
        Assert.Equal("Headset", data["device"]?["name"]?.GetValue<string>());
    }

    [Fact]
    public void FormatDeviceGetResult_JsonRedact_RedactsNameAndIdButPreservesDiagCode()
    {
        string json = CliOutputFormatter.FormatDeviceGetResult(
            kind: "output",
            device: new CycleDevice { Id = "out-3", Name = "Headset" },
            jsonOutput: true,
            redactOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(root["data"]);

        Assert.Equal("device-get-success", data["diagCode"]?.GetValue<string>());
        Assert.StartsWith("device-id[", data["device"]?["id"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("Headset", json, StringComparison.Ordinal);
        Assert.DoesNotContain("out-3", json, StringComparison.Ordinal);
        Assert.StartsWith("device[", data["device"]?["name"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCycleMutationResult_Json_UsesCliEnvelopeShape()
    {
        string json = CliOutputFormatter.FormatCycleMutationResult(
            kind: "output",
            action: "add",
            diagCode: "cycle-add-success",
            cycleDevices:
            [
                new CycleDevice { Id = "out-3", Name = "Headset" },
                new CycleDevice { Id = "out-4", Name = "Speakers" },
            ],
            deviceId: "out-3",
            deviceName: "Headset",
            jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.True(data["success"]?.GetValue<bool>());
        Assert.Equal("output", data["kind"]?.GetValue<string>());
        Assert.Equal("add", data["action"]?.GetValue<string>());
        Assert.Equal("cycle-add-success", data["diagCode"]?.GetValue<string>());
        Assert.Equal("out-3", data["deviceId"]?.GetValue<string>());
        Assert.Equal("Headset", data["deviceName"]?.GetValue<string>());

        JsonArray cycle = Assert.IsType<JsonArray>(data["cycle"]);
        Assert.Equal(2, cycle.Count);
        Assert.Equal(1, cycle[0]?["order"]?.GetValue<int>());
        Assert.Equal("out-3", cycle[0]?["id"]?.GetValue<string>());
        Assert.Equal("Headset", cycle[0]?["name"]?.GetValue<string>());
    }

    [Fact]
    public void FormatCycleMutationResult_Text_UsesDiagCodePrefix()
    {
        string text = CliOutputFormatter.FormatCycleMutationResult(
            kind: "output",
            action: "add",
            diagCode: "cycle-add-success",
            cycleDevices:
            [
                new CycleDevice { Id = "out-3", Name = "Headset" },
            ],
            deviceId: "out-3",
            deviceName: "Headset",
            jsonOutput: false);

        Assert.StartsWith("[diag-code:cycle-add-success] Added 'Headset' to output cycle.", text, StringComparison.Ordinal);
        Assert.Contains("1. Headset", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatCycleMutationResult_JsonRedact_RedactsNamesAndIds()
    {
        string json = CliOutputFormatter.FormatCycleMutationResult(
            kind: "output",
            action: "add",
            diagCode: "cycle-add-success",
            cycleDevices:
            [
                new CycleDevice { Id = "out-3", Name = "Headset" },
            ],
            deviceId: "out-3",
            deviceName: "Headset",
            jsonOutput: true,
            redactOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(root["data"]);

        Assert.StartsWith("device-id[", data["deviceId"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("Headset", json, StringComparison.Ordinal);
        Assert.DoesNotContain("out-3", json, StringComparison.Ordinal);
        Assert.StartsWith("device[", data["deviceName"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device-id[", data["cycle"]?[0]?["id"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device[", data["cycle"]?[0]?["name"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatRoutineExportResult_JsonRedact_RedactsPathButPreservesContract()
    {
        string json = CliOutputFormatter.FormatRoutineExportResult(
            path: @"C:\temp\routines.json",
            routineCount: 2,
            jsonOutput: true,
            redactOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.True(data["success"]?.GetValue<bool>());
        Assert.Equal("routine-export-success", data["diagCode"]?.GetValue<string>());
        Assert.Equal(2, data["routineCount"]?.GetValue<int>());
        Assert.DoesNotContain(@"C:\temp\routines.json", json, StringComparison.Ordinal);
        Assert.StartsWith("path[", data["exportPath"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatLogExportResult_JsonManifest_IncludesEntriesAndDetailLevel()
    {
        var result = new LogArchiveExportResult(
            ExportPath: @"C:\temp\logs.zip",
            ExportedFileCount: 2,
            ExportedBytes: 42,
            Entries:
            [
                new LogArchiveExportEntryResult("exported", "current", @"C:\logs\AudioPilot.log", "AudioPilot.log", 20),
                new LogArchiveExportEntryResult("missing-at-export", "backup", @"C:\logs\backups\AudioPilot.log.bak.1", "backups/AudioPilot.log.bak.1", 0),
            ]);

        string json = CliOutputFormatter.FormatLogExportResult(result, CliDiagnosticsExportDetailLevel.Manifest, jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("manifest", data["detailLevel"]?.GetValue<string>());
        Assert.True(data["partialExport"]?.GetValue<bool>());
        Assert.Equal(1, data["missingAtExportCount"]?.GetValue<int>());
        Assert.Equal(2, data["fileCount"]?.GetValue<int>());
        Assert.Equal(42, data["exportedBytes"]?.GetValue<long>());
        JsonArray entries = Assert.IsType<JsonArray>(data["entries"]);
        Assert.Equal(2, entries.Count);
        Assert.Equal("exported", entries[0]?["status"]?.GetValue<string>());
        Assert.Equal("current", entries[0]?["sourceKind"]?.GetValue<string>());
        Assert.Equal("AudioPilot.log", entries[0]?["archiveEntry"]?.GetValue<string>());
    }

    [Fact]
    public void FormatLogExportResult_JsonSummary_IncludesExplicitPartialExportFields()
    {
        var result = new LogArchiveExportResult(
            ExportPath: @"C:\temp\logs.zip",
            ExportedFileCount: 1,
            ExportedBytes: 20,
            Entries:
            [
                new LogArchiveExportEntryResult("exported", "current", @"C:\logs\AudioPilot.log", "AudioPilot.log", 20),
                new LogArchiveExportEntryResult("missing-at-export", "backup", @"C:\logs\backups\AudioPilot.log.bak.1", "backups/AudioPilot.log.bak.1", 0),
            ]);

        string json = CliOutputFormatter.FormatLogExportResult(result, CliDiagnosticsExportDetailLevel.Summary, jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("summary", data["detailLevel"]?.GetValue<string>());
        Assert.True(data["partialExport"]?.GetValue<bool>());
        Assert.Equal(1, data["missingAtExportCount"]?.GetValue<int>());
        Assert.Null(data["entries"]);
    }

    [Fact]
    public void FormatLogExportResult_TextManifest_IncludesManifestLines()
    {
        var result = new LogArchiveExportResult(
            ExportPath: @"C:\temp\logs.zip",
            ExportedFileCount: 1,
            ExportedBytes: 20,
            Entries:
            [
                new LogArchiveExportEntryResult("exported", "current", @"C:\logs\AudioPilot.log", "AudioPilot.log", 20),
            ]);

        string text = CliOutputFormatter.FormatLogExportResult(result, CliDiagnosticsExportDetailLevel.Manifest, jsonOutput: false);

        Assert.Contains("Exported 1 log file", text, StringComparison.Ordinal);
        Assert.Contains("manifest:", text, StringComparison.Ordinal);
        Assert.Contains("exported current log -> AudioPilot.log", text, StringComparison.Ordinal);
        Assert.Contains(@"C:\logs\AudioPilot.log", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatLogExportResult_TextSummary_IncludesPartialExportSignal_WhenEntriesWereMissing()
    {
        var result = new LogArchiveExportResult(
            ExportPath: @"C:\temp\logs.zip",
            ExportedFileCount: 1,
            ExportedBytes: 20,
            Entries:
            [
                new LogArchiveExportEntryResult("exported", "current", @"C:\logs\AudioPilot.log", "AudioPilot.log", 20),
                new LogArchiveExportEntryResult("missing-at-export", "backup", @"C:\logs\backups\AudioPilot.log.bak.1", "backups/AudioPilot.log.bak.1", 0),
            ]);

        string text = CliOutputFormatter.FormatLogExportResult(result, CliDiagnosticsExportDetailLevel.Summary, jsonOutput: false);

        Assert.Contains("Exported 1 log file", text, StringComparison.Ordinal);
        Assert.Contains("1 additional entry was unavailable during export.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatLogExportResult_TextManifest_IncludesPartialExportSignal_WhenEntriesWereMissing()
    {
        var result = new LogArchiveExportResult(
            ExportPath: @"C:\temp\logs.zip",
            ExportedFileCount: 1,
            ExportedBytes: 20,
            Entries:
            [
                new LogArchiveExportEntryResult("exported", "current", @"C:\logs\AudioPilot.log", "AudioPilot.log", 20),
                new LogArchiveExportEntryResult("missing-at-export", "backup", @"C:\logs\backups\AudioPilot.log.bak.1", "backups/AudioPilot.log.bak.1", 0),
            ]);

        string text = CliOutputFormatter.FormatLogExportResult(result, CliDiagnosticsExportDetailLevel.Manifest, jsonOutput: false);

        Assert.Contains("1 additional entry was unavailable during export.", text, StringComparison.Ordinal);
        Assert.Contains("missing-at-export backup log -> backups/AudioPilot.log.bak.1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatExecutionHistory_JsonRedact_RedactsNamesQuotedLiteralsAndStructuredTargets()
    {
        var entries = new[]
        {
            new ExecutionHistoryEntry(
                OpId: "op-1",
                TimestampUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
                Kind: ExecutionHistoryKind.Routine,
                Source: "cli",
                Action: "routine-run",
                Success: true,
                Skipped: false,
                Summary: "Routine 'Desk' completed.",
                Reason: "Triggered by 'Discord.exe'.",
                RoutineId: "routine-1",
                RoutineName: "Desk",
                OutputDeviceName: "Headset",
                InputDeviceName: "Desk Mic",
                Target: "Output: Headset | Input: Desk Mic | Output volume: 40%")
        };

        string json = CliOutputFormatter.FormatExecutionHistory(entries, jsonOutput: true, redactOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());

        JsonNode entry = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(root["data"]?["entries"])));
        Assert.Equal("op-1", entry["opId"]?.GetValue<string>());
        Assert.Equal("routine", entry["kind"]?.GetValue<string>());
        Assert.StartsWith("routine[", entry["routineName"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device[", entry["outputDeviceName"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device[", entry["inputDeviceName"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("Desk", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Discord.exe", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Headset", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk Mic", json, StringComparison.Ordinal);
        Assert.Contains("Output volume: 40%", entry["target"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Output: device[", entry["target"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatRoutineList_JsonRedact_RedactsUnquotedTriggerAndTargetSummaries()
    {
        var routines = new[]
        {
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Office",
                TriggerKind = RoutineTriggerKind.Network,
                TriggerNetworkName = "OfficeWiFi",
                NetworkTriggerDirection = NetworkTriggerDirection.Connect,
                OutputDeviceId = "out-office",
                OutputDeviceName = "Conference Speakers",
                InputDeviceId = "in-office",
                InputDeviceName = "Conference Mic",
            },
        };

        string json = CliOutputFormatter.FormatRoutineList(routines, jsonOutput: true, redactOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        JsonNode item = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(root["data"]?["routines"])));
        Assert.DoesNotContain("OfficeWiFi", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Conference Speakers", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Conference Mic", json, StringComparison.Ordinal);
        Assert.DoesNotContain("out-office", json, StringComparison.Ordinal);
        Assert.DoesNotContain("in-office", json, StringComparison.Ordinal);
        Assert.Contains("network[", item["triggerSummary"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Output: device[", item["targetSummary"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device-id[", item["outputDeviceId"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormatRoutineList_UsesStoredScheduleTimeZoneAndReminder(bool notifyBeforeScheduledRun)
    {
        var routines = new[]
        {
            new AudioRoutine
            {
                Id = "routine-schedule",
                Name = "Pacific Morning",
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                ScheduleTimeZoneId = "Pacific Standard Time",
                NotifyBeforeScheduledRun = notifyBeforeScheduledRun,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
        };

        string json = CliOutputFormatter.FormatRoutineList(routines, jsonOutput: true);

        JsonObject item = Assert.IsType<JsonObject>(Assert.Single(JsonNode.Parse(json)!["data"]!["routines"]!.AsArray()));
        Assert.Equal("Pacific Standard Time", item["scheduleTimeZone"]?.GetValue<string>());
        Assert.Equal(notifyBeforeScheduledRun, item["notifyBeforeScheduledRun"]?.GetValue<bool>());
        string text = CliOutputFormatter.FormatRoutineList(routines, jsonOutput: false);
        Assert.Equal(notifyBeforeScheduledRun, text.Contains("Reminder: 1 minute before", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RedactedRoutineResultDistinguishesDefaultAndAppSwitchesForStreamDeck(bool perApp)
    {
        var routine = new AudioRoutine { RouteToApplication = perApp };
        string json = CliOutputFormatter.FormatRoutineRunResult(routine, null, "Private mic", jsonOutput: true, redactOutput: true);
        Assert.DoesNotContain("Private mic", json);
        JsonNode data = JsonNode.Parse(json)!["data"]!;
        Assert.Equal(perApp, data["routeToApplication"]!.GetValue<bool>());
        Assert.False(string.IsNullOrWhiteSpace(data["appliedInputDeviceName"]?.GetValue<string>()));
        Assert.Null(data["appliedOutputDeviceName"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FormatRoutineRunResult_Json_UsesStoredScheduleTimeZoneAndReminder(bool notifyBeforeScheduledRun)
    {
        var routine = new AudioRoutine
        {
            Id = "routine-schedule",
            Name = "Pacific Morning",
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(9, 0),
            ScheduleDays = [DayOfWeek.Monday],
            ScheduleTimeZoneId = "Pacific Standard Time",
            NotifyBeforeScheduledRun = notifyBeforeScheduledRun,
        };

        string json = CliOutputFormatter.FormatRoutineRunResult(routine, appliedOutputDeviceName: null, appliedInputDeviceName: null, jsonOutput: true);

        JsonObject data = (JsonObject)JsonNode.Parse(json)!["data"]!;
        Assert.Equal("Pacific Standard Time", data["scheduleTimeZone"]?.GetValue<string>());
        Assert.Equal(notifyBeforeScheduledRun, data["notifyBeforeScheduledRun"]?.GetValue<bool>());
    }

    [Fact]
    public void FormatRoutineError_Json_UsesStoredScheduleTimeZone()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-schedule",
            Name = "Pacific Morning",
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(9, 0),
            ScheduleDays = [DayOfWeek.Monday],
            ScheduleTimeZoneId = "Pacific Standard Time",
        };

        string json = CliOutputFormatter.FormatRoutineError(
            exitCode: 2,
            errorCode: "routine-run-failed",
            message: "Scheduled routine failed.",
            jsonOutput: true,
            routine: routine);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-run-failed", root["error"]?["code"]?.GetValue<string>());
        JsonObject details = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("Pacific Standard Time", details["scheduleTimeZone"]?.GetValue<string>());
    }

    [Fact]
    public void FormatNetworkList_JsonRedact_RedactsNetworkNamesAndIncludesCount()
    {
        string json = CliOutputFormatter.FormatNetworkList(["OfficeWiFi", "HomeNet"], jsonOutput: true, redactOutput: true);

        JsonObject data = (JsonObject)JsonNode.Parse(json)!["data"]!;
        JsonArray networks = Assert.IsType<JsonArray>(data["networks"]);
        Assert.Equal(2, data["count"]?.GetValue<int>());
        Assert.All(networks.Select(static item => item!.GetValue<string>()), network => Assert.StartsWith("network[", network, StringComparison.Ordinal));
        Assert.DoesNotContain("OfficeWiFi", json, StringComparison.Ordinal);
        Assert.DoesNotContain("HomeNet", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatNetworkList_TextRedact_RedactsNetworkNames()
    {
        string text = CliOutputFormatter.FormatNetworkList(["OfficeWiFi"], jsonOutput: false, redactOutput: true);

        Assert.StartsWith("network[", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OfficeWiFi", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatConfigValidation_JsonRedact_RedactsDisconnectedDeviceNames()
    {
        string json = CliOutputFormatter.FormatConfigValidation(
            ["[diag-code:output-cycle-disconnected-devices] Output cycle includes disconnected devices: Conference Speakers, Desk Headset. Reconnect those output devices."],
            jsonOutput: true,
            redactOutput: true);

        Assert.DoesNotContain("Conference Speakers", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk Headset", json, StringComparison.Ordinal);
        Assert.Contains("device[", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FormatConfigValidation_RedactsDottedDeviceNamesAndEndpointIds(bool jsonOutput)
    {
        string output = CliOutputFormatter.FormatConfigValidation(
            ["Output cycle includes disconnected device: USB.Private Speakers. Reconnect that output device.",
             "Output device selector 'fixture' is ambiguous. Matching IDs: {0.0.0.00000000}.{private-endpoint}."],
            jsonOutput, redactOutput: true);

        Assert.DoesNotContain("Private Speakers", output, StringComparison.Ordinal);
        Assert.DoesNotContain("private-endpoint", output, StringComparison.Ordinal);
        Assert.Contains("Reconnect that output device.", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FormatExecutionHistory_RedactsUnquotedPrivacyLabelsAndPaths(bool jsonOutput)
    {
        var entry = new ExecutionHistoryEntry("fixture-operation", DateTimeOffset.UtcNow,
            ExecutionHistoryKind.Media, "hotkey", "next-track", true, false,
            "source=id[private-player]", Reason: "file=C:/Users/ExampleUser/settings.json",
            Details: new Dictionary<string, string>
            {
                ["commandTarget"] = "id[private-player]",
                ["route"] = "CurrentGsmc",
            });

        string output = CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput, redactOutput: true);

        Assert.DoesNotContain("private-player", output, StringComparison.Ordinal);
        Assert.DoesNotContain("ExampleUser", output, StringComparison.Ordinal);
        Assert.Contains("CurrentGsmc", output, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatExecutionHistoryDetail_Text_IncludesOptionalFields()
    {
        var entry = new ExecutionHistoryEntry(
            OpId: "op-2",
            TimestampUtc: new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Kind: ExecutionHistoryKind.Switch,
            Source: "cli",
            Action: "switch-output",
            Success: false,
            Skipped: false,
            Summary: "Output switch failed.",
            Reason: "Device was unavailable.",
            OutputDeviceName: "Headset",
            Target: "Speakers",
            OutputSucceeded: false,
            DiagCode: "switch-output-failed",
            ElapsedMs: 42.5,
            Details: new Dictionary<string, string>
            {
                ["trigger"] = "cli",
            });

        string text = CliOutputFormatter.FormatExecutionHistoryDetail(entry, jsonOutput: false);

        Assert.Contains("opId: op-2", text, StringComparison.Ordinal);
        Assert.Contains("kind: switch", text, StringComparison.Ordinal);
        Assert.Contains("summary: Output switch failed.", text, StringComparison.Ordinal);
        Assert.Contains("reason: Device was unavailable.", text, StringComparison.Ordinal);
        Assert.Contains("outputDeviceName: Headset", text, StringComparison.Ordinal);
        Assert.Contains("target: Speakers", text, StringComparison.Ordinal);
        Assert.Contains("outputSucceeded: False", text, StringComparison.Ordinal);
        Assert.Contains("diagCode: switch-output-failed", text, StringComparison.Ordinal);
        Assert.Contains("elapsedMs: 42.5", text, StringComparison.Ordinal);
        Assert.Contains("detail.trigger: cli", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatDiagnosticBundleExportResult_JsonManifest_IncludesBundleMetadata()
    {
        var result = new DiagnosticBundleExportResult(
            ExportPath: @"C:\temp\bundle.zip",
            IncludeSensitive: false,
            PartialExport: true,
            ExportedFileCount: 3,
            ExportedBytes: 1234,
            Entries:
            [
                new DiagnosticBundleExportEntryResult("exported", "diagnostics", "diagnostics/status.json", 100),
                new DiagnosticBundleExportEntryResult("missing", "logs", "logs/", 0),
            ]);

        string json = CliOutputFormatter.FormatDiagnosticBundleExportResult(result, CliDiagnosticsExportDetailLevel.Manifest, jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.True(root["data"]?["success"]?.GetValue<bool>());
        Assert.Equal("diagnostics-export-bundle-success", root["data"]?["diagCode"]?.GetValue<string>());
        Assert.Equal("redacted", root["data"]?["redactionMode"]?.GetValue<string>());
        Assert.True(root["data"]?["partialExport"]?.GetValue<bool>());
        Assert.Equal(3, root["data"]?["fileCount"]?.GetValue<int>());
        Assert.Equal(1234, root["data"]?["exportedBytes"]?.GetValue<long>());
        Assert.NotNull(root["data"]?["entries"]);
        Assert.DoesNotContain(@"C:\temp", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatDiagnosticBundleExportResult_JsonSensitive_IncludesRawExportPath()
    {
        var result = new DiagnosticBundleExportResult(
            ExportPath: @"C:\temp\bundle.zip",
            IncludeSensitive: true,
            PartialExport: false,
            ExportedFileCount: 1,
            ExportedBytes: 100,
            Entries:
            [
                new DiagnosticBundleExportEntryResult("exported", "metadata", "manifest.json", 100),
            ]);

        string json = CliOutputFormatter.FormatDiagnosticBundleExportResult(result, CliDiagnosticsExportDetailLevel.Summary, jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("sensitive", root["data"]?["redactionMode"]?.GetValue<string>());
        Assert.Equal(@"C:\temp\bundle.zip", root["data"]?["exportPath"]?.GetValue<string>());
    }

    [Fact]
    public void FormatExecutionHistoryNotFound_Json_UsesCliEnvelopeShape()
    {
        string json = CliOutputFormatter.FormatExecutionHistoryNotFound("op-missing", jsonOutput: true);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(CliOutputFormatter.JsonSchemaVersion, root["schemaVersion"]?.GetValue<string>());
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Null(root["data"]);
        Assert.Equal("diagnostics-history-not-found", root["error"]?["code"]?.GetValue<string>());
        Assert.Equal(5, root["error"]?["exitCode"]?.GetValue<int>());
        Assert.Contains("op-missing", root["error"]?["message"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void CreateExecutionHistorySnapshot_RedactsPreviousDeviceNameInSwitchTarget()
    {
        var entry = new ExecutionHistoryEntry(
            OpId: "op-switch-1",
            TimestampUtc: DateTimeOffset.UnixEpoch,
            Kind: ExecutionHistoryKind.Switch,
            Source: "hotkey",
            Action: "output-switch",
            Success: true,
            Skipped: false,
            Summary: "Switched output to Desk Speakers",
            OutputDeviceName: "Desk Speakers",
            Target: "Alex's Personal AirPods Pro");

        var snapshot = CliOutputFormatter.CreateExecutionHistorySnapshot(entry, redactOutput: true);

        Assert.DoesNotContain("Alex", snapshot.Target, StringComparison.Ordinal);
        Assert.DoesNotContain("AirPods", snapshot.Target, StringComparison.Ordinal);
        Assert.StartsWith("device[", snapshot.Target, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatRoutine_Redacted_PreservesEmptyOptionalFieldsWithoutSpuriousConditionSummary()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Gaming",
            Enabled = true,
            HotkeyCycleGroup = string.Empty,
            Conditions = new RoutineConditions
            {
                ApplicationPath = @"C:\Games\Example\game.exe",
                ConnectedNetwork = string.Empty,
            },
            Triggers =
            [
                new RoutineTrigger
                {
                    Id = "trig-1",
                    Kind = RoutineTriggerKind.Application,
                    AppPath = @"C:\Games\Example\game.exe",
                    TitlePattern = string.Empty,
                    NetworkName = string.Empty,
                }
            ],
        };

        string json = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: true, redactOutput: true);
        string text = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: false, redactOutput: true);

        Assert.DoesNotContain("[<empty>]", json, StringComparison.Ordinal);
        Assert.DoesNotContain("[<empty>]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Require connected", text, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Games\Example", text, StringComparison.Ordinal);
        Assert.Contains("path[", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatRoutineError_Redacted_ShortRoutineNameDoesNotCorruptUnrelatedWords()
    {
        var routine = new AudioRoutine { Id = "routine-short", Name = "in" };

        string text = CliOutputFormatter.FormatRoutineError(
            exitCode: 5,
            errorCode: "routine-disabled",
            message: "Routine 'in' is disabled.",
            jsonOutput: false,
            routine: routine,
            redactOutput: true);

        Assert.Contains("Routine 'routine[", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Routroutine[", text, StringComparison.Ordinal);

        var prefixRoutine = new AudioRoutine { Id = "routine-app", Name = "App" };
        string prefixText = CliOutputFormatter.FormatRoutineError(
            exitCode: 5,
            errorCode: "routine-run-failed",
            message: "Application App failed.",
            jsonOutput: false,
            routine: prefixRoutine,
            redactOutput: true);

        Assert.Contains("Application routine[", prefixText, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatRoutineDetails_IncludesPlaySoundAfterApplyingInJsonAndText()
    {
        var routine = new AudioRoutine
        {
            Id = "sound-routine",
            Name = "Desk",
            OutputVolumePercent = 50,
            PlaySoundAfterApplying = true,
        };

        string json = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: true);
        string text = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: false);

        JsonObject root = JsonNode.Parse(json)!.AsObject();
        Assert.True(root["data"]?["playSoundAfterApplying"]?.GetValue<bool>());
        Assert.Contains("Play sound after applying: True", text, StringComparison.Ordinal);
    }

    [Fact]
    public void RoutineFormatting_RedactsUnquotedConflictNames_PreservesStructuralSummary_AndIncludesVolumesAndMultiTriggers()
    {
        string redactedError = CliOutputFormatter.RedactRoutineMutationMessage(
            "- Duplicate hotkey: Ctrl+Alt+R (Routine: SecretAlpha, Routine: SecretBeta)");
        Assert.DoesNotContain("SecretAlpha", redactedError, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretBeta", redactedError, StringComparison.Ordinal);
        Assert.Contains("Routine: routine[", redactedError, StringComparison.Ordinal);

        var routine = new AudioRoutine
        {
            Id = "multi-vol",
            Name = "Night Cap",
            OutputDeviceId = string.Empty,
            InputDeviceId = string.Empty,
            OutputVolumePercent = 35,
            InputVolumePercent = 80,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Player.exe",
            Triggers =
            [
                new() { Id = "t1", Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(DeviceChangeScope.Output, DeviceAvailabilityTransition.Connected) },
                new() { Id = "t2", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Player.exe", ApplicationMode = ApplicationTriggerMode.ProcessFocus, TitlePattern = "a" },
                new() { Id = "t3", Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(22, 0), Days = [DayOfWeek.Monday] },
            ],
        };

        string runJson = CliOutputFormatter.FormatRoutineRunResult(routine, null, null, jsonOutput: true, redactOutput: true);
        string runText = CliOutputFormatter.FormatRoutineRunResult(routine, null, null, jsonOutput: false, redactOutput: true);
        JsonObject runRoot = JsonNode.Parse(runJson)!.AsObject();
        Assert.Equal(35m, runRoot["data"]?["outputVolumePercent"]?.GetValue<decimal>());
        Assert.Equal(80m, runRoot["data"]?["inputVolumePercent"]?.GetValue<decimal>());
        Assert.True(runRoot["data"]?["usesApplicationTrigger"]?.GetValue<bool>());
        Assert.Equal("22:00", runRoot["data"]?["scheduleTime"]?.GetValue<string>());
        string triggerSummary = runRoot["data"]?["triggerSummary"]?.GetValue<string>() ?? string.Empty;
        Assert.Contains("Any output device · Connected", triggerSummary, StringComparison.Ordinal);
        Assert.Contains("window-title[", triggerSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("process[len=11", triggerSummary, StringComparison.Ordinal);
        Assert.Contains("Output volume: 35%", runText, StringComparison.Ordinal);
        Assert.Contains("Input volume: 80%", runText, StringComparison.Ordinal);

        string mutationJson = CliOutputFormatter.FormatRoutineMutationResult(routine, "Created", "routine-create-success", jsonOutput: true, redactOutput: true);
        JsonObject mutationRoot = JsonNode.Parse(mutationJson)!.AsObject();
        Assert.Equal(string.Empty, mutationRoot["data"]?["outputDeviceId"]?.GetValue<string>());
        Assert.Equal(string.Empty, mutationRoot["data"]?["inputDeviceId"]?.GetValue<string>());
    }

    [Fact]
    public void CliConfigFileValidator_AppendConfigurationWarnings_DetectsConflicts()
    {
        var settings = new Settings();
        settings.Hotkeys.Mute.Input = "Ctrl+Alt+M";
        settings.Hotkeys.Mute.Output = "Ctrl+Alt+M";
        List<string> warnings = [];

        CliConfigFileValidator.AppendConfigurationWarnings(settings, warnings);

        string warning = Assert.Single(warnings);
        Assert.Contains("Ctrl+Alt+M", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedactRoutineMutationMessage_HandlesCommasParensApostrophes_AndRedactedSummaryMatchesNonAppRouting()
    {
        string redacted = CliOutputFormatter.RedactRoutineMutationMessage(
            "Duplicate hotkey Ctrl+Alt+R (Switch output, Routine: Work, Calls, Routine: Desk (Home) Audio, Routine: Bob's Mic, Routine: Alice's Mic)");
        Assert.DoesNotContain("Work", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Calls", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Desk", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Home", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Bob", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice", redacted, StringComparison.Ordinal);

        AudioRoutine routine = new()
        {
            Id = "non-app-routing",
            Name = "Night Music",
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Spotify.exe",
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            Triggers =
            [
                new() { Id = "t1", Kind = RoutineTriggerKind.DeviceChange },
                new() { Id = "t2", Kind = RoutineTriggerKind.Scheduled, Time = new(22, 0), TimeZoneId = "UTC", NotifyBeforeRun = true },
            ],
        };
        string runJson = CliOutputFormatter.FormatRoutineRunResult(routine, "Speakers", null, jsonOutput: true, redactOutput: true);
        string triggerSummary = JsonNode.Parse(runJson)!["data"]?["triggerSummary"]?.GetValue<string>() ?? string.Empty;
        Assert.Contains("App device routing", triggerSummary, StringComparison.Ordinal);
        Assert.Contains("[UTC]", triggerSummary, StringComparison.Ordinal);
    }
}
