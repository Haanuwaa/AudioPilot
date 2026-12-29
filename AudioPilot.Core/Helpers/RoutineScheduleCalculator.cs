using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Helpers
{
    /// <summary>Calculates routine occurrences consistently for execution, reminders, the editor, and CLI previews.</summary>
    internal static class RoutineScheduleCalculator
    {
        internal readonly record struct SchedulePreview(AudioRoutine NextTrigger, DateTime NextUtc, TimeZoneInfo NextZone,
            (DateTime EndUtc, TimeZoneInfo Zone)? CurrentRange);

        // Compute both parts from the same validated triggers. Raw settings can include a
        // rejected range alongside a valid schedule, and each may have its own time zone.
        internal static SchedulePreview? GetSchedulePreview(AudioRoutine routine, DateTime nowUtc)
        {
            nowUtc = NormalizeToUtc(nowUtc);
            (AudioRoutine Trigger, DateTime Utc, TimeZoneInfo Zone)? upcoming = null;
            (DateTime EndUtc, TimeZoneInfo Zone)? current = null;
            foreach (AudioRoutine candidate in routine.ExpandAutomaticTriggers(static item => item.Kind == RoutineTriggerKind.Scheduled))
            {
                if (!TryResolveRoutineTimeZone(candidate.ScheduleTimeZoneId, out TimeZoneInfo zone))
                {
                    continue;
                }

                if (candidate.RuntimeTrigger is { EndTime: not null } range
                    && TryGetActiveRange(range, nowUtc, zone, out _, out var end)
                    && (current == null || end > current.Value.EndUtc))
                    current = (end, zone);
                if (TryGetNextOccurrence(candidate, zone, nowUtc, out DateTime next)
                    && (upcoming == null || next < upcoming.Value.Utc))
                    upcoming = (candidate, next, zone);
            }
            return upcoming is { } result ? new SchedulePreview(result.Trigger, result.Utc, result.Zone, current) : null;
        }

        // Resolve both boundaries on the same local calendar as point schedules.
        // The first occurrence wins in a repeated hour. A skipped interval has no lifetime.
        internal static bool TryGetRange(RoutineTrigger trigger, DateOnly date, TimeZoneInfo zone,
            out DateTime startUtc, out DateTime endUtc)
        {
            startUtc = endUtc = default;
            if (trigger.Kind != RoutineTriggerKind.Scheduled || trigger.EndTime is not { } end || end == trigger.Time ||
                trigger.Days is { Count: > 0 } days && !days.Contains(date.DayOfWeek) ||
                !TryCreateScheduledOccurrenceUtc(date, trigger.Time, zone, out startUtc)) return false;

            if (end < trigger.Time)
            {
                if (date == DateOnly.MaxValue) return false;
                date = date.AddDays(1);
            }
            return TryCreateScheduledOccurrenceUtc(date, end, zone, out endUtc) && startUtc < endUtc;
        }

        internal static bool TryGetActiveRange(RoutineTrigger trigger, DateTime nowUtc, out DateTime startUtc, out DateTime endUtc)
        {
            startUtc = endUtc = default;
            if (trigger.EndTime == null || !TryResolveRoutineTimeZone(trigger.TimeZoneId, out var zone)) return false;
            return TryGetActiveRange(trigger, NormalizeToUtc(nowUtc), zone, out startUtc, out endUtc);
        }

        private static bool TryGetActiveRange(RoutineTrigger trigger, DateTime nowUtc, TimeZoneInfo zone,
            out DateTime startUtc, out DateTime endUtc)
        {
            DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone));
            if (TryGetRange(trigger, today, zone, out startUtc, out endUtc) && nowUtc >= startUtc && nowUtc < endUtc)
                return true;
            return trigger.EndTime < trigger.Time && today != DateOnly.MinValue
                && TryGetRange(trigger, today.AddDays(-1), zone, out startUtc, out endUtc) && nowUtc >= startUtc && nowUtc < endUtc;
        }

        internal static string BuildPreview(AudioRoutine routine, DateTime nowUtc, bool automaticPaused) =>
            PreviewPresentation(routine, nowUtc, automaticPaused)(LocalizationService.English);

        // Resolve the occurrence once so the displayed time and accessible name
        // cannot straddle a schedule boundary.
        internal static Func<LocalizationService, string> PreviewPresentation(AudioRoutine routine, DateTime nowUtc, bool automaticPaused)
        {
            if (!routine.Triggers.Any(static item => item?.Kind == RoutineTriggerKind.Scheduled)) return static _ => string.Empty;
            if (GetSchedulePreview(routine, nowUtc) is not { } preview)
            {
                return static text => text["Message_ScheduleUnavailableCheckItsTimeZoneAnd"];
            }

            string? status = !routine.Enabled ? "Message_RoutineDisabled" : automaticPaused ? "Message_AutomaticRoutinesPaused" : null;
            var (utc, zone) = preview.CurrentRange ?? (preview.NextUtc, preview.NextZone);
            string label = preview.CurrentRange.HasValue ? "Message_CurrentScheduleEnds" : "Message_NextScheduledTrigger01RequirementsStill";
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            string zoneLabel = TimeZoneDisplayFormatter.FormatCompact(zone, utc);
            return text =>
            {
                string message = text.FormatKey(label, text.FormatLocalTimestamp(local), zoneLabel);
                return status == null ? message : text.FormatKey("Message_SchedulePrefix", text[status], message);
            };
        }

        /// <summary>Finds the first occurrence strictly after the supplied instant, including weekly schedules across daylight-saving transitions.</summary>
        internal static bool TryGetNextOccurrence(AudioRoutine routine, TimeZoneInfo timeZone, DateTime afterUtc, out DateTime occurrenceUtc)
        {
            occurrenceUtc = default;
            DateTime normalizedUtc = NormalizeToUtc(afterUtc);
            DateOnly startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, timeZone));
            int lastDayNumber = Math.Min(startDate.DayNumber + 14, DateOnly.MaxValue.DayNumber);
            for (int dayNumber = startDate.DayNumber; dayNumber <= lastDayNumber; dayNumber++)
            {
                DateOnly date = DateOnly.FromDayNumber(dayNumber);
                if (OccursOnLocalDate(routine, date.DayOfWeek)
                    && (routine.RuntimeTrigger.EndTime.HasValue
                        ? TryGetRange(routine.RuntimeTrigger, date, timeZone, out DateTime candidateUtc, out _)
                        : TryCreateScheduledOccurrenceUtc(date, routine.ScheduleTime, timeZone, out candidateUtc))
                    && candidateUtc > normalizedUtc)
                {
                    occurrenceUtc = candidateUtc;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryResolveRoutineTimeZone(string? timeZoneId, out TimeZoneInfo timeZone)
        {
            if (string.IsNullOrWhiteSpace(timeZoneId))
            {
                timeZone = TimeZoneInfo.Local;
                return true;
            }

            return RoutineTimeWindow.TryResolveTimeZone(timeZoneId.Trim(), out timeZone);
        }

        internal static DateTime NormalizeToUtc(DateTime now)
        {
            if (now.Kind == DateTimeKind.Utc)
            {
                return now;
            }

            DateTime localNow = now.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(now, DateTimeKind.Local)
                : now;

            return localNow.ToUniversalTime();
        }

        internal static DateTime TruncateToMinute(DateTime utcTime)
        {
            DateTime normalizedUtc = NormalizeToUtc(utcTime);
            return new DateTime(normalizedUtc.Year, normalizedUtc.Month, normalizedUtc.Day, normalizedUtc.Hour, normalizedUtc.Minute, 0, DateTimeKind.Utc);
        }

        /// <summary>Finds the most recent due occurrence so resume catch-up does not scan every missed day.</summary>
        internal static bool TryGetScheduledOccurrenceInWindow(
            AudioRoutine routine,
            TimeZoneInfo routineTimeZone,
            DateTime windowStartUtc,
            DateTime windowEndUtc,
            bool includeWindowStart,
            out DateTime occurrenceUtc)
        {
            occurrenceUtc = default;
            DateTime normalizedStartUtc = NormalizeToUtc(windowStartUtc);
            DateTime normalizedEndUtc = NormalizeToUtc(windowEndUtc);

            if (normalizedEndUtc < normalizedStartUtc)
            {
                return false;
            }

            DateOnly startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(normalizedStartUtc, routineTimeZone));
            DateOnly endDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(normalizedEndUtc, routineTimeZone));
            int minDayNumber = Math.Max(startDate.DayNumber - 1, DateOnly.MinValue.DayNumber);

            for (int dayNumber = endDate.DayNumber; dayNumber >= minDayNumber; dayNumber--)
            {
                DateOnly localDate = DateOnly.FromDayNumber(dayNumber);
                if (!OccursOnLocalDate(routine, localDate.DayOfWeek))
                {
                    continue;
                }

                if (!(routine.RuntimeTrigger.EndTime.HasValue
                    ? TryGetRange(routine.RuntimeTrigger, localDate, routineTimeZone, out DateTime scheduledUtc, out _)
                    : TryCreateScheduledOccurrenceUtc(localDate, routine.ScheduleTime, routineTimeZone, out scheduledUtc)))
                {
                    continue;
                }

                if (scheduledUtc > normalizedEndUtc)
                {
                    continue;
                }

                if (scheduledUtc > normalizedStartUtc || (includeWindowStart && scheduledUtc == normalizedStartUtc))
                {
                    occurrenceUtc = scheduledUtc;
                    return true;
                }
            }

            return false;
        }

        internal static bool TryCreateScheduledOccurrenceUtc(
            DateOnly localDate,
            TimeOnly scheduledTime,
            TimeZoneInfo routineTimeZone,
            out DateTime scheduledUtc)
        {
            DateTime localDateTime = localDate.ToDateTime(scheduledTime, DateTimeKind.Unspecified);
            if (routineTimeZone.IsInvalidTime(localDateTime))
            {
                DateTime firstValidLocalTime = localDateTime;
                for (int minute = 0; minute < 180 && routineTimeZone.IsInvalidTime(firstValidLocalTime); minute++)
                {
                    firstValidLocalTime = firstValidLocalTime.AddMinutes(1);
                }

                if (routineTimeZone.IsInvalidTime(firstValidLocalTime))
                {
                    scheduledUtc = default;
                    return false;
                }

                localDateTime = firstValidLocalTime;
            }

            TimeSpan offset;
            if (routineTimeZone.IsAmbiguousTime(localDateTime))
            {
                offset = routineTimeZone.GetAmbiguousTimeOffsets(localDateTime).Max();
            }
            else
            {
                offset = routineTimeZone.GetUtcOffset(localDateTime);
            }

            long utcTicks = localDateTime.Ticks - offset.Ticks;
            if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            {
                scheduledUtc = default;
                return false;
            }
            scheduledUtc = new DateTime(utcTicks, DateTimeKind.Utc);
            return true;
        }

        private static bool OccursOnLocalDate(AudioRoutine routine, DayOfWeek localDay)
        {
            return routine.ScheduleDays.Count == 0 || routine.ScheduleDays.Contains(localDay);
        }

    }
}
