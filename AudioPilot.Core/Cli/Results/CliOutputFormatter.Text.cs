using System.Globalization;
using System.Resources;

namespace AudioPilot.Cli;

public static partial class CliOutputFormatter
{
    private static readonly ResourceManager Results = new("AudioPilot.Cli.Results.CliResults", typeof(CliOutputFormatter).Assembly);

    private static bool Localized => CliLanguage.Code != "en";

    // English text and the JSON protocol predate localized output. Only select localized
    // labels at the presentation boundary, never on an assembled line containing user data.
    private static string Ui(string original, string key) => Localized ? CliLanguage.Localization[key] : original;
    private static string Result(string key) => Results.GetString(key, CultureInfo.GetCultureInfo(CliLanguage.Code))!;
    private static string Result(string key, string argument) => string.Format(CultureInfo.InvariantCulture, Result(key), argument);
    private static string EnglishResult(string key) => Results.GetString(key, CultureInfo.InvariantCulture)!;
    private static string Flag(bool value) => Localized ? CliLanguage.Localization[value ? "Diag_Yes" : "Diag_No"] : value.ToString();
    private static string UnknownValue => Localized ? $"<{CliLanguage.Localization["Diag_Unknown"]}>" : "<unknown>";

    // The identifiers also work as inputs to config/runtime get and keys.
    private static string KeyLabel(string original, string key) => Localized ? key : original;
}
