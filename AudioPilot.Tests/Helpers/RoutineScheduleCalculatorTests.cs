using System.Globalization;
using AudioPilot.Models;

namespace AudioPilot.Tests.Helpers;

public sealed class RoutineScheduleCalculatorTests
{
    [Theory]
    [InlineData("UTC", "2026-01-05T08:59:00Z", 9, 0, null, "2026-01-05T09:00:00Z")]
    [InlineData("UTC", "2026-01-05T09:00:00Z", 9, 0, null, "2026-01-06T09:00:00Z")]
    [InlineData("UTC", "2026-01-05T09:00:00Z", 9, 0, DayOfWeek.Monday, "2026-01-12T09:00:00Z")]
    [InlineData("Pacific Standard Time", "2026-03-08T09:59:00Z", 2, 30, null, "2026-03-08T10:00:00Z")]
    [InlineData("Pacific Standard Time", "2026-11-01T08:29:00Z", 1, 30, null, "2026-11-01T08:30:00Z")]
    [InlineData("Pacific Standard Time", "2026-11-01T08:30:00Z", 1, 30, null, "2026-11-02T09:30:00Z")]
    [InlineData("Pacific Standard Time", "2026-01-06T06:00:00Z", 23, 0, DayOfWeek.Monday, "2026-01-06T07:00:00Z")]
    // Lord Howe advances by 30 minutes. The local Sunday starts on Saturday UTC.
    [InlineData("Lord Howe Standard Time", "2026-10-03T15:29:00Z", 2, 10, DayOfWeek.Sunday, "2026-10-03T15:30:00Z")]
    [InlineData("Lord Howe Standard Time", "2026-04-04T14:44:00Z", 1, 45, DayOfWeek.Sunday, "2026-04-04T14:45:00Z")]
    [InlineData("Lord Howe Standard Time", "2026-04-04T14:46:00Z", 1, 45, DayOfWeek.Sunday, "2026-04-11T15:15:00Z")]
    public void NextOccurrence_MatchesExecutionRules(string zoneId, string after, int hour, int minute, DayOfWeek? day, string expected)
    {
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        DateTime afterUtc = DateTime.Parse(after, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        DateTime expectedUtc = DateTime.Parse(expected, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(hour, minute),
            ScheduleDays = day.HasValue ? [day.Value] : [],
        };

        Assert.True(RoutineScheduleCalculator.TryGetNextOccurrence(routine, zone, afterUtc, out DateTime next));
        Assert.Equal(expectedUtc, next);
        Assert.True(RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(routine, zone, next.AddSeconds(-1), next, false, out DateTime actual));
        Assert.Equal(next, actual);
    }

    [Fact]
    public void CatchUp_SelectsLatestWeeklyOccurrenceAcrossALongGap()
    {
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(9, 0),
            ScheduleDays = [DayOfWeek.Monday],
        };
        DateTime start = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime end = new(2026, 1, 6, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(routine, TimeZoneInfo.Utc, start, end, false, out DateTime occurrence));
        Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc), occurrence);
    }

    [Fact]
    public void OccurrenceSearch_StopsAtMaximumSupportedDate()
    {
        var routine = new AudioRoutine { TriggerKind = RoutineTriggerKind.Scheduled, ScheduleTime = new TimeOnly(23, 59) };
        DateTime lastMinute = new(9999, 12, 31, 23, 59, 0, DateTimeKind.Utc);

        Assert.True(RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(routine, TimeZoneInfo.Utc, lastMinute, DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), true, out DateTime occurrence));
        Assert.Equal(lastMinute, occurrence);
        Assert.False(RoutineScheduleCalculator.TryGetNextOccurrence(routine, TimeZoneInfo.Utc, lastMinute, out _));
    }

    [Fact]
    public void SpringForwardAcrossMidnight_FindsShiftedOccurrenceInWindowStartingAtMidnight()
    {
        var adjustment = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 23, 0, 0), 3, 28),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 23, 0, 0), 10, 24));
        var zone = TimeZoneInfo.CreateCustomTimeZone("MidnightDst", TimeSpan.FromHours(-2), "MidnightDst", "MidnightDst", "MidnightDst Daylight", [adjustment]);

        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(23, 30),
            ScheduleDays = [DayOfWeek.Saturday],
        };

        // 2026-03-28 (Saturday) 23:30 is invalid -> shifts to 2026-03-29 00:00 local (UTC-1) = 2026-03-29 01:00 UTC.
        DateTime shiftedUtc = new(2026, 3, 29, 1, 0, 0, DateTimeKind.Utc);
        Assert.True(RoutineScheduleCalculator.TryGetScheduledOccurrenceInWindow(
            routine, zone, shiftedUtc, shiftedUtc.AddMinutes(5), includeWindowStart: true, out DateTime actual));
        Assert.Equal(shiftedUtc, actual);
    }

    [Fact]
    public void InvalidTimeZone_DoesNotThrow_SkipsInvalidTriggerAndReturnsUnavailablePreview()
    {
        DateTime nowUtc = new(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc);
        var invalidOnly = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(9, 0),
            ScheduleTimeZoneId = "Invalid/NonExistent_Zone",
        };

        Assert.Null(RoutineScheduleCalculator.GetSchedulePreview(invalidOnly, nowUtc));
        Assert.Equal("Schedule unavailable. Check its time zone and weekdays.", RoutineScheduleCalculator.BuildPreview(invalidOnly, nowUtc, automaticPaused: false));

        var mixed = new AudioRoutine
        {
            Id = "mixed",
            Triggers =
            [
                new() { Id = "bad", Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(8, 30), TimeZoneId = "Invalid/NonExistent_Zone" },
                new() { Id = "good", Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(9, 0), TimeZoneId = "UTC" },
            ],
        };

        var preview = RoutineScheduleCalculator.GetSchedulePreview(mixed, nowUtc);
        Assert.NotNull(preview);
        Assert.Equal("good", preview.Value.NextTrigger.TriggerIdentity);
        Assert.Equal(new DateTime(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc), preview.Value.NextUtc);
    }
}
