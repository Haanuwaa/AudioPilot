using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

public sealed partial class RoutineEditorWindowTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task DeviceTransitionsAndStreamReleaseFitTheEditor(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                var language = new LocalizationService(option.Code);
                using var model = new RoutineEditorViewModel([new() { Id = "usb", Name = "Studio Headphones" }],
                    [], suggestedName: "Studio", preloadNetworks: false);
                model.AddAutomaticTrigger();
                var draft = model.ActiveTriggerDraft!;
                var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
                LocalizationContext.SetService(child, language);
                try
                {
                    var panel = child.TriggerEditorPanel;
                    Layout(child, 510, 430);
                    var types = panel.TriggerTypeBox;
                    Assert.Equal(3, types.Items.Groups!.Count);
                    Assert.Equal(12, types.Items.Count);
                    types.SetCurrentValue(Selector.SelectedValueProperty, "Device change");
                    Assert.True(draft.IsDeviceChangeTriggerSelected);
                    Layout(child, 510, 430);
                    var target = panel.DeviceChangeTargetBox;
                    Assert.Equal(4, target.Items.Count);
                    Assert.Equal(0, target.SelectedIndex);
                    target.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                    panel.DeviceTransitionBox.SetCurrentValue(Selector.SelectedItemProperty, DeviceAvailabilityTransition.Disconnected);
                    CheckTrigger("device-change", 430);
                    Assert.Equal(language["Routine_RunsOnce"], panel.TriggerLifetime.Text);
                    Assert.Equal(new RoutineDeviceChange(DeviceChangeScope.Output, DeviceAvailabilityTransition.Disconnected), draft.Capture().DeviceChange);
                    CheckMenu(types, "trigger-menu");
                    CheckMenu(target, "target-menu");
                    target.SetCurrentValue(Selector.SelectedIndexProperty, 3);
                    Assert.Equal(Assert.Single(model.RoutineDeviceChoices), draft.SelectedAvailabilityDevice);
                    Assert.Null(draft.Capture().DeviceChange);
                    draft.DeviceTransition = DeviceAvailabilityTransition.StopsBeingCommunicationsDefault;
                    CheckTrigger("default-role", 430);
                    Assert.Equal(draft.DeviceTransition, panel.DeviceTransitionBox.SelectedItem);
                    target.SetCurrentValue(Selector.SelectedIndexProperty, 2);
                    Layout(child, 360, 430);
                    Assert.Equal(3, panel.DeviceTransitionBox.Items.Count);
                    Assert.Equal(DeviceAvailabilityTransition.Both, panel.DeviceTransitionBox.SelectedItem);
                    Assert.False(draft.IsDefaultTransition);

                    draft.SelectedTriggerMode = "Audio device activity";
                    Layout(child, 360, 430);
                    var delay = panel.ReleaseDelayBox;
                    Assert.Equal(0, delay.SelectedItem);
                    delay.SetCurrentValue(Selector.SelectedItemProperty, 2);
                    Assert.Equal(2, draft.Capture().ReleaseDelaySeconds);
                    CheckTrigger("activity-release", 430);
                    Assert.Equal(language["Routine_StaysActive"], panel.TriggerLifetime.Text);

                    draft.SelectedTriggerMode = "Application";
                    draft.SelectedApplicationTriggerMode = "While application plays audio";
                    draft.TriggerAppPath = @"C:\Apps\Music.exe";
                    draft.ReleaseDelaySeconds = 5;
                    CheckTrigger("app-release", 560);
                    Assert.Equal(5, delay.SelectedItem);
                    draft.SelectedApplicationTriggerMode = "When application exits";
                    Layout(child, 360, 430);
                    Assert.Equal(language["Routine_RunsOnce"], panel.TriggerLifetime.Text);
                    draft.SelectedTriggerMode = "Scheduled";
                    Assert.False(draft.IsScheduleRange);
                    Layout(child, 360, 430);
                    Assert.Equal(language["Routine_RunsOnce"], panel.TriggerLifetime.Text);
                    draft.IsScheduleRange = true;
                    Layout(child, 360, 430);
                    Assert.Equal(language["Routine_StaysActive"], panel.TriggerLifetime.Text);

                    types.SetCurrentValue(Selector.SelectedValueProperty, "OBS Studio");
                    panel.ObsActivityBox.SetCurrentValue(Selector.SelectedItemProperty, ObsActivity.Either);
                    CheckTrigger("obs", 430);
                    Assert.Equal(language["Routine_StaysActive"], panel.TriggerLifetime.Text);
                    Assert.Equal(ObsActivity.Either, draft.Capture().Obs);
                    Assert.Equal(language["Obs_Studio"] + " · " + language["Routine_ObsEither"], draft.Capture().FormatSummary(language));
                    CheckMenu(panel.ObsActivityBox, "obs-menu");
                    var connection = Assert.Single(WpfVisualTree.Descendants(panel).OfType<AudioPilot.Controls.ObsConnectionPanel>());
                    connection.Connection.IsExpanded = true;
                    Layout(child, 360, 640);
                    WpfVisualAssertions.ObsFieldLabels(connection);
                    Capture((FrameworkElement)child.Content, $"obs-connection-{theme}-{option.Code}.png");
                    Assert.True(connection.Password.ActualWidth > 70);
                    Assert.Equal(ObsActivity.Either, draft.Capture().Obs);

                    types.SetCurrentValue(Selector.SelectedValueProperty, "Resume from sleep");
                    CheckTrigger("resume", 430);
                    Assert.Equal(RoutineTriggerKind.SystemResume, draft.Capture().Kind);
                    Assert.Equal(language["Routine_RunsOnce"], panel.TriggerLifetime.Text);
                    Assert.Contains(WpfVisualTree.Descendants(panel).OfType<TextBlock>(),
                        block => block.Text == language["Ui_RunsAfterWindowsResumesAndAudioRecovery"]);
                }
                finally { child.Close(); }

                void CheckMenu(ComboBox picker, string feature)
                {
                    var popup = (Popup)picker.Template.FindName("PART_Popup", picker);
                    var list = (FrameworkElement)popup.Child;
                    LocalizationContext.SetService(list, language);
                    list.Measure(new Size(450, 540));
                    list.Arrange(new Rect(new Point(), list.DesiredSize));
                    list.UpdateLayout();
                    Assert.Equal(picker.Items.Count, WpfVisualTree.Descendants(list).OfType<ComboBoxItem>().Count());
                    if (picker == child.TriggerEditorPanel.TriggerTypeBox)
                    {
                        var labels = WpfVisualTree.Descendants(list).OfType<TextBlock>().Select(t => t.Text).ToArray();
                        Assert.Contains(language["Routine_GroupAppsAudio"], labels);
                        Assert.Contains(language["Routine_GroupTimeEnvironment"], labels);
                        Assert.Contains(language["Routine_GroupSystem"], labels);
                        Assert.Contains(language["Routine_DeviceChange"], labels);
                        Assert.Contains(language["RoutineChoice_DeviceActivity"], labels);
                        Assert.Contains(language["Obs_Studio"], labels);
                    }
                    Capture(list, $"{feature}-{theme}-{option.Code}.png");
                }

                void CheckTrigger(string feature, int height)
                {
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    if (draft.IsDeviceAvailabilityTriggerSelected)
                    {
                        var picker = child.TriggerEditorPanel.DeviceTransitionBox;
                        var site = (ContentPresenter)picker.Template.FindName("ContentSite", picker);
                        var text = Assert.Single(WpfVisualTree.Descendants(site).OfType<TextBlock>());
                        Assert.Equal(language.FormatValue(draft.DeviceTransition), text.Text);
                        Assert.InRange(text.ActualHeight, 1, picker.ActualHeight - site.Margin.Top - site.Margin.Bottom + 1);
                    }
                    Layout(child, 510, height);
                    AssertTriggerLayout(child);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"{feature}-{theme}-{option.Code}.png");
                }
            }
            return Task.CompletedTask;
        }));
}
