using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using Windows.Media.Control;

namespace AudioPilot.Tests.Cli;

public sealed partial class CliOutputFormatterTests
{
    [Fact]
    public void UnconfirmedRoutingReset_WarnsOnlyInHumanOutputAndKeepsAutomationStable()
    {
        const string diagnostic = "[diag-code:diagnostics-reset-per-app-audio-failed] ";
        string json;
        using (CliLanguage.Use("en"))
        {
            json = CliOutputFormatter.FormatPerAppAudioResetResult(new(false, true), jsonOutput: true);
            Assert.Contains("Failed to reset per-application audio assignments.", json, StringComparison.Ordinal);
        }

        foreach (var language in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            using var scope = CliLanguage.Use(language.Code);
            string warning = CliLanguage.Localization["Message_AppAudioResetUnconfirmed"];
            Assert.Equal(diagnostic + warning, CliOutputFormatter.FormatPerAppAudioResetResult(new(false, true), false));
            Assert.DoesNotContain(warning, CliOutputFormatter.FormatPerAppAudioResetResult(new(false, false), false), StringComparison.Ordinal);
            Assert.Equal(json, CliOutputFormatter.FormatPerAppAudioResetResult(new(false, true), true));
        }
    }

    [Fact]
    public void ResultCatalog_EachRegisteredLanguageShipsAllLabelsWithoutParentFallback()
    {
        var resources = new ResourceManager("AudioPilot.Cli.Results.CliResults", typeof(CliOutputFormatter).Assembly);
        var neutral = resources.GetResourceSet(CultureInfo.InvariantCulture, true, false)!;
        foreach (var language in LocalizationService.Languages.Where(option => option.Code is not ("System" or "en")))
        {
            var localized = resources.GetResourceSet(CultureInfo.GetCultureInfo(language.Code), true, false);
            Assert.NotNull(localized);
            foreach (DictionaryEntry pair in neutral)
            {
                string? text = localized.GetString((string)pair.Key);
                Assert.False(string.IsNullOrWhiteSpace(text), $"{language.Code} · {pair.Key}");
                Assert.Equal(CompositeFormat.Parse((string)pair.Value!).MinimumArgumentCount, CompositeFormat.Parse(text).MinimumArgumentCount);
            }
        }
    }

    [Fact]
    public void LocalizedResults_PreserveNamesCodesAndRedaction()
    {
        const string title = "enabled {0}: title: Current track";
        var player = new MediaOverlaySessionSnapshot(GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            title, "Private artist", "Private album", "private-source", 15);
        var routine = new AudioRoutine { Id = "private-id", Name = "Private name", Enabled = true };
        var readiness = new RoutineReadinessResult(DateTimeOffset.UnixEpoch, true, "available",
            [new("enabled", "ready", "routine-enabled", "The routine is enabled.", "Private target")]);
        foreach (var language in LocalizationService.Languages.Where(option => option.Code is not ("System" or "en")))
        {
            using var scope = CliLanguage.Use(language.Code);
            var labels = CliLanguage.Localization;
            Assert.Equal(labels["Ui_Enabled"], CliOutputFormatter.FormatStartupStatus(true, false));
            string media = CliOutputFormatter.FormatMediaStatus(player, false);
            Assert.Contains(title, media, StringComparison.Ordinal);
            Assert.DoesNotContain("playback status: ", media, StringComparison.Ordinal);
            string safe = CliOutputFormatter.FormatMediaStatus(player, false, true);
            Assert.DoesNotContain(title, safe, StringComparison.Ordinal);
            Assert.DoesNotContain("private", safe, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("media[", safe, StringComparison.Ordinal);
            Assert.Contains("source[", safe, StringComparison.Ordinal);
            string check = CliOutputFormatter.FormatRoutineCheck(routine, readiness, false, true);
            Assert.StartsWith("[diag-code:routine-check-ready]", check, StringComparison.Ordinal);
            Assert.Contains(labels["Routine_Ready"], check, StringComparison.Ordinal);
            Assert.Contains("<redacted>", check, StringComparison.Ordinal);
            Assert.DoesNotContain("Private", check, StringComparison.Ordinal);
            string timeout = CliOutputFormatter.FormatDeviceWaitResult("Private ID", false, "output", 200, 200, false, true);
            Assert.StartsWith("[diag-code:wait-device-timeout]", timeout, StringComparison.Ordinal);
            Assert.Contains("200 ms", timeout, StringComparison.Ordinal);
            Assert.DoesNotContain("Private", timeout, StringComparison.Ordinal);
            Assert.DoesNotContain("Text unavailable.", check + timeout + media, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("output", "output", "Ui_OutputVolume", "RoutinePreview_OutputMute")]
    [InlineData("input", "input", "Ui_InputVolume", "RoutinePreview_InputMute")]
    public void DeviceLabelsUseDesktopTerminologyWithoutChangingCliTargets(string kind, string target, string volumeLabel, string muteLabel)
    {
        foreach (var language in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            using var scope = CliLanguage.Use(language.Code);
            var labels = CliLanguage.Localization;
            Assert.Contains(labels[volumeLabel], CliOutputFormatter.FormatVolumeResult(kind, 45, false, false, "volume-get-success"), StringComparison.Ordinal);
            Assert.Contains(labels[muteLabel], CliOutputFormatter.FormatMuteStatus(target, true, false), StringComparison.Ordinal);
            string direction = CliVolumeOperation.DirectionLabel(kind == "output", jsonOutput: false);
            Assert.NotEqual(direction, CliVolumeOperation.DirectionLabel(kind == "output", jsonOutput: true));
            if (language.Code != "en")
            {
                Assert.Contains(labels[volumeLabel], CliMessages.Localize($"Failed to read {direction} volume."), StringComparison.Ordinal);
                Assert.Contains(labels[muteLabel], CliMessages.Localize($"Failed to set {direction} mute."), StringComparison.Ordinal);
            }
            using var volume = System.Text.Json.JsonDocument.Parse(CliOutputFormatter.FormatVolumeResult(kind, 45, false, true, "volume-get-success"));
            using var mute = System.Text.Json.JsonDocument.Parse(CliOutputFormatter.FormatMuteStatus(target, true, true));
            Assert.Equal(kind, volume.RootElement.GetProperty("data").GetProperty("kind").GetString());
            Assert.Equal(target, mute.RootElement.GetProperty("data").GetProperty("target").GetString());
        }
    }

    [Fact]
    public void LocalizedResults_JsonIsByteIdenticalEvenInsideLocalizedScope()
    {
        var routine = new AudioRoutine
        {
            Name = "App",
            Id = "test",
            OutputVolumePercent = 31.5m,
            OutputVolumeLowerOnly = true,
            OutputMuteAction = RoutineMuteAction.Mute,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(20, 30), Days = [DayOfWeek.Wednesday] }],
        };
        string[] Render() =>
        [
            CliOutputFormatter.FormatRoutineList([routine], true, false),
            CliOutputFormatter.FormatRoutineList([routine], true, true),
            CliOutputFormatter.FormatRoutineRunResult(routine, null, null, true, true),
            CliOutputFormatter.FormatRoutineDetails(routine, true, true),
            CliOutputFormatter.FormatConfigFileValidation("sample.json", [], true, false),
            CliOutputFormatter.FormatDeviceWaitResult("device", false, "output", 300, 300, true, false),
            CliOutputFormatter.FormatSupportedKeyList("config", ["language"], true),
            CliOutputFormatter.FormatMediaSeek(new(false, "media-seek-timeout", "Seeking timed out"), true),
        ];
        var expected = Render();
        foreach (var language in LocalizationService.Languages.Where(option => option.Code is not ("System" or "en")))
        {
            using var scope = CliLanguage.Use(language.Code);
            Assert.Equal(expected, Render());
            Assert.Equal(language.Code, CliLanguage.Code);
            string text = CliOutputFormatter.FormatRoutineList([routine], false);
            Assert.Contains(CliLanguage.Localization.FormatValue(DayOfWeek.Wednesday), text, StringComparison.Ordinal);
        }
        Assert.Equal("enabled", CliOutputFormatter.FormatStartupStatus(true, false));
    }
}
