using System.Text;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineForegroundTitleTests
{
    private const string App = @"C:\Apps\Chat.exe";
    private static RoutineConditions Condition(string pattern, ApplicationTriggerTitleMatchMode mode = ApplicationTriggerTitleMatchMode.Contains) => new()
    {
        ApplicationPath = App,
        ApplicationState = RoutineApplicationState.Foreground,
        ForegroundTitlePattern = pattern,
        ForegroundTitleMatchMode = mode,
    };

    private static RoutineReadOperations Reads(string path, Func<string?> title)
    {
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.SetTryCaptureResult(new(42, path));
        return new(_ => []) { CreateStateReader = () => new(_ => null, _ => [], _ => null, processes, () => 42, title) };
    }

    private static string? Evaluate(RoutineConditions conditions, RoutineReadOperations reads) =>
        RoutineConditionEvaluator.Evaluate(conditions, reads, CancellationToken.None)?.Code;

    [Theory]
    [InlineData(ApplicationTriggerTitleMatchMode.Exact, "CALL 42", true)]
    [InlineData(ApplicationTriggerTitleMatchMode.Exact, "call", false)]
    [InlineData(ApplicationTriggerTitleMatchMode.Contains, "ll 4", true)]
    [InlineData(ApplicationTriggerTitleMatchMode.Wildcard, "ca* 4?", true)]
    [InlineData(ApplicationTriggerTitleMatchMode.Wildcard, "ca.*", false)]
    [InlineData(ApplicationTriggerTitleMatchMode.Regex, @"^call \d+$", true)]
    [InlineData(ApplicationTriggerTitleMatchMode.Regex, @"^call \D+$", false)]
    public void NegationAppliesToTheCombinedMatch(ApplicationTriggerTitleMatchMode mode, string pattern, bool matches)
    {
        var condition = Condition(pattern, mode);
        var reads = Reads(App, () => "Call 42");
        Assert.Equal(matches, Evaluate(condition, reads) == null);
        Assert.Equal(!matches, Evaluate(condition with { ApplicationStateRequired = false }, reads) == null);
    }

    [Fact]
    public void SameConfiguredTextKeepsDistinctWildcardAndRegexSemanticsAcrossDifferentCaptions()
    {
        const string pattern = "Call.*";
        var wildcard = Condition(pattern, ApplicationTriggerTitleMatchMode.Wildcard);
        var regex = Condition(pattern, ApplicationTriggerTitleMatchMode.Regex);
        var title = "Call 42";
        var reader = Reads(App, () => title).CreateStateReader!();
        var reads = new RoutineReadOperations(_ => []) { CreateStateReader = () => reader };
        Assert.Equal("routine-condition-app-foreground", Evaluate(wildcard, reads));
        Assert.Null(Evaluate(regex, reads));
        title = "Call.42";
        Assert.Null(Evaluate(wildcard, reads));
        title = "Notes";
        Assert.Equal("routine-condition-app-foreground", Evaluate(regex, reads));
    }

    [Fact]
    public void DoesNotRequestACaptionForAnUnrelatedAppOrBlankPattern()
    {
        int requests = 0;
        string? Read() { requests++; return null; }
        Assert.Null(Evaluate(Condition(" "), Reads(App, Read)));
        Assert.Null(Evaluate(Condition("Meeting") with { ApplicationStateRequired = false }, Reads(@"C:\Other.exe", Read)));
        Assert.Equal(0, requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownCaptionBlocksBothPolaritiesAndNeverLeaksIntoReadiness(bool required)
    {
        var condition = Condition("PrivateTopic") with { ApplicationStateRequired = required };
        var reads = Reads(App, () => null);
        Assert.Equal("routine-condition-unavailable", Evaluate(condition, reads));
        Assert.Equal("routine-condition-unavailable", Evaluate(condition, Reads(App, () => "")));
        var preview = await new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(new() { Name = "Call", MasterVolumePercent = 50, Conditions = condition }, TestContext.Current.CancellationToken);
        Assert.Contains(preview.Checks, c => c.Area == "required-app" && c.Status == "unknown");
        Assert.DoesNotContain("PrivateTopic", JsonSerializer.Serialize(preview.Checks), StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidPatternsAreRejectedBeforeExecution()
    {
        var invalid = Condition("[", ApplicationTriggerTitleMatchMode.Regex);
        Assert.Equal("routine-condition-invalid", Evaluate(invalid, Reads(App, () => "caption")));
        Assert.NotNull((invalid with { ApplicationState = RoutineApplicationState.Running }).Validate());
        Assert.NotNull(Condition("abc", (ApplicationTriggerTitleMatchMode)99).Validate());
        Assert.NotEqual(Condition("a").ConfigurationKey, Condition("b").ConfigurationKey);
    }

    [Fact]
    public void ConfiguredPatternsStayLocalAndSharedSlotsRequireRemapping()
    {
        var condition = Condition("PersonalTopic", ApplicationTriggerTitleMatchMode.Exact);
        var routine = new AudioRoutine { Name = "Call", MasterVolumePercent = 30, Conditions = condition };
        var json = JsonSerializer.Serialize(condition, SettingsJson.Options);
        Assert.Equal(condition, JsonSerializer.Deserialize<RoutineConditions>(json, SettingsJson.Options));
        foreach (bool asJson in new[] { true, false })
        {
            Assert.DoesNotContain("PersonalTopic", CliOutputFormatter.FormatRoutineDetails(routine, asJson, redactOutput: true), StringComparison.Ordinal);
            Assert.Contains("PersonalTopic", CliOutputFormatter.FormatRoutineDetails(routine, asJson), StringComparison.Ordinal);
        }
        var bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        Assert.DoesNotContain("PersonalTopic", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Single(preset.Slots(), item => item.Kind == PresetSlotKind.WindowTitle);
        var local = preset.Create("Local", item => item.Kind == PresetSlotKind.WindowTitle ? "LocalTopic" : App,
            _ => throw new InvalidOperationException());
        Assert.Equal(condition with { ForegroundTitlePattern = "LocalTopic" }, local.Conditions);
        Assert.Throws<InvalidDataException>(() => preset.Create("Local", item => item.Kind == PresetSlotKind.WindowTitle ? "" : App,
            _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void ExcludingOneWindowAllowsOtherWindowsInTheSameApp()
    {
        var a = Condition("Call", ApplicationTriggerTitleMatchMode.Exact);
        var b = Condition("Notes", ApplicationTriggerTitleMatchMode.Exact);
        Assert.True(AppViewModelRoutineConflictHelper.AreConditionsMutuallyExclusive(a, b));
        Assert.False(AppViewModelRoutineConflictHelper.AreConditionsMutuallyExclusive(a, b with { ApplicationStateRequired = false }));
        Assert.True(AppViewModelRoutineConflictHelper.AreConditionsMutuallyExclusive(a, a with { ApplicationStateRequired = false }));
        Assert.False(AppViewModelRoutineConflictHelper.AreConditionsMutuallyExclusive(Condition(""), a with { ApplicationStateRequired = false }));
    }
}
