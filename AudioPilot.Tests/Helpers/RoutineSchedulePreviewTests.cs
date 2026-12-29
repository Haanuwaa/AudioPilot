using System.Text.Json;
using AudioPilot.Models;

namespace AudioPilot.Tests.Helpers;

public sealed class RoutineSchedulePreviewTests
{
    [Theory]
    [InlineData("UTC", "UTC")]
    [InlineData("UTC-11", "UTC-11:00")]
    [InlineData("UTC+12", "UTC+12:00")]
    [InlineData("GMT Standard Time", "GMT · UTC")]
    [InlineData("India Standard Time", "India · UTC+05:30")]
    public void CompactZoneShowsAnOffsetOnceAndPreservesNamedZones(string id, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
        Assert.Equal(expected, TimeZoneDisplayFormatter.FormatCompact(zone));
    }

    [Theory]
    [InlineData(1, 10, false, "UTC-05:00")]
    [InlineData(7, 10, false, "UTC-04:00")]
    [InlineData(3, 8, true, "UTC-04:00")]
    [InlineData(11, 1, true, "UTC-05:00")]
    public void Preview_UsesOffsetAtTheDisplayedInstant(int month, int day, bool active, string offset)
    {
        var routine = new AudioRoutine
        {
            Enabled = true,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "Eastern Standard Time", Time = new(0, 0), EndTime = new(4, 0) }]
        };
        var now = new DateTime(2026, month, day, active ? 5 : 12, 30, 0, DateTimeKind.Utc);
        string preview = RoutineScheduleCalculator.BuildPreview(routine, now, automaticPaused: false);
        Assert.Contains(active ? "Current schedule ends" : "Next scheduled trigger", preview, StringComparison.Ordinal);
        Assert.Contains(offset, preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Preview_IgnoresAnInvalidRangeWhenAnotherTriggerIsValid()
    {
        var routine = new AudioRoutine
        {
            Enabled = true,
            Triggers = [
                new() { Id = "invalid", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(10, 0, 1), EndTime = new(12, 0) },
                new() { Id = "valid", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(14, 0) }]
        };
        var now = new DateTime(2026, 7, 10, 11, 0, 0, DateTimeKind.Utc);
        var preview = RoutineScheduleCalculator.GetSchedulePreview(routine, now);
        Assert.NotNull(preview);
        Assert.Null(preview.Value.CurrentRange);
        Assert.Contains("Next scheduled trigger", RoutineScheduleCalculator.BuildPreview(routine, now, false), StringComparison.Ordinal);
    }

    [Fact]
    public void OverlappingRanges_UseLatestActiveEndAndEarliestUpcomingStart()
    {
        var routine = new AudioRoutine
        {
            Enabled = true,
            Triggers = [
                new() { Id = "first", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(6, 0), EndTime = new(12, 0) },
                new() { Id = "later", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0), EndTime = new(13, 0) },
                new() { Id = "next", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(11, 0) }]
        };
        var now = new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc);
        var preview = RoutineScheduleCalculator.GetSchedulePreview(routine, now);
        Assert.NotNull(preview);
        Assert.Equal(now.AddHours(3), preview.Value.CurrentRange?.EndUtc);
        Assert.Equal(now.AddHours(1), preview.Value.NextUtc);
        Assert.Equal("next", preview.Value.NextTrigger.TriggerIdentity);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(TimeSpan.TicksPerSecond, false)]
    public void ImportRejectsSubminuteSchedulesWithoutSilentlyChangingTheirTime(long extraTicks, bool valid)
    {
        TimeOnly time = new(TimeSpan.TicksPerHour * 12 + extraTicks);
        var routine = new AudioRoutine
        {
            OutputVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = time, TimeZoneId = "UTC" }]
        };
        var settings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new Settings { Routines = new() { Items = [routine] } }))!;
        SettingsValidationService.Normalize(settings);
        AudioRoutine saved = Assert.Single(settings.Routines.Items);
        Assert.Equal(time, saved.ScheduleTime);
        Assert.Equal(valid, saved.ValidateTriggers() == null);
        Assert.Equal(valid, RoutineScheduleCalculator.GetSchedulePreview(saved, new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc)).HasValue);
        if (!valid)
        {
            Assert.Contains("whole minutes", saved.ValidateTriggers()!, StringComparison.Ordinal);
            RoutineTrigger trigger = Assert.Single(saved.Triggers);
            Assert.NotEqual(trigger.ConfigurationKey, (trigger with { Time = new(12, 0) }).ConfigurationKey);
        }
    }

    [Theory]
    [InlineData("Fixture/MissingZone", false)]
    [InlineData("UTC", true)]
    [InlineData("", true)]
    public void ImportNormalization_PreservesExplicitInvalidZonesAndDefaultsOnlyMissingValues(string id, bool valid)
    {
        var routine = new AudioRoutine { OutputVolumePercent = 40, TriggerKind = RoutineTriggerKind.Scheduled, ScheduleTime = new(12, 0), ScheduleTimeZoneId = id };
        var settings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new Settings { Routines = new() { Items = [routine] } }))!;
        SettingsValidationService.Normalize(settings);
        var saved = Assert.Single(settings.Routines.Items);
        Assert.Equal(string.IsNullOrEmpty(id) ? TimeZoneInfo.Local.Id : id, saved.ScheduleTimeZoneId);
        Assert.Equal(valid, saved.ValidateTriggers() == null);
        Assert.Equal(valid, saved.ExpandAutomaticTriggers().Any());
        Assert.Equal(valid, RoutineScheduleCalculator.GetSchedulePreview(saved, new DateTime(2026, 10, 29, 0, 0, 0, DateTimeKind.Utc)).HasValue);
    }

    [Theory]
    [InlineData(true, false, "Next scheduled trigger")]
    [InlineData(true, true, "paused")]
    [InlineData(false, false, "disabled")]
    public void Preview_UsesTheEarliestTriggerAndExplainsPauseAndRequirements(bool enabled, bool paused, string expected)
    {
        var routine = new AudioRoutine
        {
            Enabled = enabled,
            OutputVolumePercent = 40,
            Triggers = [
            new() { Id = "late", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(15, 0) },
            new() { Id = "early", Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(12, 0) }]
        };
        DateTime now = new(2026, 10, 29, 0, 0, 0, DateTimeKind.Utc);
        var schedule = RoutineScheduleCalculator.GetSchedulePreview(routine, now);
        Assert.NotNull(schedule);
        Assert.Equal("early", schedule.Value.NextTrigger.TriggerIdentity);
        Assert.Equal(now.AddHours(12), schedule.Value.NextUtc);
        string preview = RoutineScheduleCalculator.BuildPreview(routine, now, paused);
        Assert.Contains(expected, preview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("UTC", preview, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Requirements still apply", preview, StringComparison.Ordinal);
    }
}
