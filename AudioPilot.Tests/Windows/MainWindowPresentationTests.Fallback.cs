using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Views;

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
            Assert.False(section.IsExpanded);
            Assert.Empty(editor.FallbackSummary);
            editor.SettingsFallbackExpanded = true;
            editor.SettingsFallbackOutputDraft = true;
            editor.SettingsFallbackInputDraft = true;
            editor.SettingsFallbackReturnDraft = true;
            editor.SettingsOutputRoleMultimediaDraft = true;
            editor.SettingsInputRoleConsoleDraft = true;
            model.OutputCycleDevices.Add(new CycleDevice { Id = "o", Name = "Output" });
            model.InputCycleDevices.Add(new CycleDevice { Id = "i", Name = "Input" });
            Assert.False(editor.MissingFallbackRole);

            foreach (LanguageOption language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                model.SettingsLanguageDraft = language.Code;
                await Layout(window, 414, 440);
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
                AssertVisible(section, viewer);
                Capture(root, $"priority-{theme}-{language.Code}", width, height, captureDirectory: directory);
            }
        }, initialTab: 3);
}
