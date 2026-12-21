using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineForegroundTitleEditorTests
{
    private static AudioRoutine Example() => new()
    {
        Name = "Conference",
        MasterVolumePercent = 35,
        Conditions = new()
        {
            ApplicationPath = @"C:\Apps\Chat.exe",
            ApplicationState = RoutineApplicationState.Foreground,
            ForegroundTitlePattern = "Team Meeting",
            ForegroundTitleMatchMode = ApplicationTriggerTitleMatchMode.Exact,
        },
    };

    [Fact]
    public void TriggerPreviewKeepsWindowTitleIntactAndIdentifiesAlternatives()
    {
        var source = Example();
        source.Triggers =
        [
            new() { Kind = RoutineTriggerKind.Application, AppPath = source.Conditions.ApplicationPath,
                ApplicationMode = ApplicationTriggerMode.ProcessFocus, TitlePattern = "Team | OR Office | Chat" },
            new() { Kind = RoutineTriggerKind.SystemResume },
        ];
        using var editor = new RoutineEditorViewModel([], [], source, preloadNetworks: false);
        foreach (var language in LocalizationService.Languages.Where(static l => l.Code != "System"))
        {
            var localization = new LocalizationService(language.Code);
            var preview = editor.PreviewWhenPresentation(localization);
            Assert.Equal(2, preview.Split(Environment.NewLine).Length);
            Assert.Contains("Team | OR Office | Chat", preview, StringComparison.Ordinal);
            Assert.Contains(localization.FormatKey("Routine_Or", localization["Routine_SystemResume"]), preview, StringComparison.Ordinal);
        }
        Assert.Contains("Team | OR Office | Chat", editor.EditorSummary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ApplicationTriggerTitleMatchMode.Exact)]
    [InlineData(ApplicationTriggerTitleMatchMode.Contains)]
    [InlineData(ApplicationTriggerTitleMatchMode.Wildcard)]
    [InlineData(ApplicationTriggerTitleMatchMode.Regex)]
    public void ForegroundDraftIsIndependentFromTheFocusTriggerAndSurvivesReset(ApplicationTriggerTitleMatchMode mode)
    {
        var source = Example();
        source.Triggers = [new()
        {
            Kind = RoutineTriggerKind.Application,
            AppPath = source.Conditions.ApplicationPath,
            ApplicationMode = ApplicationTriggerMode.ProcessFocus,
            TitlePattern = "Other window",
        }];
        using var editor = new RoutineEditorViewModel([], [], source, preloadNetworks: false);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal(1, editor.ConfiguredConditionsCount);
        Assert.True(editor.ShowForegroundTitle);
        Assert.Equal(source.Conditions, editor.BuildRoutine().Conditions);
        editor.RequiredApplicationStateIndex = 7;
        editor.ForegroundTitlePattern = "  Project  ";
        editor.ForegroundTitleMatchIndex = (int)mode;
        Assert.True(editor.HasUnsavedChanges);
        Assert.Null(editor.Validate());
        var result = editor.BuildRoutine();
        Assert.Equal("Other window", Assert.Single(result.Triggers).TitlePattern);
        Assert.Equal("Project", result.Conditions.ForegroundTitlePattern);
        Assert.Equal(mode, result.Conditions.ForegroundTitleMatchMode);
        Assert.False(result.Conditions.ApplicationStateRequired);

        editor.RequiredApplicationStateIndex = 2;
        Assert.False(editor.ShowForegroundTitle);
        Assert.Empty(editor.BuildRoutine().Conditions.ForegroundTitlePattern);
        Assert.Equal(ApplicationTriggerTitleMatchMode.Contains, editor.BuildRoutine().Conditions.ForegroundTitleMatchMode);
        editor.RequiredApplicationStateIndex = 6;
        Assert.Equal("Project", editor.BuildRoutine().Conditions.ForegroundTitlePattern);
        editor.ResetToInitialState();
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal(source.Conditions, editor.BuildRoutine().Conditions);
    }

    [Fact]
    public void ATitleContainingASeparatorIsStillOnePreviewRequirement()
    {
        using var editor = new RoutineEditorViewModel([], [], Example(), preloadNetworks: false);
        editor.ForegroundTitlePattern = "Meeting; revision two";
        Assert.True(editor.HasUnsavedChanges);
        string preview = editor.PreviewOnlyIfPresentation(LocalizationService.English);
        Assert.Contains(editor.ForegroundTitlePattern, preview, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.NewLine, preview, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInvalidTitleOnlyBlocksAnActiveRegexFilter()
    {
        using var editor = new RoutineEditorViewModel([], [], Example(), preloadNetworks: false);
        editor.ForegroundTitlePattern = "[";
        Assert.Null(editor.Validate());
        editor.ForegroundTitleMatchIndex = (int)ApplicationTriggerTitleMatchMode.Regex;
        Assert.NotNull(editor.Validate());
        var issue = Assert.Single(editor.ValidationIssues);
        Assert.Equal(RoutineEditorSection.Conditions, issue.Section);
        Assert.Equal("ForegroundTitle", issue.FieldKey);
        editor.RequiredApplicationStateIndex = 0;
        Assert.Null(editor.Validate());
        editor.RequiredApplicationStateIndex = 7;
        Assert.NotNull(editor.Validate());
        editor.ForegroundTitlePattern = "  ";
        Assert.Null(editor.Validate());
        Assert.Empty(editor.BuildRoutine().Conditions.ForegroundTitlePattern);
        Assert.Equal(ApplicationTriggerTitleMatchMode.Contains, editor.BuildRoutine().Conditions.ForegroundTitleMatchMode);
    }
}
