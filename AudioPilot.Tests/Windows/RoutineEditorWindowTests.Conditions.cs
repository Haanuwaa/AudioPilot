using System.Windows;
using System.Windows.Controls;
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
    public Task MuteAndWebsiteRequirementsFitTheEditor(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                var language = new LocalizationService(option.Code);
                using var model = new RoutineEditorViewModel([], [], new AudioRoutine
                {
                    Name = "Studio",
                    MasterVolumePercent = 35,
                    Conditions = new()
                    {
                        Device = new() { Id = "usb", Name = "USB Headset" },
                        DeviceMustBeCommunicationsDefault = true,
                        DeviceMuted = false,
                        DefaultInputMuted = true,
                        Website = "meet.google.com",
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
                    }
                    window.UpdateResponsiveLayout(880);
                    Layout(window, 880, 1220);
                    Assert.Equal(2, window.RequiredDeviceMuteBox.SelectedIndex);
                    Assert.Equal(0, window.DefaultInputMuteBox.SelectedIndex);
                    Assert.Equal("meet.google.com", window.RequiredWebsiteBox.Text);
                    Assert.Equal(0, window.RequiredWebsiteStateBox.SelectedIndex);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                    Capture((FrameworkElement)window.Content, $"mute-website-{theme}-{option.Code}.png");

                    model.RequiredDeviceStateIndex = 1;
                    model.RequireWebsite = false;
                    model.RequireDefaultInputMute = false;
                    model.RequireDefaultOutputMute = true;
                    model.DefaultOutputMuteIndex = 1;
                    Layout(window, 880, 1220);
                    Assert.Equal(Visibility.Collapsed, window.RequiredDeviceMuteBox.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.DefaultInputMuteBox.Visibility);
                    Assert.Equal(1, window.DefaultOutputMuteBox.SelectedIndex);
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
