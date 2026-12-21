using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

public sealed partial class RoutineEditorWindowTests
{
    [Fact]
    public Task ReadinessChecksUseTheUnsavedDraftAndRejectDuplicateAndStaleResults() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Draft", MasterVolumePercent = 45, ShowInTrayMenu = true }, preloadNetworks: false);
            var result = new TaskCompletionSource<RoutineReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            AudioRoutine? captured = null;
            int calls = 0;
            var window = new RoutineEditorWindow(model, checkRoutine: (routine, _) => { calls++; captured = routine; return result.Task; });
            try
            {
                var button = window.CheckRoutineButton;
                var text = window.ReadinessText;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, calls);
                Assert.Equal("Draft", captured!.Name);
                model.Name = "Changed draft";
                await CompleteAndWaitForEnabledAsync(button, () => result.SetResult(new(DateTimeOffset.UtcNow, true, "not-required", [])));
                Assert.Contains("Routine changed", text.Text);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(2, calls);
                Assert.Equal("Changed draft", captured.Name);
                Assert.Contains("Ready to run now", text.Text);
                var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
                var changes = new List<string>();
                void TrackText(object? sender, EventArgs args) => changes.Add(text.Text);
                descriptor.AddValueChanged(text, TrackText);
                try
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                    Assert.Empty(changes);
                }
                finally { descriptor.RemoveValueChanged(text, TrackText); }
                Assert.Null(window.ResultRoutine);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "es")]
    public Task DraftWarningsIdentifyTheAffectedRoutineAndClearAfterAnEdit(AppTheme theme, string code) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            var language = new LocalizationService(code);
            var draft = new AudioRoutine { Id = "one", Name = "Work", MasterVolumePercent = 40, TriggerKind = RoutineTriggerKind.AudioPilotStartup };
            var other = new AudioRoutine { Id = "two", Name = "Music", MasterVolumePercent = 60, TriggerKind = RoutineTriggerKind.AudioPilotStartup };
            using var model = new RoutineEditorViewModel([], [], draft, otherRoutines: [draft, other]);
            var dialogs = new RecordingAppDialogService();
            var window = new RoutineEditorWindow(model, dialogService: dialogs, localization: language);
            try
            {
                window.UpdateResponsiveLayout(900);
                Layout(window, 900, 650);
                Assert.Equal(Visibility.Visible, window.ConflictPreviewCard.Visibility);
                Assert.Contains(other.Name, window.ConflictPreviewText.Text, StringComparison.Ordinal);
                Assert.Contains(language["Routine_ConflictOutputVolume"], window.ConflictPreviewText.Text, StringComparison.Ordinal);
                Assert.False(model.HasUnsavedChanges);

                window.UpdateResponsiveLayout(520);
                Layout(window, 520, 620);
                Assert.Equal(Visibility.Visible, window.NarrowConflictBanner.Visibility);
                Assert.Contains(window.ConflictPreviewText.Text, window.NarrowConflictText.Text, StringComparison.Ordinal);
                model.MasterVolumePercentText = "35";
                window.NarrowInspectConflictButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var request = Assert.Single(dialogs.Requests).Localize(language);
                Assert.Same(window, request.Owner);
                Assert.Contains(other.Name, request.Message, StringComparison.Ordinal);
                Assert.Contains(language["Routine_SectionTriggers"], request.Message, StringComparison.Ordinal);
                Assert.Contains(language["Routine_NoRequirements"], request.Message, StringComparison.Ordinal);
                Assert.Contains(other.TargetPresentation(language), request.Message, StringComparison.Ordinal);
                Assert.Equal("35", model.MasterVolumePercentText);
                Assert.True(model.HasUnsavedChanges);

                model.MasterVolumePercentText = "60";
                window.InspectConflictButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Single(dialogs.Requests);
                await TestExecutionGuards.WaitUntilAsync(() => window.NarrowConflictBanner.Visibility == Visibility.Collapsed,
                    "Editing a volume to match the other routine did not clear the warning", TimeSpan.FromSeconds(5));
                Assert.Equal(Visibility.Collapsed, window.ConflictPreviewCard.Visibility);
                Assert.True(model.CanSaveRoutine);
                Assert.Equal(40m, draft.MasterVolumePercent);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(900, "en")]
    [InlineData(520, "es")]
    public Task ReadinessLinksOpenTheirFieldsAndExpireWithTheCheck(int width, string code) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var language = new LocalizationService(code);
            using var model = CreateModel();
            var result = new RoutineReadinessResult(DateTimeOffset.UtcNow, false, "not-required",
            [
                new("enabled", "ready", "routine-enabled", "Enabled"),
                new("required-network", "blocked", "network", "Missing", "Home"),
                new("input-monitoring-output", "unknown", "unavailable", "Unknown"),
                new("actions", "blocked", "routine-invalid-communications", "Communications"),
                new("application-routing", "waiting", "routine-target-app-not-running", "Waiting"),
                new("requirements", "blocked", "routine-condition-invalid", "Requirements"),
                new("app-route", "blocked", "routine-app-route-mixed", "Mixed devices"),
                new("unmapped", "unknown", "other", "Other"),
            ]);
            var window = new RoutineEditorWindow(model, localization: language, checkRoutine: (_, _) => Task.FromResult(result));
            try
            {
                window.UpdateResponsiveLayout(width);
                window.CheckRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout(window, width, 650);
                var checks = width == 900 ? window.RailReadinessChecksList : window.NarrowReadinessChecksList;
                var links = WpfVisualTree.Descendants(checks).OfType<Button>().ToArray();
                Assert.Equal(6, links.Length);
                Assert.Contains("Home", AutomationProperties.GetName(links[0]), StringComparison.Ordinal);
                links[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(RoutineEditorSection.Conditions, model.SelectedSection);
                Assert.True(window.ConditionsExpander.IsExpanded);
                links[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(RoutineEditorSection.Actions, model.SelectedSection);
                Assert.True(window.VolumeTargetsExpander.IsExpanded);
                links[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.CommunicationsExpander.IsExpanded);
                links[4].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(RoutineEditorSection.Conditions, model.SelectedSection);
                links[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(RoutineEditorSection.Actions, model.SelectedSection);
                Assert.False(window.AppAudioRulesExpander.IsExpanded);
                links[5].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(window.AppAudioRulesExpander.IsExpanded);
                Assert.False(model.HasUnsavedChanges);

                model.Name = "Edited";
                Assert.Null(window.RailReadinessChecksList.ItemsSource);
                Assert.Null(window.NarrowReadinessChecksList.ItemsSource);
                Assert.Equal(language["Routine_ReadinessChanged"], window.ReadinessText.Text);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
}
