using AudioPilot.Localization;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class RoutineReadinessPresentationTests
{
    [Fact]
    public void ReadySummaryIncludesPreviewOnceAndHasNoCompactList()
    {
        var change = new RoutinePreviewChange("output-volume", null, 50m, 35m, "changed");
        var result = new RoutineReadinessResult(DateTimeOffset.UnixEpoch, true, "not-required",
            [new("output", "ready", "ok", "Ready")])
        { Changes = [change] };
        var view = RoutineReadinessPresentation.Create(result);
        var language = new LocalizationService("es");

        Assert.Equal("Routine_Ready", view.Heading.Key);
        Assert.Null(view.CompactRows);
        Assert.Equal(["ready", "preview-heading", "preview"], view.Rows.Select(row => row.Status));
        Assert.Equal(language["RoutinePreview_Heading"], view.Rows[1].DescriptionPresentation(language));
        Assert.Equal(change.Format(language), view.Rows[2].DescriptionPresentation(language));
        Assert.All(view.Rows, row => Assert.False(row.CanNavigate));
    }

    [Fact]
    public void UnavailableAppRouteLinksToPerAppRulesAndMatchesTheSummary()
    {
        var result = new RoutineReadinessResult(DateTimeOffset.UnixEpoch, false, "not-required",
        [
            new("app-route", "ready", "routine-target-app-running", "OK"),
            new("app-route", "unknown", "routine-check-unavailable", "Unknown", "Player")
            {
                UiMessage = new("Routine_ReadinessUnavailable"),
            },
        ])
        {
            Changes = [new("output-volume", null, 50m, 35m, "changed")],
        };

        var view = RoutineReadinessPresentation.Create(result);
        Assert.NotNull(view.CompactRows);
        Assert.Equal(["unknown", "preview-heading", "preview"], view.CompactRows.Select(row => row.Status));
        Assert.False(view.Rows[0].CanNavigate);
        Assert.Equal((RoutineEditorSection.Actions, "AppAudioRules"), view.CompactRows[0].Destination);
        for (int i = 0; i < view.CompactRows.Count; i++)
            Assert.Same(view.Rows[i + 1], view.CompactRows[i]);
        var language = new LocalizationService("es");
        foreach (var row in view.CompactRows)
            Assert.Contains(row.DescriptionPresentation(language), result.FormatForUi(language), StringComparison.Ordinal);
    }

    [Fact]
    public void CompactFailureKeepsRoutingAndActionableChecksWithLiveLocalizedDescriptions()
    {
        var result = new RoutineReadinessResult(DateTimeOffset.UnixEpoch, false, "pending",
        [
            new("output", "ready", "ok", "Output"),
            new("application-routing", "ready", "ok", "Routing"),
            new("required-network", "unknown", "unavailable", "Fallback", "Studio")
            {
                UiMessage = new("Routine_ReadinessUnavailable"),
            },
            new("actions", "blocked", "routine-invalid-app-audio-rules", "Blocked"),
            new("input-mute", "waiting", "waiting", "Waiting"),
        ]);

        var view = RoutineReadinessPresentation.Create(result);
        Assert.Equal("Routine_ReadinessUnavailable", view.Heading.Key);
        Assert.Equal(RoutineIndicator.Succeeded, view.Rows[0].Indicator);
        Assert.NotNull(view.CompactRows);
        Assert.Equal(view.Rows.Skip(1), view.CompactRows);
        Assert.False(view.CompactRows[0].CanNavigate);
        var network = view.CompactRows[1];
        Assert.Equal(RoutineIndicator.Warning, network.Indicator);
        Assert.Equal((RoutineEditorSection.Conditions, "RequiredNetwork"), network.Destination);
        Assert.Equal((RoutineEditorSection.Actions, "AppAudioRules"), view.CompactRows[2].Destination);
        Assert.Equal((RoutineEditorSection.Actions, "InputMute"), view.CompactRows[3].Destination);
        var language = new LocalizationService("de");
        foreach (string code in new[] { "de", "ja" })
        {
            language.SetLanguage(code);
            Assert.Equal(language[view.Heading.Key] + " (Studio)", network.DescriptionPresentation(language));
        }
    }
}
