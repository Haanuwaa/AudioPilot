using System.Globalization;
using AudioPilot.Localization;

namespace AudioPilot.Helpers
{
    internal static class TimeZoneDisplayFormatter
    {
        internal static string FormatRoutineZone(string? id, bool details = false, LocalizationService? localization = null)
        {
            localization ??= LocalizationService.English;
            if (RoutineScheduleCalculator.TryResolveRoutineTimeZone(id, out var zone))
                return details ? FormatDetails(zone, localization) : FormatCompact(zone);
            return details ? localization.FormatKey("Routine_InvalidTimeZoneId", id) : localization["Routine_InvalidTimeZone"];
        }

        internal static string FormatCompact(TimeZoneInfo timeZone, DateTime? occurrenceUtc = null)
        {
            ArgumentNullException.ThrowIfNull(timeZone);

            string zoneName = GetCompactZoneName(timeZone.Id);
            TimeSpan offset = occurrenceUtc is { } utc ? timeZone.GetUtcOffset(utc) : timeZone.BaseUtcOffset;
            string offsetLabel = FormatUtcOffset(offset);
            // Windows also uses offsets as zone IDs, e.g. UTC or UTC-11.
            if (zoneName == offsetLabel ||
                (offsetLabel.EndsWith(":00", StringComparison.Ordinal) && offsetLabel.AsSpan(..^3).SequenceEqual(zoneName)))
                return offsetLabel;
            return $"{zoneName} · {offsetLabel}";
        }

        internal static string FormatDetails(TimeZoneInfo timeZone, LocalizationService? localization = null)
        {
            ArgumentNullException.ThrowIfNull(timeZone);
            localization ??= LocalizationService.English;
            return $"{localization.FormatTimeZoneName(timeZone.DisplayName)}{Environment.NewLine}{localization.FormatKey("Routine_WindowsTimeZoneId", timeZone.Id)}";
        }

        private static string GetCompactZoneName(string timeZoneId)
        {
            const string standardSuffix = " Standard Time";
            if (timeZoneId.EndsWith(standardSuffix, StringComparison.Ordinal))
            {
                string compact = timeZoneId[..^standardSuffix.Length];
                return string.IsNullOrWhiteSpace(compact) ? timeZoneId : compact;
            }

            return timeZoneId;
        }

        private static string FormatUtcOffset(TimeSpan offset)
        {
            if (offset == TimeSpan.Zero)
            {
                return "UTC";
            }

            char sign = offset < TimeSpan.Zero ? '-' : '+';
            TimeSpan magnitude = offset.Duration();
            return string.Create(
                CultureInfo.InvariantCulture,
                $"UTC{sign}{magnitude.Hours:00}:{magnitude.Minutes:00}");
        }
    }
}
