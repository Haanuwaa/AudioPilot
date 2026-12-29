using System.Globalization;
using System.Resources;
using AudioPilot.Localization;

namespace AudioPilot.Cli;

/// <summary>Presentation only. Concurrent requests never change desktop resources or numeric formatting.</summary>
internal static class CliLanguage
{
    private static readonly AsyncLocal<LocalizationService?> Current = new();
    private static readonly ResourceManager ReferenceResources = new("AudioPilot.Cli.Help.CliReference", typeof(CliLanguage).Assembly);

    // English lives in the canonical command and key metadata used for docs and JSON.
    internal static ResourceSet? Reference => Code == "en" ? null
        : ReferenceResources.GetResourceSet(CultureInfo.GetCultureInfo(Code), createIfNotExists: true, tryParents: false);
    internal static string? KeyText(string key) => Reference?.GetString("key." + key);

    public static LocalizationService Localization => Current.Value ?? LocalizationService.English;
    public static string Code => Current.Value?.EffectiveLanguage ?? "en";

    public static Scope Use(string code)
    {
        if (Code == code) return default;
        var previous = Current.Value;
        Current.Value = code == "en" ? null : new LocalizationService(code);
        return new Scope(previous);
    }

    internal readonly struct Scope(LocalizationService? previous) : IDisposable
    {
        private readonly bool _changed = true;
        public void Dispose()
        {
            if (_changed) Current.Value = previous;
        }
    }

    // Validate before dispatch, including help paths that can ignore trailing arguments.
    internal static bool TrySelect(ref string[] args, bool interactive, Func<string?> readLanguage, out string code)
    {
        bool json = CliHostUtilities.PrefersJson(args);
        code = "en";
        int flag = Array.FindIndex(args, static value => value.Trim().Equals("--lang", StringComparison.OrdinalIgnoreCase));
        if (flag >= 0)
        {
            if (flag == 0 || flag != args.Length - 2) return false;
            string? explicitCode = LocalizationService.FindRegisteredCode(args[^1].Trim());
            if (explicitCode == null) return false;
            args = args[..^2];
            if (!json) code = explicitCode;
        }
        else if (interactive && !json)
        {
            code = LocalizationService.NormalizeLanguage(readLanguage());
        }
        return true;
    }
}
