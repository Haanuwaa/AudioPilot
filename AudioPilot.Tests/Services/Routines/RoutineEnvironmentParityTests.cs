using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineEnvironmentParityTests
{
    private static RoutineTrigger Overnight => new()
    {
        Kind = RoutineTriggerKind.Scheduled,
        Days = [DayOfWeek.Monday],
        Time = new(22, 0),
        EndTime = new(7, 0),
        TimeZoneId = "UTC",
    };

    [Fact]
    public void OvernightRangeBelongsToItsStartingDayAndCliReportsBothEnds()
    {
        var morning = new DateTime(2026, 12, 22, 6, 59, 0, DateTimeKind.Utc);
        var routine = new AudioRoutine { Id = "night", Name = "Night", MasterVolumePercent = 35, Triggers = [Overnight] };
        Assert.True(RoutineScheduleCalculator.TryGetActiveRange(Overnight, morning, out var start, out var end));
        Assert.Equal(morning.AddMinutes(1), end);
        Assert.Equal(end.AddHours(-9), start);
        Assert.False(RoutineScheduleCalculator.TryGetActiveRange(Overnight, end, out _, out _));
        Assert.False(RoutineScheduleCalculator.TryGetActiveRange(Overnight, morning.AddDays(1), out _, out _));
        Assert.NotNull((Overnight with { EndTime = Overnight.Time }).Validate());
        var preview = RoutineScheduleCalculator.GetSchedulePreview(routine, morning);
        Assert.NotNull(preview);
        Assert.Equal(start.AddDays(7), preview.Value.NextUtc);
        using var json = JsonDocument.Parse(CliOutputFormatter.FormatRoutineNextOccurrence(preview.Value.NextTrigger, preview.Value.NextZone,
            preview.Value.NextUtc, true, currentRangeEndUtc: preview.Value.CurrentRange?.EndUtc));
        Assert.Equal(end, json.RootElement.GetProperty("data").GetProperty("currentRangeEndUtc").GetDateTime());
        Assert.Equal(end.AddDays(7), json.RootElement.GetProperty("data").GetProperty("occurrenceEndUtc").GetDateTime());
    }

    [Fact]
    public void CurrentRangePreviewUsesItsOwnZoneEvenIfTheNextTriggerIsElsewhere()
    {
        var routine = new AudioRoutine
        {
            Enabled = true,
            Triggers = [Overnight, new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "Pacific Standard Time", Time = new(0, 15) }],
        };
        var morning = new DateTime(2026, 12, 22, 6, 59, 0, DateTimeKind.Utc);
        var preview = RoutineScheduleCalculator.BuildPreview(routine, morning, automaticPaused: false);
        Assert.Contains(morning.AddMinutes(1).ToString("g", System.Globalization.CultureInfo.CurrentCulture), preview, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, 8, 4)]
    [InlineData(11, 1, 6)]
    public void OvernightScheduleUsesTheStartingWeekdayAndBothOffsetsOnWake(int month, int day, int elapsedHours)
    {
        var trigger = Overnight with { TimeZoneId = "Eastern Standard Time", Days = [DayOfWeek.Saturday], EndTime = new(3, 0) };
        var start = new DateTime(2026, month, day, month == 3 ? 3 : 2, 0, 0, DateTimeKind.Utc);
        var end = start.AddHours(elapsedHours);
        Assert.True(RoutineScheduleCalculator.TryGetActiveRange(trigger, end.AddMinutes(-1), out var actualStart, out var actualEnd));
        Assert.Equal(start, actualStart);
        Assert.Equal(end, actualEnd);
        Assert.False(RoutineScheduleCalculator.TryGetActiveRange(trigger, end, out _, out _));
    }

    [Fact]
    public void SpringGapCannotCreateAZeroLengthActivationAndRepeatedHourDoesNotRetrigger()
    {
        var trigger = Overnight with { Time = new(2, 10), EndTime = new(2, 50), TimeZoneId = "Eastern Standard Time", Days = [] };
        var zone = TimeZoneInfo.FindSystemTimeZoneById(trigger.TimeZoneId);
        Assert.False(RoutineScheduleCalculator.TryGetRange(trigger, new(2026, 3, 8), zone, out _, out _));
        trigger = trigger with { Time = new(1, 10), EndTime = new(1, 30) };
        var first = new DateTime(2026, 11, 1, 5, 15, 0, DateTimeKind.Utc);
        Assert.True(RoutineScheduleCalculator.TryGetActiveRange(trigger, first, out _, out _));
        Assert.False(RoutineScheduleCalculator.TryGetActiveRange(trigger, first.AddHours(1), out _, out _));
    }

    [Fact]
    public void ConflictWarningsIncludeOvernightIntersectionsAndExcludeMutuallyExclusiveRequirements()
    {
        var a = new AudioRoutine { Id = "a", Name = "A", Enabled = true, MasterVolumePercent = 20, Triggers = [Overnight] };
        var b = new AudioRoutine
        {
            Id = "b",
            Name = "B",
            Enabled = true,
            MasterVolumePercent = 65,
            Triggers = [Overnight with { Days = [DayOfWeek.Tuesday], Time = new(6, 45), EndTime = new(8, 0) }],
        };
        IReadOnlyDictionary<string, string> Conflicts() => AppViewModelRoutineConflictHelper.BuildConflictSummaries(
            [a, b], () => new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, Conflicts().Count);
        a.Conditions = new() { PowerSource = RoutinePowerSource.PluggedIn };
        b.Conditions = new() { PowerSource = RoutinePowerSource.Battery };
        Assert.Empty(Conflicts());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StrictSettingsRoundTripAndCliRedactionCoverEveryNewReference(bool json)
    {
        var input = new RoutineDeviceReference { Id = "Secret mic", Name = "Secret microphone", StableId = "Secret ID", Playback = false };
        var output = new RoutineDeviceReference { Id = "Secret out", Name = "Secret output" };
        var original = new AudioRoutine
        {
            Id = "test",
            Name = "Test",
            MasterVolumePercent = 30,
            Triggers = [Overnight, new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { Device = input } },
                new() { Kind = RoutineTriggerKind.PowerSource, PowerSource = RoutinePowerSource.Battery }],
            Conditions = new()
            {
                Device = output,
                SecondDevice = input,
                Activity = new() { Device = output, Playback = true },
                PowerSource = RoutinePowerSource.Battery,
                ApplicationState = RoutineApplicationState.Foreground,
                ApplicationPath = @"C:\Secret\Secret.exe",
            },
        };
        var imported = JsonSerializer.Deserialize<AudioRoutine>(JsonSerializer.Serialize(original, SettingsJson.Options), SettingsJson.ImportOptions)!;
        Assert.Equal(original.Conditions, imported.Conditions);
        Assert.Equal(Overnight.EndTime, imported.Triggers[0].EndTime);
        Assert.Equal(input, imported.Triggers[1].Activity?.Device);
        Assert.Equal(RoutinePowerSource.Battery, imported.Triggers[2].PowerSource);
        Assert.DoesNotContain("Secret", CliOutputFormatter.FormatRoutineDetails(imported, json, redactOutput: true), StringComparison.OrdinalIgnoreCase);
    }
}
