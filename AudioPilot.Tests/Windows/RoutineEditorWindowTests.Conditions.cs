using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

public sealed partial class RoutineEditorWindowTests
{
    private static Label ConditionLabel(ComboBox picker) =>
        Assert.Single(Assert.IsType<StackPanel>(picker.Parent).Children.OfType<Label>(), label => label.Target == picker);

    private static void AssertDeviceConditionLabels(RoutineEditorWindow window, LocalizationService language)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Check(window.RequiredDeviceBox, "Ui_PlaybackTarget");
        Check(window.RequiredDeviceStateBox, "Routine_OutputDeviceState", labeled: true);
        Check(window.RequiredDeviceMuteBox, "Routine_OutputMuteState", labeled: true);
        Check(window.RequiredInputBox, "Ui_MicrophoneTarget");
        Check(window.RequiredInputStateBox, "Routine_InputDeviceState", labeled: true);
        Check(window.RequiredInputMuteBox, "Routine_InputMuteState", labeled: true);
        Check(window.RequiredActivityBox, "Ui_AudioDevice");
        Check(window.RequiredActivityStateBox, "RoutineChoice_DeviceActivity", labeled: true);

        void Check(ComboBox picker, string key, bool labeled = false)
        {
            var name = UIElementAutomationPeer.CreatePeerForElement(picker)!.GetName();
            Assert.Equal(language[key], name);
            Assert.True(names.Add(name), $"Duplicate condition picker name: {name}");
            if (!labeled)
            {
                // The selected option already exposes the full text used by the clipping popup.
                Assert.Empty(UIElementAutomationPeer.CreatePeerForElement(picker)!.GetHelpText());
                return;
            }
            var label = ConditionLabel(picker);
            var text = Assert.IsType<TextBlock>(label.Content);
            Assert.Equal(name, text.Text);
            Assert.Equal(Visibility.Visible, label.Visibility);
            Assert.InRange(text.ActualWidth, 1, picker.ActualWidth + 1);
            Assert.InRange(text.ActualHeight, 1, label.ActualHeight + 1);
            Assert.True(text.ActualHeight >= text.DesiredSize.Height - 1);
        }
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task MuteAndIntegrationRequirementsFitTheEditor(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                var language = new LocalizationService(option.Code);
                using var model = new RoutineEditorViewModel([], [], new AudioRoutine
                {
                    Name = "Studio",
                    OutputVolumePercent = 35,
                    Conditions = new()
                    {
                        Device = new() { Id = "usb", Name = "USB Headset" },
                        DeviceMustBeCommunicationsDefault = true,
                        DeviceMuted = false,
                        DefaultInputMuted = true,
                        Website = "meet.google.com",
                        Obs = ObsRequirement.Idle,
                    },
                }, preloadNetworks: false)
                { SelectedSection = RoutineEditorSection.Conditions };
                var window = new RoutineEditorWindow(model, localization: language);
                try
                {
                    foreach (int width in InlineTriggerWidths)
                    {
                        window.UpdateResponsiveLayout(width);
                        Layout(window, width, 710);
                        AssertFieldsWithin(window.ConditionsSectionPanel, window.RoutineEditorScrollViewer);
                        CheckSelection(window.RequiredDeviceStateBox, "RoutineChoice_CommunicationsDefault");
                        CheckSelection(window.RequiredDeviceMuteBox, "Ui_UnmutedStatus");
                        CheckSelection(window.DefaultInputMuteBox, "Ui_MutedStatus");
                        CheckSelection(window.RequiredWebsiteStateBox, "RoutineChoice_PlayingAudio");
                        CheckSelection(window.RequiredObsBox, "Routine_ObsIdle");
                    }
                    var connection = Assert.Single(WpfVisualTree.Descendants(window.ConditionsSectionPanel).OfType<AudioPilot.Controls.ObsConnectionPanel>());
                    connection.Connection.IsExpanded = true;
                    Layout(window, 440, 710);
                    WpfVisualAssertions.ObsFieldLabels(connection);
                    Assert.True(connection.Password.ActualWidth > 70);
                    AssertFieldsWithin(connection, window.RoutineEditorScrollViewer);
                    connection.Connection.IsExpanded = false;
                    window.UpdateResponsiveLayout(880);
                    Layout(window, 880, 1220);
                    Assert.Equal(2, window.RequiredDeviceMuteBox.SelectedIndex);
                    Assert.Equal(0, window.DefaultInputMuteBox.SelectedIndex);
                    Assert.Equal(language["Routine_DefaultInputMuteState"], UIElementAutomationPeer.CreatePeerForElement(window.DefaultInputMuteBox)!.GetName());
                    Assert.Equal("meet.google.com", window.RequiredWebsiteBox.Text);
                    Assert.Equal(0, window.RequiredWebsiteStateBox.SelectedIndex);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                    Capture((FrameworkElement)window.Content, $"mute-website-{theme}-{option.Code}.png");

                    model.RequiredDeviceStateIndex = 1;
                    window.RequiredObsBox.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, ObsRequirement.NotRecording);
                    Assert.Equal(ObsRequirement.NotRecording, model.BuildRoutine().Conditions.Obs);
                    model.RequireObs = false;
                    Assert.Null(model.BuildRoutine().Conditions.Obs);
                    model.RequireWebsite = false;
                    model.RequireDefaultInputMute = false;
                    model.RequireDefaultOutputMute = true;
                    model.DefaultOutputMuteIndex = 1;
                    Layout(window, 880, 1220);
                    Assert.Equal(Visibility.Collapsed, window.RequiredDeviceMuteBox.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.DefaultInputMuteBox.Visibility);
                    Assert.Equal(1, window.DefaultOutputMuteBox.SelectedIndex);
                    Assert.Equal(language["Routine_DefaultOutputMuteState"], UIElementAutomationPeer.CreatePeerForElement(window.DefaultOutputMuteBox)!.GetName());
                    Assert.Null(model.BuildRoutine().Conditions.DeviceMuted);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                }
                finally { window.Close(); }

                void CheckSelection(ComboBox picker, string key)
                {
                    var site = (ContentPresenter)picker.Template.FindName("ContentSite", picker);
                    var text = Assert.Single(WpfVisualTree.Descendants(site).OfType<TextBlock>());
                    Assert.Equal(language[key], text.Text);
                    Assert.InRange(text.ActualHeight, 1, picker.ActualHeight - site.Margin.Top - site.Margin.Bottom + 1);
                }
            }
            return Task.CompletedTask;
        }));
}
