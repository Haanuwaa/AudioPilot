using System.Windows;
using System.Windows.Automation;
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
    public Task ForegroundTitleUsesTheLocalizedEditorForBothPolarities(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                var language = new LocalizationService(option.Code);
                using var model = new RoutineEditorViewModel([], [], new AudioRoutine
                {
                    Name = "Team Meeting",
                    MasterVolumePercent = 35,
                    Conditions = new()
                    {
                        ApplicationState = RoutineApplicationState.Foreground,
                        ApplicationPath = @"C:\Apps\Chat.exe",
                        ForegroundTitlePattern = "Meeting",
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
                        var mode = window.ForegroundTitleModeBox;
                        var site = (ContentPresenter)mode.Template.FindName("ContentSite", mode);
                        var text = Assert.Single(WpfVisualTree.Descendants(site).OfType<TextBlock>());
                        Assert.Equal(language["RoutineChoice_ContainsEGChrome"], text.Text);
                        Assert.InRange(text.ActualHeight, 1, mode.ActualHeight - site.Margin.Top - site.Margin.Bottom + 1);
                    }
                    window.UpdateResponsiveLayout(880);
                    Layout(window, 880, 1040);
                    Assert.Equal("Meeting", window.ForegroundTitleBox.Text);
                    Assert.Equal(language["Routine_ForegroundTitleHint"], AutomationProperties.GetHelpText(window.ForegroundTitleBox));
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                    Capture((FrameworkElement)window.Content, $"foreground-title-{theme}-{option.Code}.png");

                    model.RequiredApplicationStateIndex = 7;
                    Layout(window, 880, 1040);
                    Assert.Equal(language["Routine_NegativeForegroundTitleHint"], AutomationProperties.GetHelpText(window.ForegroundTitleBox));
                    model.RequiredApplicationStateIndex = 0;
                    Layout(window, 880, 1040);
                    Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.ForegroundTitleModeBox.Parent).Visibility);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
