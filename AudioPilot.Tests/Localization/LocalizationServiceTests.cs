using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Localization;

public sealed partial class LocalizationServiceTests
{
    [GeneratedRegex(@"[A-Za-z0-9]+(?:\+[A-Za-z0-9]+)+")]
    private static partial Regex ShortcutExample();

    [Fact]
    public void RoutineShortcutExampleParsesInEveryLanguage()
    {
        foreach (LanguageOption option in LocalizationService.Languages)
        {
            var language = new LocalizationService(option.Code);
            var example = Assert.Single(ShortcutExample().Matches(language["Validation_RoutineShortcutGuidance"]));
            Assert.True(HotkeySyntax.TryNormalize(example.Value, out _), $"{option.Code}: {example.Value}");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt-BR")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("zh-Hans")]
    [InlineData("ru")]
    [InlineData("ja")]
    [InlineData("ar")]
    [InlineData("it")]
    [InlineData("ko")]
    [InlineData("tr")]
    [InlineData("pl")]
    [InlineData("zh-Hant")]
    [InlineData("th")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("uk")]
    public void RevisedUiWordingProjectsDiagnosticTemplatesAndPreservesTheirArguments(string language)
    {
        var localization = new LocalizationService(language);
        (string Key, string Source, string Argument)[] cases =
        [
            ("Message_ReservedByWindows0ChooseADifferent", "Reserved by Windows ({0}). Choose a different hotkey.", "Win+L"),
            ("Message_ConflictingActions0ChooseADifferentHotkey", "Conflicting actions: {0}. Choose a different hotkey.", "My hotkey app"),
            ("Message_And0MoreHotkeyChanges", "…and {0} more hotkey changes.", "3"),
            ("Message_Click0ToSave", "Click {0} to save.", "Apply settings"),
            ("Message_FixTheIssueThenClick0", "Fix the issue, then click {0}.", "Apply settings"),
        ];
        foreach (var (key, source, argument) in cases)
        {
            string projectedArgument = key is "Message_Click0ToSave" or "Message_FixTheIssueThenClick0"
                ? localization["Common_Apply"] : argument;
            string expected = localization.FormatKey(key, projectedArgument);
            Assert.Equal(expected, AppMessages.Translate(string.Format(CultureInfo.InvariantCulture, source, argument), localization));
            Assert.Equal(expected, AppMessages.Translate(LocalizationService.English.FormatKey(key, argument), localization));
        }
        const string raw = "Windows error: My hotkey app could not click Apply settings (0x80070005).";
        Assert.Equal(raw, AppMessages.Translate(raw, localization));
        Assert.Equal(localization["Message_PerApplicationAudioAssignmentsWereResetRunning"], AppMessages.Translate(
            "Per-application audio assignments were reset. Running applications may need to restart audio playback before they follow the default devices again.", localization));
    }

    [Theory]
    [InlineData("en", "Output volume", "Input volume")]
    [InlineData("es", "Volumen de salida", "Volumen de entrada")]
    public void EndpointVolumePresentationProjectsStableLabelsWithoutChangingSessionIdentity(string language, string output, string input)
    {
        var localization = new LocalizationService(language);
        var endpoint = new AudioSessionItem("Output Volume", 70, true, false);
        var application = new AudioSessionItem("Output Volume", 70, false, false, processId: 123);
        Assert.Equal(output, localization.FormatValue(endpoint.DisplayLabel));
        Assert.Equal("Output Volume", endpoint.DisplayName);
        Assert.Equal("Output Volume", localization.FormatValue(application.DisplayLabel));
        Assert.Equal(localization["Ui_OutputVolumeUpHotkey"], AppMessages.Translate("Output volume up hotkey", localization));
        Assert.Equal(localization.FormatKey("Message_UnsavedChangesList", localization["Message_OutputVolumeStep"]),
            AppMessages.Translate("Unsaved: Output volume step.", localization));
        Assert.Equal(localization.FormatKey("Message_OutputVolume0", "70"), AppMessages.Translate("Output volume 70%", localization));
        Assert.True(AppMessages.CanTranslateOverlayHeading("Output volume 70%"));
        var inputEndpoint = new AudioSessionItem("Input Volume", 60, false, true,
            endpointName: "Virtual input", endpointRole: NAudio.CoreAudioApi.Role.Communications);
        Assert.Equal(input, localization.FormatValue(inputEndpoint.DisplayLabel));
        Assert.Equal("Input Volume", inputEndpoint.DisplayName);
        string help = localization.FormatValue(inputEndpoint.EndpointDescription);
        Assert.Contains(localization["Ui_InputVolumeHelp"], help, StringComparison.Ordinal);
        Assert.Contains("Virtual input", help, StringComparison.Ordinal);
        Assert.Contains(localization["Ui_Communications"], help, StringComparison.Ordinal);
        Assert.Equal(localization["Ui_InputVolumeUpHotkey"], AppMessages.Translate("Input volume up hotkey", localization));
        Assert.Equal(localization.FormatKey("Message_InputVolume0", "60"), AppMessages.Translate("Input volume 60%", localization));
        Assert.True(AppMessages.CanTranslateOverlayHeading("Input volume 60%"));
    }

    [Fact]
    public void SimultaneousActionsHaveDistinctAccessKeysInEveryLanguage()
    {
        foreach (LanguageOption option in LocalizationService.Languages)
        {
            if (option.Code == "System") continue;
            var text = new LocalizationService(option.Code);
            Check("Dialog_Copy", "Dialog_OK");
            Check("Dialog_Copy", "Ui_SelectAll", "Dialog_Import", "Dialog_Cancel");
            Check("Ui_Undo", "Ui_Redo", "Ui_CuT", "Ui_Copy", "Ui_Paste", "Ui_Delete", "Ui_SelectAll");
            Check("Ui_BrowseText", "Ui_VerifyPackage", "Dialog_Cancel", "Update_CloseButton");
            Check("Ui_PauseText", "Dialog_Cancel", "Update_PauseAndClose");
            foreach (string action in new[] { "Update_CheckForUpdates", "Ui_UpdateAndRestart", "Ui_RetryRecovery", "Update_Resume", "Update_ResumeAndRestart", "Update_RetryCheck", "Update_RetryDownload", "Update_RetryUpdate" })
                Check(action, "Dialog_Cancel", "Update_CloseButton");

            foreach (string add in new[] { "Manage_AddDevices", "Manage_AddSelected" })
                Check("Ui_View", "Ui_Sort", add, "Ui_Remove", "Ui_Move", "Manage_Test", "Manage_SetDefault",
                    "Ui_SetVolumeAndBalance", "Manage_WindowsDeviceSettings", "Manage_SaveSettings", "Ui_CloseText");
            foreach (string toggle in new[] { "Ui_Enable", "Manage_Disable" })
                Check("Ui_View", "Ui_Sort", "Ui_Add", "Ui_Remove", "Ui_Move", "Ui_Edit", toggle, "Ui_CheckRoutine",
                    "Ui_RunNow", "Preset_Export", "Manage_SaveRoutines", "Ui_CloseText");

            void Check(params string[] keys)
            {
                var assigned = new HashSet<char>();
                foreach (string key in keys)
                {
                    string label = text[key];
                    int marker = label.IndexOf('_');
                    if (marker < 0) continue;
                    Assert.True(marker + 1 < label.Length && assigned.Add(char.ToUpperInvariant(label[marker + 1])),
                        $"{option.Code}: conflicting or incomplete access key for {key} in {string.Join(", ", keys)}");
                }
            }
        }
    }

    private static readonly string[] LocalizedProjects = ["AudioPilot", "AudioPilot.Core", "AudioPilot.Ui.Shared", "AudioPilot.Updater"];

    [Fact]
    public void BundledCatalogsHaveMatchingKeysAndFormatArguments_AndResolveThroughThePublishedResources()
    {
        string root = Path.Combine(TestRepository.Root, "AudioPilot.Core", "Localization");
        var english = Read(Path.Combine(root, "Strings.resx"));
        Assert.Equal(english.Count, english.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var en = new LocalizationService("en");
        foreach (LanguageOption option in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            var translated = Read(Path.Combine(root, option.Code == "en" ? "Strings.resx" : $"Strings.{option.Code}.resx"));
            Assert.Equal(english.Keys.Order(), translated.Keys.Order());
            var localization = new LocalizationService(option.Code);
            foreach (string key in english.Keys)
            {
                Assert.Equal(english[key], en[key]);
                Assert.Equal(translated[key], localization[key]);
                if (key.StartsWith("Language_", StringComparison.Ordinal) && key != "Language_System")
                    Assert.Equal(english[key], translated[key]);
                Assert.Equal(CompositeFormat.Parse(english[key]).MinimumArgumentCount, CompositeFormat.Parse(translated[key]).MinimumArgumentCount);
                object[] arguments = [.. Enumerable.Range(0, CompositeFormat.Parse(english[key]).MinimumArgumentCount).Select(index => (object)$"⟦argument-{index}⟧")];
                string original = string.Format(CultureInfo.InvariantCulture, english[key], arguments);
                string formatted = string.Format(CultureInfo.InvariantCulture, translated[key], arguments);
                foreach (string argument in arguments.Cast<string>().Where(argument => original.Contains(argument, StringComparison.Ordinal)))
                    Assert.Contains(argument, formatted, StringComparison.Ordinal);
                if (key != "Common_Empty") Assert.False(string.IsNullOrWhiteSpace(translated[key]), key);
            }
        }
        static Dictionary<string, string> Read(string path) => XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(element => (string)element.Attribute("name")!, element => (string)element.Element("value")!);
    }

    [Theory]
    [InlineData("es-BO", "es", "Salida")]
    [InlineData("en-GB", "en", "Output")]
    [InlineData("nl-NL", "en", "Output")]
    [InlineData("it-IT", "it", "Uscita")]
    [InlineData("it-CH", "it", "Uscita")]
    [InlineData("ko-KR", "ko", "출력")]
    [InlineData("tr-TR", "tr", "Çıkış")]
    [InlineData("tr-CY", "tr", "Çıkış")]
    [InlineData("ar-SA", "ar", "الإخراج")]
    [InlineData("ar-EG", "ar", "الإخراج")]
    [InlineData("fr-FR", "fr", "Sortie")]
    [InlineData("de-AT", "de", "Ausgabe")]
    [InlineData("pt-BR", "pt-BR", "Saída")]
    [InlineData("zh-CN", "zh-Hans", "输出")]
    [InlineData("zh-SG", "zh-Hans", "输出")]
    [InlineData("zh-TW", "zh-Hant", "輸出")]
    [InlineData("zh-HK", "zh-Hant", "輸出")]
    [InlineData("zh-MO", "zh-Hant", "輸出")]
    [InlineData("zh-Hant-HK", "zh-Hant", "輸出")]
    [InlineData("pl-PL", "pl", "Wyjście")]
    [InlineData("th-TH", "th", "เอาต์พุต")]
    [InlineData("hi-IN", "hi", "आउटपुट")]
    [InlineData("id-ID", "id", "Output")]
    [InlineData("uk-UA", "uk", "Виведення")]
    [InlineData("ja-JP", "ja", "出力")]
    [InlineData("ru-RU", "ru", "Вывод")]
    [InlineData("ru-KZ", "ru", "Вывод")]
    public void SystemLanguageUsesTheSupportedParent_AndSwitchingPreservesRegionalCulture(string system, string expected, string output)
    {
        CultureInfo regional = CultureInfo.CurrentCulture;
        CultureInfo ui = CultureInfo.CurrentUICulture;
        var localization = new LocalizationService(systemCulture: CultureInfo.GetCultureInfo(system));
        Assert.Equal("System", localization.Language);
        Assert.Equal("System", LocalizationService.NormalizeLanguage(" system "));
        Assert.Equal(expected, localization.EffectiveLanguage);
        Assert.Equal(output, localization["Common_Output"]);
        localization.SetLanguage("es");
        Assert.Equal("Auriculares · Disponible", localization.Format(new("Picker_Help", new LocalizedText("DeviceType_Headphones"), new LocalizedText("Picker_Available"))));
        Assert.Same(regional, CultureInfo.CurrentCulture);
        Assert.Same(ui, CultureInfo.CurrentUICulture);
        int revision = localization.Revision;
        localization.SetLanguage(" ES ");
        Assert.Equal(revision, localization.Revision);
    }

    [Fact]
    public void LiteralResourceReferencesMatchCatalogKeysIncludingCase()
    {
        string root = TestRepository.Root;
        var keys = XDocument.Load(Path.Combine(root, "AudioPilot.Core", "Localization", "Strings.resx"))
            .Root!.Elements("data").Select(element => (string)element.Attribute("name")!).ToHashSet(StringComparer.Ordinal);
        var prefixes = keys.Select(key => key.Split('_')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = LocalizedProjects.SelectMany(project =>
            Directory.EnumerateFiles(Path.Combine(root, project), "*", SearchOption.AllDirectories));
        foreach (string path in files)
        {
            if (Path.GetExtension(path) is not (".cs" or ".xaml") ||
                path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)) continue;

            bool xaml = path.EndsWith(".xaml", StringComparison.Ordinal);
            var pattern = xaml ? XamlKeyRegex() : LiteralKeyRegex();
            foreach (Match reference in pattern.Matches(File.ReadAllText(path)))
            {
                if (!xaml && !prefixes.Contains(reference.Groups[2].Value)) continue;
                Assert.True(keys.Contains(reference.Groups[1].Value), $"Unknown resource in {path}: {reference.Value}");
            }
        }
    }

    [GeneratedRegex(@"(?:\{loc:Loc\s+|\bFormat=)(\w+)[},]")]
    private static partial Regex XamlKeyRegex();

    // Only complete literals with a known catalog prefix. Interpolated and composed keys need runtime tests.
    [GeneratedRegex("\"(([A-Za-z][A-Za-z0-9]*)_\\w*[a-zA-Z0-9])\"")]
    private static partial Regex LiteralKeyRegex();

    [GeneratedRegex("^\\s*\"((?:\\\\.|[^\"\\\\])*)\"\\s*=>\\s*\"([A-Za-z0-9_]+)\",\\s*$", RegexOptions.Multiline)]
    private static partial Regex CatalogEntryRegex();

    [Fact]
    public void AppMessagesCatalogEntries_AllResolveToPublishedResourcesAndTranslate()
    {
        string catalogPath = Path.Combine(TestRepository.Root, "AudioPilot.Core", "Localization", "AppMessages.Catalog.cs");
        string catalogSource = File.ReadAllText(catalogPath);
        MatchCollection matches = CatalogEntryRegex().Matches(catalogSource);
        Assert.True(matches.Count >= 300, $"Expected at least 300 catalog entries, found {matches.Count}.");

        var en = new LocalizationService("en");
        var es = new LocalizationService("es");

        foreach (Match match in matches)
        {
            string source = Regex.Unescape(match.Groups[1].Value);
            string resourceKey = match.Groups[2].Value;
            Assert.Equal(en[resourceKey], AppMessages.Translate(source, en));
            Assert.Equal(es[resourceKey], AppMessages.Translate(source, es));
            Assert.True(AppMessages.CanTranslateOverlayHeading(source), $"Expected overlay heading support for '{source}'.");
        }

        Assert.Equal(string.Empty, AppMessages.Translate(string.Empty, es));
        Assert.Equal($"- {es["Message_Theme"]}\r\n• {es["Message_LogRedaction"]}\n  {AppMessages.Translate("Imported: Output", es)}",
            AppMessages.Translate("- Theme\r\n• Log redaction\n  Imported: Output", es));
        string unsaved = AppMessages.Translate("Unsaved: Theme, Language, and 2 more.", es);
        Assert.Contains(es["Message_Theme"], unsaved, StringComparison.Ordinal);
        Assert.Contains(es["Settings_ChangeName"], unsaved, StringComparison.Ordinal);
        Assert.Contains("2", unsaved, StringComparison.Ordinal);
        string disabledSchedule = AppMessages.Translate("Routine disabled. Next scheduled trigger: Mon 09:00", es);
        Assert.Contains(es["Message_RoutineDisabled"], disabledSchedule, StringComparison.Ordinal);
        string pausedSchedule = AppMessages.Translate("Automatic routines paused. Next scheduled trigger: Tue 10:00", es);
        Assert.Contains(es["Message_AutomaticRoutinesPaused"], pausedSchedule, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Routine disabled.", "Message_RoutineDisabled")]
    [InlineData("Automatic routines paused.", "Message_AutomaticRoutinesPaused")]
    public void ScheduleStatusAndRangeEndAreTranslatedTogether(string prefix, string key)
    {
        foreach (var language in LocalizationService.Languages)
        {
            if (language.Code == "System") continue;
            var text = new LocalizationService(language.Code);
            string expected = text.FormatKey("Message_SchedulePrefix", text[key], text.FormatKey("Message_CurrentScheduleEnds", "09:00", "UTC"));
            Assert.Equal(expected, AppMessages.Translate($"{prefix} Current schedule ends at 09:00 [UTC]. Requirements still apply.", text));
        }
    }

    [Theory]
    [InlineData("en", "es-BO")]
    [InlineData("es", "en-US")]
    [InlineData("pl", "th-TH")]
    [InlineData("zh-Hant", "pl-PL")]
    [InlineData("th", "zh-TW")]
    [InlineData("hi", "id-ID")]
    [InlineData("id", "uk-UA")]
    [InlineData("uk", "hi-IN")]
    public void FormattingPreservesRegionalValuesAndCallerArguments(string language, string region)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
            var localization = new LocalizationService(language);
            object?[] values = [1234.5, new DateTime(2026, 11, 14, 17, 15, 0)];
            object?[] original = [.. values];
            string expected = string.Format(CultureInfo.CurrentCulture, localization["Picker_Help"], values);
            Assert.Equal(expected, localization.FormatKey("Picker_Help", values));
            Assert.Equal(expected, localization.Format(new("Picker_Help", values)));
            Assert.Equal(original, values);
            Assert.Equal(localization["Common_Output"], localization.FormatKey("Common_Output"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void NestedMessagesRemainReusableAcrossLanguageChangesAndCovariantArgumentArrays()
    {
        var localization = new LocalizationService("en");
        var nested = new LocalizedText("Picker_Help", new LocalizedText("DeviceType_Headphones"), new LocalizedText("Picker_Available"));
        LocalizedText[] arguments = [nested, new("Common_Output")];
        var message = new LocalizedText("Picker_Help", arguments);
        foreach (string language in new[] { "en", "es", "en" })
        {
            localization.SetLanguage(language);
            string expected = string.Format(CultureInfo.CurrentCulture, localization["Picker_Help"],
                string.Format(CultureInfo.CurrentCulture, localization["Picker_Help"], localization["DeviceType_Headphones"], localization["Picker_Available"]),
                localization["Common_Output"]);
            Assert.Equal(expected, localization.Format(message));
            Assert.Equal(expected, localization.FormatKey("Picker_Help", arguments));
            Assert.Same(nested, arguments[0]);
            Assert.IsType<LocalizedText>(nested.Arguments[0]);
        }
    }

    [Fact]
    public void SpanishCatalog_TranslatesRoutineWarningsDialogsOverlaysAndListStatus()
    {
        var es = new LocalizationService("es");

        Assert.Equal("Información", AudioPilot.Services.UI.DialogText.LocalizeLabel("Information", es));
        Assert.Equal("Operación completada", AudioPilot.Services.UI.DialogText.LocalizeLabel("Success", es));
        Assert.NotEqual("_Reload external settings", AudioPilot.Services.UI.DialogText.LocalizeLabel("_Reload external settings", es));
        Assert.NotEqual("_Reload saved settings", AudioPilot.Services.UI.DialogText.LocalizeLabel("_Reload saved settings", es));
        Assert.NotEqual("_Keep my edits", AudioPilot.Services.UI.DialogText.LocalizeLabel("_Keep my edits", es));
        Assert.NotEqual("_Save anyway", AudioPilot.Services.UI.DialogText.LocalizeLabel("_Save anyway", es));
        Assert.NotEqual("_Go back", AudioPilot.Services.UI.DialogText.LocalizeLabel("_Go back", es));

        Assert.Equal("Overlay_OutputDeviceUnavailable", OverlayLabels.FindKey("Output device unavailable"));
        Assert.Equal("Overlay_InputDeviceUnavailable", OverlayLabels.FindKey("Input device unavailable"));

        foreach (string overlayText in new[]
        {
            "Connected output device",
            "Connected output devices",
            "Disconnected output device",
            "Disconnected output devices",
            "Connected input device",
            "Connected input devices",
            "Disconnected input device",
            "Disconnected input devices",
            "Failed to apply output and input volume levels.",
            "Failed to apply the output volume level.",
            "Failed to apply the input volume level.",
        })
        {
            string? key = OverlayLabels.FindKey(overlayText);
            Assert.NotNull(key);
            Assert.NotEqual(overlayText, es[key!]);
        }

        const string routineWarning = "Routine hotkey is unavailable on this system right now. Windows or another app may already be using it.";
        Assert.NotEqual(routineWarning, AppMessages.Translate(routineWarning, es));

        const string degradedWarning = "Routine hotkey registered with degraded delivery. AudioPilot had to fall back to hook-only capture for it.";
        Assert.NotEqual(degradedWarning, AppMessages.Translate(degradedWarning, es));

        const string startupDisable = "Startup was disabled in settings, but AudioPilot could not check or remove its scheduled task.";
        Assert.NotEqual(startupDisable, AppMessages.Translate(startupDisable, es));

        string itemStatus = AppMessages.Translate("Enabled, Succeeded", es);
        Assert.StartsWith(es["Routine_Enabled"] + ", ", itemStatus, StringComparison.Ordinal);
        Assert.Contains(es["Diag_Succeeded"], itemStatus, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ru")]
    [InlineData("ja")]
    [InlineData("ar")]
    [InlineData("it")]
    [InlineData("ko")]
    [InlineData("tr")]
    [InlineData("pl")]
    [InlineData("zh-Hant")]
    [InlineData("th")]
    [InlineData("hi")]
    [InlineData("id")]
    [InlineData("uk")]
    [InlineData("es")]
    public void ConflictIdentifiesInputMonitoringInsteadOfTheGenericShortcutLabel(string language)
    {
        var localization = new LocalizationService(language);
        string conflict = AppMessages.Translate("Conflicting actions: Listen to input, Output switch. Choose a different hotkey.", localization);
        Assert.Contains(localization["Ui_ListenHotkeyText"], conflict, StringComparison.Ordinal);
    }

    [Fact]
    public void SpanishCatalog_TranslatesDiagnosticsOutcomesBuildInfoAndConflictingHotkeyLabels()
    {
        var spanish = new LocalizationService("es");

        Assert.Equal("Ya lo usa otra aplicación", AppMessages.Translate("ExternalConflict", spanish));
        Assert.Equal("Basado en eventos", AppMessages.Translate("event-driven", spanish));
        Assert.Equal("Sondeo", AppMessages.Translate("polling", spanish));
        Assert.Equal("Incluye .NET", AppMessages.Translate("Self-contained", spanish));
        Assert.Equal("Dependiente de .NET", AppMessages.Translate("Framework-dependent", spanish));

        string conflictLine = AppMessages.Translate("Conflicting actions: Mute microphone, Output switch. Choose a different hotkey.", spanish);
        Assert.DoesNotContain("Mute input", conflictLine, StringComparison.Ordinal);
        Assert.DoesNotContain("Output switch", conflictLine, StringComparison.Ordinal);
    }
}
