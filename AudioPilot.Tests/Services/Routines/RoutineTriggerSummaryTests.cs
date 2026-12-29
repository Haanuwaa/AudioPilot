using System.Globalization;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineTriggerSummaryTests
{
    [Theory]
    [InlineData("en", "en-GB", "midnight to noon", "June", "07:05")]
    [InlineData("en", "en-US", "midnight to noon", "June", "7:05 AM")]
    [InlineData("fr", "en-US", "de 00:00 à 12:00", "juin", "07:05")]
    [InlineData("ja", "ja-JP", "0時から12時まで", "6月", "7時5分")]
    [InlineData("th", "th-TH", "ตั้งแต่ 00:00 ถึง 12:00", "มิถุนายน", "07:05")]
    [InlineData("th", "en-US", "ตั้งแต่ 00:00 ถึง 12:00", "มิถุนายน คริสต์ศักราช", "07:05")]
    public void ScheduleSpeechKeepsDayMonthAndTimeDistinct(string language, string region, string range, string month, string end)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
            var text = new LocalizationService(language);
            var local = new DateTime(2026, 6, 2, 7, 5, 0);
            Assert.Equal(range, text.Speech.FormatTimeRange(new(0, 0), new(12, 0)));
            string name = text.Speech.FormatLocalTimestamp(local);
            Assert.Contains(month, name);
            Assert.Contains(end, name);
            Assert.Contains(region == "th-TH" ? "2569" : "2026", name);
            Assert.DoesNotContain("/", name, StringComparison.Ordinal);
            Assert.Equal($"{local:g}", text.FormatLocalTimestamp(local));
            if (language == "ja")
                Assert.Equal("22時15分から翌日の7時5分まで", text.Speech.FormatTimeRange(new(22, 15), new(7, 5)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void RetryAnnouncementPreservesLocalDateAndDoesNotMutateTheVisibleStatus()
    {
        var text = new LocalizationService("ar");
        var when = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.FromHours(3));
        var failed = new LocalizedText("UpdateCheck_Failed", when);
        var retry = new LocalizedText("UpdateCheck_FailedWithRetry", failed, when.AddHours(12));
        var visible = text.Format(retry);
        Assert.Contains("منتصف الليل", text.Speech.Format(retry));
        Assert.Contains("الظهر", text.Speech.Format(retry));
        Assert.DoesNotContain("الظهر", visible);
        Assert.Equal(visible, text.Format(retry));
        Assert.Same(failed, retry.Arguments[0]);
        Assert.Equal(when.AddHours(12), retry.Arguments[1]);
    }

    [Theory]
    [InlineData("fr", "après le lundi 1 juin 2026")]
    [InlineData("es", "después del lunes, 1 de junio de 2026")]
    public void RetryAnnouncementIntroducesTheDateBeforeTheClock(string language, string phrase)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var text = new LocalizationService(language);
            var retry = new LocalizedText("UpdateCheck_Retry", new DateTimeOffset(2026, 6, 1, 18, 30, 0, TimeSpan.Zero));
            Assert.Contains(phrase, text.Speech.Format(retry), StringComparison.Ordinal);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(0, 0, "منتصف الليل")]
    [InlineData(0, 1, "12:01 صباحًا")]
    [InlineData(11, 59, "11:59 صباحًا")]
    [InlineData(12, 0, "الظهر")]
    [InlineData(12, 1, "12:01 مساءً")]
    [InlineData(23, 59, "11:59 مساءً")]
    public void ArabicScheduleNamesDisambiguatePeriodsWithoutChangingTheClock(int hour, int minute, string spoken)
    {
        var text = new LocalizationService("System", CultureInfo.GetCultureInfo("ar-EG"));
        var at = new TimeOnly(hour, minute);
        string Display(LocalizationService language) => language.FormatScheduleTime(at);
        string visible = Display(text);
        Assert.Equal(spoken, Display(text.Speech));
        Assert.Equal(visible, Display(text));
        text.SetLanguage("en");
        Assert.NotEqual(spoken, Display(text.Speech));
        text.SetLanguage("System");
        Assert.Equal(spoken, Display(text.Speech));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]
    public void ArabicOccurrenceNamesKeepTheSameDayZoneAndStatusAcrossMidnight(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        var region = CultureInfo.GetCultureInfo(culture);
        var text = new LocalizationService("ar");
        var routine = new AudioRoutine
        {
            Enabled = true,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new(22, 15), EndTime = new(7, 5), TimeZoneId = "UTC" }],
        };
        var day = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            CultureInfo.CurrentCulture = region;
            Check(day, day, new(22, 15), "10:15 مساءً");
            Check(day.AddHours(11), day.AddDays(1), new(7, 5), "7:05 صباحًا");
        }
        finally { CultureInfo.CurrentCulture = previous; }

        void Check(DateTime now, DateTime expected, TimeOnly time, string spoken)
        {
            var render = RoutineScheduleCalculator.PreviewPresentation(routine, now, automaticPaused: true);
            string display = render(text);
            string clock = LocalizationService.FormatRegionalScheduleTime(time);
            Assert.Contains($"{expected:d} {clock}\u200F [UTC]", display);
            string date = culture switch
            {
                "en-US" => $"{expected.Day} يونيو 2026",
                "ar-SA" => expected.ToString("d MMMM yyyy g", region),
                _ => expected.ToString("d MMMM 'พุทธศักราช' yyyy", region),
            };
            Assert.Equal(display.Replace($"{expected:d} {clock}", $"{date}، {spoken}", StringComparison.Ordinal), render(text.Speech));
        }
    }

    [Fact]
    public void ArabicZoneHelpKeepsBothParenthesesWithTheUtcOffset()
    {
        var text = new LocalizationService("ar");
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(3), "(UTC+03:00) بغداد", "Test");
        Assert.StartsWith("\u200E(UTC+03:00)\u200E بغداد\u200F", TimeZoneDisplayFormatter.FormatDetails(zone, text));
        Assert.Equal("التوقيت العالمي", text.FormatTimeZoneName("التوقيت العالمي"));
        Assert.StartsWith(zone.DisplayName, TimeZoneDisplayFormatter.FormatDetails(zone, LocalizationService.English));
    }

    [Theory]
    [InlineData("h:mm tt", "AM", "PM", "10:15 PM", "7:05 AM")]
    [InlineData("h:mm tt", "ص", "م", "10:15 م", "7:05 ص")]
    [InlineData("tt h:mm", "오전", "오후", "오후 10:15", "오전 7:05")]
    [InlineData("HH:mm", "", "", "22:15", "07:05")]
    [InlineData("h:mm 'local time'", "AM", "PM", "22:15", "07:05")]
    [InlineData("h:mm t", "오전", "오후", "22:15", "07:05")]
    [InlineData("h:mm tt", "am", "AM", "22:15", "07:05")]
    public void ArabicClockBoundariesPreserveRegionalTimesAndScheduleOrder(
        string pattern, string am, string pm, string start, string end)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var region = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            region.DateTimeFormat.ShortTimePattern = pattern;
            region.DateTimeFormat.AMDesignator = am;
            region.DateTimeFormat.PMDesignator = pm;
            CultureInfo.CurrentCulture = region;
            var text = new LocalizationService("System", CultureInfo.GetCultureInfo("ar-EG"));
            var schedule = new RoutineTrigger
            {
                Kind = RoutineTriggerKind.Scheduled,
                Time = new(22, 15),
                EndTime = new(7, 5),
                TimeZoneId = "UTC",
            };
            var window = Assert.IsType<RoutineTimeWindow>(schedule.ScheduleWindow);
            string range = $"{text["Routine_EveryDay"]}: من \u200E{start}\u200F إلى \u200E{end}\u200F{text["Routine_NextDay"]}";
            Assert.Equal(range, window.FormatSummary(text, includeTimeZone: false));
            Assert.Equal(range + " [UTC]", schedule.FormatSummary(text));
            Assert.Equal($"{text["Routine_EveryDay"]}: {text["Routine_AllDay"]} [UTC]", (window with { AllDay = true }).FormatSummary(text));
            Assert.DoesNotContain(text["Routine_NextDay"], (window with { Start = window.End, End = window.Start }).FormatSummary(text));
            Assert.Contains($"\u200E{start}\u200F [UTC]", (schedule with { EndTime = null }).FormatSummary(text));
            Assert.Contains($"\u200E{schedule.Time:t}\u200F", text.FormatKey("UpdateCheck_LastChecked", schedule.Time, "OK"));

            var routine = new AudioRoutine { Enabled = true, Triggers = [schedule] };
            var day = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            string next = RoutineScheduleCalculator.BuildPreview(routine, day, automaticPaused: false);
            string active = RoutineScheduleCalculator.BuildPreview(routine, day.AddHours(11), automaticPaused: true);
            Assert.Contains($"\u200E{day:d} {start}\u200F [UTC]", AppMessages.Translate(next, text));
            Assert.Contains($"\u200E{day.AddDays(1):d} {end}\u200F [UTC]", AppMessages.Translate(active, text));

            text.SetLanguage("en");
            Assert.Equal($"Every day: {start}–{end} next day [UTC]", schedule.FormatSummary(text));
            Assert.Equal(schedule.Summary, schedule.FormatSummary(text));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void ScheduleSummaryPreservesRegionalTimeDetailsAndSharedDays(string language)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
            var localization = new LocalizationService(language);
            var trigger = new RoutineTrigger
            {
                Kind = RoutineTriggerKind.Scheduled,
                Time = new(17, 15),
                TimeZoneId = "UTC",
                Days = [DayOfWeek.Friday, DayOfWeek.Monday],
                NotifyBeforeRun = true,
            };
            HashSet<DayOfWeek> sharedDays = trigger.Days;
            string compact = localization.FormatKey("Routine_ScheduledAt", "17:15",
                $" {localization.FormatValue(DayOfWeek.Monday)}, {localization.FormatValue(DayOfWeek.Friday)}");
            string details = compact + " [UTC]" + localization["Routine_Reminder"];
            Assert.Equal(details, trigger.FormatSummary(localization));
            var routine = new AudioRoutine { Triggers = [trigger] };
            Assert.Equal(compact, routine.TriggerPresentation(localization));
            Assert.Equal(details, routine.TriggerDetailsPresentation(localization));
            routine.Triggers.Insert(0, new() { Kind = RoutineTriggerKind.AudioPilotStartup });
            Assert.Equal(localization["Routine_AudioPilotStartup"] + " | " + localization.FormatKey("Routine_Or", details), routine.TriggerPresentation(localization));
            Assert.Same(sharedDays, trigger.Days);
            Assert.True(sharedDays.SetEquals([DayOfWeek.Friday, DayOfWeek.Monday]));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void FocusSummaryPreservesRoutineOptionsAndManualActionsAcrossLiveLanguageChanges()
    {
        var trigger = new RoutineTrigger
        {
            AppPath = @"C:\Synthetic\Player.exe",
            ApplicationMode = ApplicationTriggerMode.ProcessFocus,
            TitlePattern = "Project *",
            TitleMatchMode = ApplicationTriggerTitleMatchMode.Wildcard,
        };
        var routine = new AudioRoutine
        {
            Triggers = [trigger, new() { Kind = RoutineTriggerKind.SystemResume }],
            OutputDeviceId = "synthetic-output",
            RouteToApplication = true,
            RestorePreviousAudioOnDeactivate = true,
            Hotkey = "Ctrl+Alt+R",
            HotkeyCycleGroup = "Desk",
            ShowInTrayMenu = true,
        };
        var localization = new LocalizationService("en");
        foreach (string language in new[] { "en", "es" })
        {
            localization.SetLanguage(language);
            string focus = localization.FormatKey("Routine_AppTrigger", localization["Routine_Focus"], "Player") + " | "
                + localization.FormatKey("Routine_Title", localization["Routine_Wildcard"], "Project *");
            Assert.Equal(focus, trigger.FormatSummary(localization));
            Assert.Equal(string.Join(" | ", focus, localization["Routine_ApplicationAudioOnly"],
                localization.FormatKey("Routine_Or", localization["Routine_SystemResume"]),
                localization.FormatKey("Routine_CycleGroup", "Desk", "Ctrl+Alt+R"), localization["Routine_RestoreOnExit"], localization["Routine_TrayMenu"]),
                routine.TriggerPresentation(localization));
        }
        Assert.Same(trigger, routine.Triggers[0]);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void EmptyPreviewsKeepTheirDistinctFallbacksAndNetworkIdentity(string language)
    {
        var localization = new LocalizationService(language);
        var empty = new RoutineTrigger();
        Assert.Equal(localization["Routine_PickApp"], empty.FormatSummary(localization));
        Assert.Equal(localization["Routine_RunManually"], new AudioRoutine { Triggers = [empty] }.TriggerPresentation(localization));
        Assert.Equal(localization["Routine_ManualOnly"], (empty with { Kind = RoutineTriggerKind.Hotkey }).FormatSummary(localization));
        var network = new RoutineTrigger { Kind = RoutineTriggerKind.Network, NetworkDirection = NetworkTriggerDirection.Disconnect };
        Assert.Equal(localization["Routine_NetworkAllNetworksDisconnected"], network.FormatSummary(localization));
        Assert.Equal(localization["Routine_RunManually"], (network with { NetworkDirection = NetworkTriggerDirection.Connect }).FormatSummary(localization));
        Assert.Contains("Office", (network with { NetworkName = "Office" }).FormatSummary(localization), StringComparison.Ordinal);
        Assert.Contains("office", (network with { NetworkName = "office" }).FormatSummary(localization), StringComparison.Ordinal);
    }
}
