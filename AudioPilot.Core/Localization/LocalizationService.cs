using System.ComponentModel;
using System.Globalization;
using System.Resources;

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
        new LanguageOption("System", new("Language_System")),
        new LanguageOption("en", new("Language_English")),
        new LanguageOption("es", new("Language_Spanish")),
        new LanguageOption("pt-BR", new("Language_PortugueseBrazil")),
        new LanguageOption("de", new("Language_German")),
        new LanguageOption("fr", new("Language_French")),
        new LanguageOption("zh-Hans", new("Language_ChineseSimplified")),
        new LanguageOption("ru", new("Language_Russian")),
        new LanguageOption("ja", new("Language_Japanese")),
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
        Revision++;
        PropertyChanged?.Invoke(this, LanguageChanged);
        PropertyChanged?.Invoke(this, EffectiveLanguageChanged);
        PropertyChanged?.Invoke(this, RevisionChanged);
        PropertyChanged?.Invoke(this, TextChanged);
    }

    public string Format(LocalizedText text) => Format(text.Key, text.Arguments, _culture);

    public string FormatKey(string key, params object?[] arguments) => Format(key, arguments, _culture);

    private static string Format(string key, object?[] arguments, CultureInfo culture)
    {
        if (arguments.Length == 0) return GetText(key, culture);
        object?[]? translated = null;
        for (int index = 0; index < arguments.Length; index++)
        {
            if (arguments[index] is not LocalizedText nested) continue;
            if (translated == null)
            {
                translated = new object?[arguments.Length];
                Array.Copy(arguments, translated, arguments.Length);
            }
            translated[index] = Format(nested.Key, nested.Arguments, culture);
        }
        return string.Format(CultureInfo.CurrentCulture, GetText(key, culture), translated ?? arguments);
    }

    public string FormatValue(object? value) => value switch
    {
        LocalizedText text => Format(text),
        Func<LocalizationService, string> projection => projection(this),
        Enum option => Resources.GetString($"Enum_{option.GetType().Name}_{option}", _culture) ?? option.ToString(),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty,
    };
}
