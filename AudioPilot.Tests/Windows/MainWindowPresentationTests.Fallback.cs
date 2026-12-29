using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Views;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task PriorityOptionsFitSettingsAndReportEnabledDirections(AppTheme theme) =>
        WithWindow(theme, async (window, model) =>
        {
            var root = (FrameworkElement)window.Content;
            var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
            var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<SettingsDeviceSwitchingPanel>());
            var section = panel.FallbackExpander;
            var editor = model.SettingsEditor;
            Assert.False(Assert.IsType<bool>(panel.OutputMuteScope.SelectedValue));
            Assert.True(Assert.IsType<bool>(panel.InputMuteScope.SelectedValue));
            if (Environment.GetEnvironmentVariable("AUDIOPILOT_FEATURE_SHOTS") is { Length: > 0 } defaultsDirectory)
            {
                const int width = 484, height = 586;
                model.SettingsLanguageDraft = "en";
                await Layout(window, width, height);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 6);
                await Layout(window, width, height);
                Capture(root, $"roles-defaults-{theme}-en", width, height, captureDirectory: defaultsDirectory);
            }
            panel.OutputMuteScope.SelectedIndex = 1;
            panel.InputMuteScope.SelectedIndex = 0;
            Assert.True(editor.SettingsOutputMuteAllDefaultsDraft);
            Assert.False(editor.SettingsInputMuteAllDefaultsDraft);
            // A draft must not change the scope advertised by live mute buttons.
            Assert.Equal("Ui_MuteAllInputsHelp", model.InputMuteHelp.Key);
            Assert.Equal("Ui_MuteSelectedOutputsHelp", model.OutputMuteHelp.Key);
            var applied = new Settings();
            applied.DeviceSwitching.Input.MuteAllDefaults = false;
            applied.DeviceSwitching.Output.MuteAllDefaults = true;
            TestPrivateAccess.InvokeNonPublic(model, "ApplyDevicePolicies", applied);
            TestPrivateAccess.InvokeNonPublic(model, "ApplyMuteObservations",
                new MuteObservation(true, ScopeMute.Muted), new MuteObservation(false, ScopeMute.Unmuted), "test");
            Assert.Equal(model.Localization["Ui_MutedStatus"], AutomationProperties.GetItemStatus(window.MixerOutputMuteToggle));
            Assert.Equal(model.Localization["Ui_UnmutedStatus"], AutomationProperties.GetItemStatus(window.MixerInputMuteToggle));
            var mixed = new MuteObservation(false, ScopeMute.Partial);
            TestPrivateAccess.InvokeNonPublic(model, "ApplyMuteObservations", mixed, mixed, "test");
            Assert.False(section.IsExpanded);
            Assert.Empty(editor.FallbackSummary);
            editor.SettingsFallbackExpanded = true;
            editor.SettingsFallbackOutputDraft = true;
            editor.SettingsFallbackInputDraft = true;
            editor.SettingsFallbackReturnDraft = true;
            editor.SettingsOutputRoleMultimediaDraft = true;
            editor.SettingsOutputRoleCommunicationsDraft = false;
            editor.SettingsInputRoleMultimediaDraft = false;
            editor.SettingsInputRoleConsoleDraft = true;
            model.OutputCycleDevices.Add(new CycleDevice { Id = "o", Name = "Output" });
            model.InputCycleDevices.Add(new CycleDevice { Id = "i", Name = "Input" });
            Assert.False(editor.MissingFallbackRole);

            foreach (LanguageOption language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                var previousDirection = root.FlowDirection;
                model.SettingsLanguageDraft = language.Code;
                WpfWindowLayout.RemeasureIfMirrored(root, previousDirection);
                await Layout(window, 414, 440);
                AssertMuteHelp(window.MixerInputMuteToggle, "Ui_MuteSelectedInputsHelp");
                AssertMuteHelp(window.MixerOutputMuteToggle, "Ui_MuteAllOutputsHelp");
                AssertScope(panel.OutputMuteScope, "Ui_OutputMuteScope", "Ui_MuteAllDefaults");
                AssertScope(panel.InputMuteScope, "Ui_InputMuteScope", "Ui_MuteSelectedRoles");
                var warning = Assert.Single(WpfVisualTree.Descendants(panel).OfType<TextBlock>(),
                    text => text.Text == model.Localization["Ui_MuteSelectedInputsWarning"]);
                Assert.Equal(Visibility.Visible, warning.Visibility);
                AssertVisible(warning, panel);
                Assert.True(section.IsExpanded);
                Assert.Equal(model.Localization.FormatKey("Settings_EnabledMany", 2), AutomationProperties.GetItemStatus(section));
                var toggles = WpfVisualTree.Descendants(section).OfType<CheckBox>().ToArray();
                Assert.Equal(5, toggles.Length);
                if (language.Code == "en") AssertCheckboxHitArea(toggles[0]);
                foreach (CheckBox toggle in toggles)
                {
                    var text = Assert.IsType<TextBlock>(toggle.Content);
                    Assert.Equal(text.Text, AutomationProperties.GetName(toggle));
                    Assert.False(string.IsNullOrWhiteSpace(text.Text));
                    AssertVisible(text, section);
                    Assert.True(text.ActualHeight <= toggle.ActualHeight + 1);
                }

                if (Environment.GetEnvironmentVariable("AUDIOPILOT_FEATURE_SHOTS") is not { Length: > 0 } directory) continue;
                const int width = 640, height = 716;
                await Layout(window, width, height);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 6);
                await Layout(window, width, height);
                Capture(root, $"roles-{theme}-{language.Code}", width, height, captureDirectory: directory);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + section.TranslatePoint(new Point(), viewer).Y - 6);
                await Layout(window, width, height);
                AssertVisible(section, viewer);
                Capture(root, $"priority-{theme}-{language.Code}", width, height, captureDirectory: directory);
            }

            void AssertMuteHelp(FrameworkElement button, string key)
            {
                string status = model.Localization["Ui_PartiallyMutedStatus"];
                string help = model.Localization[key];
                Assert.Equal(status, AutomationProperties.GetItemStatus(button));
                Assert.Equal(help, AutomationProperties.GetHelpText(button));
                var popup = Assert.Single(Interaction.GetBehaviors(button).OfType<AudioPilot.Behaviors.HoverInfoPopupBehavior>());
                Assert.Equal($"{status}\n{help}", popup.Text);
            }

            void AssertScope(ComboBox box, string label, string selected)
            {
                AssertVisible(box, panel);
                Assert.Equal(model.Localization[label], AutomationProperties.GetName(box));
                var presenter = (ContentPresenter)box.Template.FindName("ContentSite", box);
                var text = Assert.Single(WpfVisualTree.Descendants(presenter).OfType<TextBlock>());
                Assert.Equal(model.Localization[selected], text.Text);
                AssertVisible(text, box);
                Assert.False(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(text), text.Text);
            }
        }, initialTab: 3);
}
