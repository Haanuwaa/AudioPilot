using System.ComponentModel;
using System.Globalization;
using System.Resources;
using AudioPilot.Models;

namespace AudioPilot.Localization;

/// <summary>A display message whose arguments can be rendered in the language current at presentation time.</summary>
public sealed record LocalizedText(string Key, params object?[] Arguments);

public sealed record LanguageOption(string Code, LocalizedText Label);

/// <summary>Resolves bundled translations without changing regional formatting or process-wide culture.</summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources = new("AudioPilot.Localization.Strings", typeof(LocalizationService).Assembly);
    private static readonly PropertyChangedEventArgs LanguageChanged = new(nameof(Language));
    private static readonly PropertyChangedEventArgs EffectiveLanguageChanged = new(nameof(EffectiveLanguage));
    private static readonly PropertyChangedEventArgs RevisionChanged = new(nameof(Revision));
    private static readonly PropertyChangedEventArgs TextChanged = new("Item[]");
    private readonly CultureInfo _systemCulture;
    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    public static IReadOnlyList<LanguageOption> Languages { get; } = Array.AsReadOnly(
    [
        // Keep the system setting and English easy to recover. Then group native names by script.
        new LanguageOption("System", new("Language_System")),
        new LanguageOption("en", new("Language_English")),
        new LanguageOption("id", new("Language_Indonesian")),
        new LanguageOption("de", new("Language_German")),
        new LanguageOption("es", new("Language_Spanish")),
        new LanguageOption("fr", new("Language_French")),
        new LanguageOption("it", new("Language_Italian")),
        new LanguageOption("pl", new("Language_Polish")),
        new LanguageOption("pt-BR", new("Language_PortugueseBrazil")),
        new LanguageOption("tr", new("Language_Turkish")),
        new LanguageOption("ru", new("Language_Russian")),
        new LanguageOption("uk", new("Language_Ukrainian")),
        new LanguageOption("ar", new("Language_Arabic")),
        new LanguageOption("hi", new("Language_Hindi")),
        new LanguageOption("th", new("Language_Thai")),
        new LanguageOption("ja", new("Language_Japanese")),
        new LanguageOption("zh-Hans", new("Language_ChineseSimplified")),
        new LanguageOption("zh-Hant", new("Language_ChineseTraditional")),
        new LanguageOption("ko", new("Language_Korean")),
    ]);
    public static LocalizationService Default { get; } = new();
    internal static LocalizationService English { get; } = new("en");

    public LocalizationService(string language = "System", CultureInfo? systemCulture = null)
    {
        _systemCulture = systemCulture ?? CultureInfo.CurrentUICulture;
        SetLanguage(language);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Language { get; private set; } = string.Empty;
    public string EffectiveLanguage => _culture.Name;
    public int Revision { get; private set; }
    public string this[string key] => GetText(key, _culture);

    private static string GetText(string key, CultureInfo culture) => Resources.GetString(key, culture)
        ?? Resources.GetString(key, CultureInfo.InvariantCulture) ?? "Text unavailable.";

    public static string NormalizeLanguage(string? language)
    {
        string requested = language?.Trim() ?? string.Empty;
        if (requested.Length == 0) return "System";
        if (FindRegisteredCode(requested) is { } exact) return exact;
        try { return ResolveSupportedCulture(CultureInfo.GetCultureInfo(requested)) ?? "System"; }
        catch (CultureNotFoundException) { return "System"; }
    }

    // The CLI accepts registered codes only, while Windows language selection also walks parent cultures.
    internal static string? FindRegisteredCode(string name)
    {
        for (int i = 0; i < Languages.Count; i++)
        {
            string code = Languages[i].Code;
            if (code.Equals(name, StringComparison.OrdinalIgnoreCase)) return code;
        }
        return null;
    }

    private static string? ResolveSupportedCulture(CultureInfo culture)
    {
        for (CultureInfo current = culture; current.Name.Length != 0; current = current.Parent)
            if (FindRegisteredCode(current.Name) is { } match && match != "System") return match;
        return null;
    }

    public void SetLanguage(string? language)
    {
        string normalized = NormalizeLanguage(language);
        string effective = normalized == "System" ? ResolveSupportedCulture(_systemCulture) ?? "en" : normalized;
        if (Language == normalized && _culture.Name == effective) return;
        Language = normalized;
        _culture = CultureInfo.GetCultureInfo(effective);
        _speech = null;
        Revision++;
        PropertyChanged?.Invoke(this, LanguageChanged);
        PropertyChanged?.Invoke(this, EffectiveLanguageChanged);
        PropertyChanged?.Invoke(this, RevisionChanged);
        PropertyChanged?.Invoke(this, TextChanged);
    }

    // Turkish casing matches ÇIKIŞ to çıkış, but also let users find acronyms like MIDI by typing midi.
    internal bool ContainsForSearch(string text, string query) =>
        _culture.CompareInfo.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0
        || (_culture.Name == "tr" && text.Contains(query, StringComparison.OrdinalIgnoreCase));

    public string Format(LocalizedText text) => Format(text.Key, text.Arguments, _culture);

    // In mixed-direction text an arrow can point back at the original value.
    internal string FormatTransition(string before, string after) =>
        string.Format(CultureInfo.CurrentCulture, this["Common_ValueTransition"], before, after);

    // WPF can separate a regional clock's Latin AM/PM from its digits in an RTL paragraph.
    // Start the clock left-to-right, then restore the paragraph direction before any zone or label.
    internal string FormatClockText(string value) => _culture.TextInfo.IsRightToLeft
        ? $"\u200E{value}\u200F" : value;

    internal string FormatTimeZoneName(string name)
    {
        if (!_culture.TextInfo.IsRightToLeft || !name.StartsWith("(UTC", StringComparison.Ordinal)) return name;
        // Anchor both parentheses even when an Arabic city name immediately follows the offset.
        int close = name.IndexOf(')');
        return close < 0 ? name : FormatClockText(name.Insert(close + 1, "\u200E"));
    }

    // Render the same typed values for automation peers. Don't parse the display
    // string or change the localization service used by other bindings.
    private LocalizationService? _speech;
    internal bool SpeakTimes { get; private init; }
    internal LocalizationService Speech => _speech ??= new(EffectiveLanguage) { SpeakTimes = true };

    internal string FormatScheduleTime(TimeOnly time) => SpeakTimes
        ? SpokenClock(time) : FormatClockText(FormatRegionalScheduleTime(time));

    internal string FormatLocalTimestamp(DateTime local, bool forStatus = false)
    {
        var time = TimeOnly.FromDateTime(local);
        if (!SpeakTimes) return $"{local:d} {FormatRegionalScheduleTime(time)}";

        // A voice can read 01/06 as January 6 or June 1. Name the month using
        // the app language where possible, preserving the Windows calendar.
        var region = CultureInfo.CurrentCulture;
        var calendar = region.DateTimeFormat.Calendar;
        string date = calendar switch
        {
            GregorianCalendar when EffectiveLanguage is "ar" or "ru" or "uk" => local.ToString("d MMMM yyyy", _culture),
            // Thai month names are shared, but using the default Thai calendar here would add 543 years.
            GregorianCalendar when EffectiveLanguage == "th" =>
                $"{local.Day} {_culture.DateTimeFormat.GetMonthName(local.Month)} คริสต์ศักราช {local.Year}",
            GregorianCalendar when _culture.Calendar is GregorianCalendar => local.ToString("D", _culture),
            ThaiBuddhistCalendar when region.TwoLetterISOLanguageName == "th" =>
                local.ToString("d MMMM 'พุทธศักราช' yyyy", region),
            UmAlQuraCalendar or HijriCalendar when region.TwoLetterISOLanguageName == "ar" =>
                local.ToString("d MMMM yyyy g", region),
            _ => local.ToString("D", region),
        };
        // French and Spanish update messages already introduce the date with
        // "le" or "del". The schedule end messages instead introduce the hour.
        string clock = SpokenClock(time);
        if (forStatus && EffectiveLanguage is "fr" or "es") return $"{date}, {clock}";
        return FormatKey("Routine_SpokenDateTime", clock, date);
    }

    private string SpokenClock(TimeOnly time)
    {
        // Naayf reads both 00:00 and 12:00 as "twelve". Japanese NVDA
        // announces the colon between hours and minutes literally.
        return (EffectiveLanguage, time.Hour, time.Minute) switch
        {
            ("ar", 0, 0) => "منتصف الليل",
            ("ar", 12, 0) => "الظهر",
            ("ar", _, _) => time.ToString(time.Hour < 12 ? "h':'mm 'صباحًا'" : "h':'mm 'مساءً'", CultureInfo.InvariantCulture),
            ("en", 0, 0) => "midnight",
            ("en", 12, 0) => "noon",
            ("ja", _, 0) => $"{time.Hour}時",
            ("ja", _, _) => $"{time.Hour}時{time.Minute}分",
            _ when CultureInfo.CurrentCulture.TwoLetterISOLanguageName != _culture.TwoLetterISOLanguageName =>
                time.ToString("t", _culture),
            _ => FormatRegionalScheduleTime(time),
        };
    }

    internal static string FormatRegionalScheduleTime(TimeOnly time)
    {
        var region = CultureInfo.CurrentCulture;
        string value = time.ToString("t", region);
        // A custom short clock can omit the period or abbreviate both periods to the same letter.
        if (region.DateTimeFormat.ShortTimePattern.Contains('h'))
        {
            Span<char> otherPeriod = stackalloc char[64];
            if (time.AddHours(12).TryFormat(otherPeriod, out int length, "t", region) &&
                value.AsSpan().Trim().Equals(otherPeriod[..length].Trim(), StringComparison.OrdinalIgnoreCase))
                return time.ToString("HH:mm", region);
        }
        return value;
    }

    internal string FormatTimeRange(TimeOnly start, TimeOnly end)
    {
        string from = FormatScheduleTime(start), to = FormatScheduleTime(end);
        // Some languages put "next day" before the end time.
        if (SpeakTimes)
            return FormatKey(end < start ? "Routine_SpokenOvernightRange" : "Routine_SpokenTimeRange", from, to);
        string range = _culture.TextInfo.IsRightToLeft ? FormatTransition(from, to) : $"{from}–{to}";
        return end < start ? range + this["Routine_NextDay"] : range;
    }

    public string FormatKey(string key, params object?[] arguments) => Format(key, arguments, _culture);

    // Let the localized template choose whether a status includes a date or just a clock.
    private sealed record SpokenTimestamp(DateTimeOffset Value, LocalizationService Text) : IFormattable
    {
        public string ToString(string? format, IFormatProvider? provider) => format switch
        {
            "t" => Text.SpokenClock(TimeOnly.FromDateTime(Value.DateTime)),
            "g" => Text.FormatLocalTimestamp(Value.DateTime, forStatus: true),
            _ => Value.ToString(format, provider),
        };
    }

    private string Format(string key, object?[] arguments, CultureInfo culture)
    {
        if (arguments.Length == 0) return GetText(key, culture);
        object?[]? translated = null;
        for (int index = 0; index < arguments.Length; index++)
        {
            object replacement;
            if (arguments[index] is LocalizedText nested) replacement = Format(nested.Key, nested.Arguments, culture);
            else if (SpeakTimes && arguments[index] is DateTimeOffset timestamp) replacement = new SpokenTimestamp(timestamp, this);
            else continue;
            if (translated == null)
            {
                translated = new object?[arguments.Length];
                Array.Copy(arguments, translated, arguments.Length);
            }
            translated[index] = replacement;
        }
        return string.Format(CultureInfo.CurrentCulture, GetText(key, culture), translated ?? arguments);
    }

    public string FormatValue(object? value) => value switch
    {
        LocalizedText text => Format(text),
        Func<LocalizationService, string> projection => projection(this),
        ObsActivity.Streaming or ObsRequirement.Streaming => this["Obs_Streaming"],
        ObsActivity.Recording or ObsRequirement.Recording => this["Obs_Recording"],
        ObsActivity.Either or ObsRequirement.Either => this["Routine_ObsEither"],
        ObsRequirement.Idle => this["Routine_ObsIdle"],
        ObsRequirement.NotStreaming => this["Routine_ObsNotStreaming"],
        ObsRequirement.NotRecording => this["Routine_ObsNotRecording"],
        Enum option => Resources.GetString($"Enum_{option.GetType().Name}_{option}", _culture) ?? option.ToString(),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty,
    };
}
