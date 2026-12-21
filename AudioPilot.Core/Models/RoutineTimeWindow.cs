using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Models;

/// <summary>A wall-clock eligibility window whose weekdays refer to the start of an overnight range.</summary>
public sealed record RoutineTimeWindow
{
    public TimeOnly Start { get; init; } = new(9, 0);
    public TimeOnly End { get; init; } = new(17, 0);
    public bool AllDay { get; init; }
    public ImmutableArray<DayOfWeek> Days { get; init; } = [];
    public string TimeZoneId { get; init; } = TimeZoneInfo.Local.Id;
    [JsonIgnore] internal string ConfigurationKey => $"{Start:HH:mm:ss}\u001f{End:HH:mm:ss}\u001f{AllDay}\u001f{string.Join(',', (Days.IsDefault ? [] : Days).Distinct().Order())}\u001f{TimeZoneId}";
    [JsonIgnore]
    public string Summary => FormatSummary(LocalizationService.English);

    internal string FormatSummary(LocalizationService localization, bool includeTimeZone = true)
    {
        string days = Days.IsDefaultOrEmpty ? localization["Routine_EveryDay"] :
            string.Join(", ", Days.Distinct().Order().Select(day => localization.FormatValue(day)));
        string hours = AllDay ? localization["Routine_AllDay"] :
            $"{Start.ToString("t", CultureInfo.CurrentCulture)}–{End.ToString("t", CultureInfo.CurrentCulture)}{(End < Start ? localization["Routine_NextDay"] : string.Empty)}";
        return includeTimeZone ? $"{days}: {hours} [{TimeZoneId}]" : $"{days}: {hours}";
    }

    public bool Equals(RoutineTimeWindow? other) => other != null && Start == other.Start && End == other.End &&
        AllDay == other.AllDay && string.Equals(TimeZoneId, other.TimeZoneId, StringComparison.Ordinal) &&
        (Days.AsSpan().SequenceEqual(other.Days.AsSpan()) ||
            (!Days.IsDefaultOrEmpty && !other.Days.IsDefaultOrEmpty && Days.Distinct().Order().SequenceEqual(other.Days.Distinct().Order())));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Start);
        hash.Add(End);
        hash.Add(AllDay);
        hash.Add(TimeZoneId, StringComparer.Ordinal);
        if (!Days.IsDefaultOrEmpty)
            foreach (DayOfWeek day in Days.Distinct().Order()) hash.Add(day);
        return hash.ToHashCode();
    }

    internal string? Validate() => ValidateMessage() is { } message ? LocalizationService.English.Format(message) : null;

    internal LocalizedText? ValidateMessage() => ValidateMessage(out _);

    internal LocalizedText? ValidateMessage(out TimeZoneInfo? resolvedTimeZone)
    {
        resolvedTimeZone = null;
        if (!Days.IsDefault)
        {
            for (int i = 0; i < Days.Length; i++)
            {
                if (!Enum.IsDefined(Days[i]))
                {
                    return new("Message_ChooseValidWeekdaysForTheTimeCondition");
                }
            }
        }

        if (!AllDay && (Start.Ticks % TimeSpan.TicksPerMinute != 0 || End.Ticks % TimeSpan.TicksPerMinute != 0))
            return new("Message_UseHoursAndMinutesForTheTime");
        if (!AllDay && Start == End) return new("Message_TheTimeConditionNeedsDifferentStartAnd");
        if (!TryResolveTimeZone(TimeZoneId, out TimeZoneInfo zone))
            return new("Message_TheTimeConditionRequiresAValidTime");
        resolvedTimeZone = zone;
        return null;
    }

    internal bool Contains(DateTimeOffset now) =>
        Contains(now, TryResolveTimeZone(TimeZoneId, out TimeZoneInfo zone)
            ? zone
            : TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));

    internal bool Contains(DateTimeOffset now, TimeZoneInfo timeZone)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(now, timeZone);
        TimeOnly time = TimeOnly.FromDateTime(local.DateTime);
        DayOfWeek day = local.DayOfWeek;
        if (!AllDay)
        {
            if (Start < End) { if (time < Start || time >= End) return false; }
            else
            {
                if (time >= End && time < Start) return false;
                if (time < End) day = (DayOfWeek)(((int)day + 6) % 7);
            }
        }

        if (Days.IsDefaultOrEmpty)
        {
            return true;
        }

        for (int i = 0; i < Days.Length; i++)
        {
            if (Days[i] == day)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryResolveTimeZone(string? timeZoneId, out TimeZoneInfo timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            timeZone = TimeZoneInfo.Local;
            return false;
        }

        TimeZoneInfo local = TimeZoneInfo.Local;
        if (string.Equals(timeZoneId, local.Id, StringComparison.Ordinal))
        {
            timeZone = local;
            return true;
        }

        if (string.Equals(timeZoneId, "UTC", StringComparison.OrdinalIgnoreCase))
        {
            timeZone = TimeZoneInfo.Utc;
            return true;
        }

        try
        {
            timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            timeZone = local;
            return false;
        }
    }
}
