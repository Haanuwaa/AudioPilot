using System.Text.Json;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

public sealed class CliRoutineQueryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoutineGet_DistinguishesUnreadableConditionsFromNoConditions(bool redact)
    {
        var routine = JsonSerializer.Deserialize<AudioRoutine>(
            """{"Conditions":{"Unrecognized":"private-value"}}""", SettingsJson.Options)!;
        string text = CliOutputFormatter.FormatRoutineDetails(routine, false, redact);
        string json = CliOutputFormatter.FormatRoutineDetails(routine, true, redact);
        Assert.DoesNotContain("private-value", json, StringComparison.Ordinal);
        Assert.DoesNotContain("private-value", text, StringComparison.Ordinal);
        Assert.Contains(routine.Conditions.Summary, text, StringComparison.Ordinal);
        var data = JsonNode.Parse(json)!["data"]!.AsObject();
        Assert.True(data["conditionsRequireRepair"]!.GetValue<bool>());
        Assert.True(data.TryGetPropertyValue("conditions", out var conditions));
        Assert.Null(conditions);

        routine.Conditions = new();
        var valid = JsonNode.Parse(CliOutputFormatter.FormatRoutineDetails(routine, true, redact))!["data"]!.AsObject();
        Assert.False(valid.ContainsKey("conditionsRequireRepair"));
        Assert.IsType<JsonObject>(valid["conditions"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoutineGet_KeepsPlaybackTimingWithTheRightTrigger(bool redact)
    {
        var routine = new AudioRoutine
        {
            Triggers =
            [
                new() { Kind = RoutineTriggerKind.Application, ApplicationMode = ApplicationTriggerMode.PlaybackActive, AppPath = @"C:\Private\Player.exe" },
                new()
                {
                    Kind = RoutineTriggerKind.Application, ApplicationMode = ApplicationTriggerMode.PlaybackActive, AppPath = @"C:\Private\Call.exe",
                    PlaybackSignal = new() { ThresholdDb = -24, ReleaseThresholdDb = -41, MinimumActiveMilliseconds = 180, QuietMilliseconds = 825, CooldownMilliseconds = 1200 },
                },
            ],
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Private\Music.exe", Duck = true, VolumePercent = 50, FadeMilliseconds = 150, ReturnFadeMilliseconds = 0 }],
        };

        string text = CliOutputFormatter.FormatRoutineDetails(routine, false, redact);
        string json = CliOutputFormatter.FormatRoutineDetails(routine, true, redact);
        Assert.DoesNotContain("Playback trigger 1", text);
        Assert.Contains("Playback trigger 2", text);
        Assert.Contains("≥ -24 dBFS, minimum signal 180 ms, quiet time 825 ms, cooldown 1200 ms", text);
        Assert.Equal(!redact, text.Contains("Private", StringComparison.Ordinal));
        Assert.Equal(!redact, json.Contains("Private", StringComparison.Ordinal));
        if (redact)
        {
            Assert.DoesNotContain("Call.exe", text);
            Assert.DoesNotContain("Music.exe", json);
        }
        var data = JsonNode.Parse(json)!["data"]!;
        Assert.Null(data["triggers"]![0]!["playbackSignal"]);
        Assert.Contains("release below -41 dBFS (fixed)", text);
        routine.Triggers[1] = routine.Triggers[1] with { PlaybackSignal = new() { ThresholdDb = -38 } };
        Assert.Contains("release below -41 dBFS (automatic)", CliOutputFormatter.FormatRoutineDetails(routine, false, redact));
        Assert.Equal(-41, data["triggers"]![1]!["playbackSignal"]!["releaseThresholdDb"]!.GetValue<int>());
        Assert.Equal(825, data["triggers"]![1]!["playbackSignal"]!["quietMilliseconds"]!.GetValue<int>());
        Assert.Equal(0, data["appAudioRules"]![0]!["returnFadeMilliseconds"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("get", CliAction.RoutineGet)]
    [InlineData("next", CliAction.RoutineNext)]
    public void RoutineQuery_ParsesAndSurvivesForwarding(string operation, CliAction expectedAction)
    {
        Assert.True(CliCommand.TryParse(["routine", operation, "Desk setup", "--json", "--redact"], out CliCommand command, out string? error), error);
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out CliCommand forwarded));
        Assert.Equal(expectedAction, forwarded.Action);
        Assert.Equal("Desk setup", forwarded.Key);
        Assert.True(forwarded.JsonOutput);
        Assert.True(forwarded.RedactOutput);
    }

    [Theory]
    [InlineData("routine", "get")]
    [InlineData("routine", "get", "desk", "unexpected")]
    [InlineData("routine", "get", "desk", "--replace")]
    [InlineData("routine", "next")]
    [InlineData("routine", "next", "desk", "unexpected")]
    public void RoutineGet_RejectsInvalidArguments(params string[] args)
    {
        Assert.False(CliCommand.TryParse(args, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(" routine-1 ", "routine-1")]
    [InlineData("DESK", "routine-1")]
    [InlineData("shared", "shared")]
    public async Task RoutineGet_ResolvesIdBeforeNameWithoutExecuting(string selector, string expectedId)
    {
        var runtime = new FakeRuntime
        {
            Routines =
            [
                new AudioRoutine { Id = "first", Name = "shared" },
                new AudioRoutine { Id = "second", Name = "shared" },
                new AudioRoutine { Id = "routine-1", Name = "Desk", Enabled = false },
                new AudioRoutine { Id = "shared", Name = "Other" },
            ]
        };

        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(
            new CliCommand { Action = CliAction.RoutineGet, Key = selector, JsonOutput = true }, runtime);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedId, JsonNode.Parse(result.Output!)!["data"]!["id"]!.GetValue<string>());
        Assert.Null(runtime.LastRoutineSelector);
        Assert.False(runtime.RefreshCalled);
    }

    [Theory]
    [InlineData("Private duplicate", 5, "routine-selector-ambiguous")]
    [InlineData("Private missing", 5, "routine-not-found")]
    [InlineData("'Private title'", 5, "routine-not-found")]
    [InlineData(" ", 2, "missing-routine-selector")]
    public async Task RoutineGet_ReturnsRedactedErrors(string selector, int exitCode, string code)
    {
        var runtime = new FakeRuntime
        {
            Routines = [new AudioRoutine { Name = "Private duplicate" }, new AudioRoutine { Name = "Private duplicate" }]
        };

        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(
            new CliCommand { Action = CliAction.RoutineGet, Key = selector, JsonOutput = true, RedactOutput = true }, runtime);

        Assert.Equal(exitCode, result.ExitCode);
        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]!.GetValue<bool>());
        Assert.Equal(code, root["error"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain("Private", result.Output);
        Assert.Null(runtime.LastRoutineSelector);
    }

    [Theory]
    [InlineData("disabled", "routine-disabled")]
    [InlineData("unscheduled", "routine-not-scheduled")]
    [InlineData("no-targets", "routine-has-no-targets")]
    public async Task RoutineNext_RejectsInactiveSchedulesWithoutExecuting(string state, string expectedCode)
    {
        var runtime = new FakeRuntime
        {
            Routines = [new AudioRoutine
            {
                Id = "routine-1", Enabled = state != "disabled", TriggerKind = state == "unscheduled" ? RoutineTriggerKind.Hotkey : RoutineTriggerKind.Scheduled,
                OutputVolumePercent = state == "no-targets" ? null : 30,
            }]
        };

        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(new CliCommand { Action = CliAction.RoutineNext, Key = "routine-1", JsonOutput = true }, runtime);

        Assert.Equal(5, result.ExitCode);
        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]!.GetValue<bool>());
        Assert.Equal(expectedCode, root["error"]!["code"]!.GetValue<string>());
        Assert.Null(runtime.LastRoutineSelector);
    }

    [Fact]
    public async Task RoutineNext_ChoosesTheEarliestAdditionalSchedule()
    {
        DateTime now = DateTime.UtcNow;
        TimeOnly minute = new(now.Hour, now.Minute);
        var routine = new AudioRoutine
        {
            Id = "multi",
            Enabled = true,
            OutputVolumePercent = 40,
            Triggers = [new RoutineTrigger { Id = "first", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = minute.AddHours(3) }, new() { Id = "earlier", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = minute.AddHours(1) }]
        };
        var runtime = new FakeRuntime { Routines = [routine] };
        CliExecutionResult result = await CliCommandExecutor.ExecuteAsync(new CliCommand { Action = CliAction.RoutineNext, Key = "multi", JsonOutput = true }, runtime);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("earlier", JsonNode.Parse(result.Output!)!["data"]!["triggerId"]!.GetValue<string>());
        Assert.Null(runtime.LastRoutineSelector);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoutineNext_OutputIncludesUnambiguousTimesAndOptionalReminder(bool reminder)
    {
        var routine = new AudioRoutine { Id = "routine-1", Name = "Private morning", TriggerKind = RoutineTriggerKind.Scheduled, NotifyBeforeScheduledRun = reminder };
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        DateTime occurrence = new(2026, 3, 8, 10, 0, 0, DateTimeKind.Utc);

        using JsonDocument document = JsonDocument.Parse(CliOutputFormatter.FormatRoutineNextOccurrence(routine, zone, occurrence, jsonOutput: true, redactOutput: true));
        JsonElement data = document.RootElement.GetProperty("data");

        Assert.StartsWith("routine-id[", data.GetProperty("id").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Private", data.ToString());
        Assert.Equal("2026-03-08T10:00:00.0000000Z", data.GetProperty("occurrenceUtc").GetString());
        Assert.Equal("2026-03-08T03:00:00.0000000-07:00", data.GetProperty("occurrenceLocal").GetString());
        Assert.Equal(zone.Id, data.GetProperty("timeZoneId").GetString());
        Assert.Equal(reminder ? "2026-03-08T09:59:00.0000000Z" : null, data.GetProperty("reminderUtc").GetString());
        string text = CliOutputFormatter.FormatRoutineNextOccurrence(routine, zone, occurrence, jsonOutput: false, redactOutput: true);
        Assert.Contains("-07:00", text);
        Assert.DoesNotContain("Private", text);
        Assert.Equal(reminder, text.Contains("Reminder UTC", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, RoutineTriggerKind.Application)]
    [InlineData(true, RoutineTriggerKind.Application)]
    [InlineData(false, RoutineTriggerKind.Network)]
    [InlineData(true, RoutineTriggerKind.Network)]
    [InlineData(false, RoutineTriggerKind.Scheduled)]
    [InlineData(true, RoutineTriggerKind.Scheduled)]
    [InlineData(false, RoutineTriggerKind.DeviceChange)]
    [InlineData(true, RoutineTriggerKind.DeviceChange)]
    [InlineData(false, RoutineTriggerKind.DeviceAvailability)]
    [InlineData(true, RoutineTriggerKind.DeviceAvailability)]
    public void RoutineDetails_RedactsSensitiveFieldsWithoutChangingConfiguration(bool jsonOutput, RoutineTriggerKind triggerKind)
    {
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Private routine",
            Conditions = new() { Device = new() { Id = "Private required", Name = "Private requirement" }, ApplicationPath = @"C:\Private\required.exe", ConnectedNetwork = "Private required network" },
            Triggers = [new RoutineTrigger { Id = "first", Kind = triggerKind, ApplicationMode = ApplicationTriggerMode.ProcessFocus, Device = new() { Id = "Private trigger", Name = "Private device", StableId = "Private stable" }, AppPath = @"C:\Private\app.exe", TitlePattern = "Private title", NetworkName = "Private network", Days = [DayOfWeek.Friday, DayOfWeek.Monday], Time = new TimeOnly(7, 5), NotifyBeforeRun = triggerKind == RoutineTriggerKind.Scheduled }, new() { Id = "extra", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Private\Extra.exe", ApplicationMode = ApplicationTriggerMode.ProcessFocus, TitlePattern = "Private extra title" },
                new() { Id = "network", Kind = RoutineTriggerKind.Network, NetworkName = "Private other network" }],
            OutputDeviceId = "Private output ID",
            OutputDeviceStableId = "Private stable output",
            OutputDeviceName = "Private speakers",
            InputDeviceId = "Private input ID",
            InputDeviceStableId = "Private stable input",
            InputDeviceName = "Private microphone",
            OutputVolumePercent = 35,
            InputVolumePercent = 45,
        };
        JsonObject original = JsonSerializer.SerializeToNode(routine)!.AsObject();

        string redacted = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput, redactOutput: true);
        string raw = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput);

        Assert.DoesNotContain("Private", redacted);
        if (triggerKind == RoutineTriggerKind.Application)
        {
            Assert.Contains("Private title", raw);
            Assert.Contains("Private", routine.TriggerAppPath);
        }
        if (triggerKind == RoutineTriggerKind.Network)
        {
            Assert.Contains("Private network", raw);
        }
        Assert.True(JsonNode.DeepEquals(original, JsonSerializer.SerializeToNode(routine)));
        if (jsonOutput)
        {
            JsonObject rawData = (JsonObject)JsonNode.Parse(raw)!["data"]!;
            Assert.Equal(routine.OutputDeviceStableId, rawData["outputDeviceStableId"]!.GetValue<string>());
            Assert.Equal(routine.InputDeviceStableId, rawData["inputDeviceStableId"]!.GetValue<string>());
            JsonObject data = (JsonObject)JsonNode.Parse(redacted)!["data"]!;
            Assert.Equal(original.Select(static p => p.Key).Order(StringComparer.OrdinalIgnoreCase),
                data.Select(static p => p.Key).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(35, data["outputVolumePercent"]!.GetValue<int>());
            Assert.Equal(45, data["inputVolumePercent"]!.GetValue<int>());
            Assert.Equal(triggerKind == RoutineTriggerKind.Scheduled, data["triggers"]![0]!["notifyBeforeRun"]!.GetValue<bool>());
            Assert.Equal(triggerKind.ToString(), data["triggers"]![0]!["kind"]!.GetValue<string>());
            Assert.Equal("07:05:00", data["triggers"]![0]!["time"]!.GetValue<string>());
            Assert.Equal(["Monday", "Friday"], data["triggers"]![0]!["days"]!.AsArray().Select(static value => value!.GetValue<string>()));
        }
    }

    [Fact]
    public void RoutineListReadsApplicationAndScheduleFieldsFromTheirOwnTriggers()
    {
        var routine = new AudioRoutine
        {
            Name = "Mixed triggers",
            OutputVolumePercent = 35,
            Triggers = [new() { Kind = RoutineTriggerKind.AudioPilotStartup },
                new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\game.exe" },
                new() { Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(19, 30), Days = [DayOfWeek.Friday, DayOfWeek.Monday], TimeZoneId = "UTC", NotifyBeforeRun = true }]
        };
        string json = CliOutputFormatter.FormatRoutineList([routine], jsonOutput: true);
        Assert.Contains("19:30", json);
        Assert.Contains("Monday, Friday", json);
        Assert.Contains("game.exe", json);
        string text = CliOutputFormatter.FormatRoutineList([routine], jsonOutput: false);
        Assert.Contains("Schedule: 19:30", text);
        Assert.Contains("App: C:\\Apps\\game.exe", text);
        Assert.DoesNotContain("game.exe", CliOutputFormatter.FormatRoutineList([routine], jsonOutput: true, redactOutput: true));
    }
}
