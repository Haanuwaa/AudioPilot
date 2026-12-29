using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class PauseDurationWindowTests
{
    private static readonly string[] InvalidPauseDurations = ["", "0", "1441", "-1", "1.5", "99999999", "later", "๑๔๔๑"];
    private static readonly string[] ValidPauseDurations = ["1", "45", "1440", " 90 ", "٤٥", "۹۰", "๑๔๔๐", "१४४०"];
    private static readonly string[] LayoutDurations = ["60", "1441"];

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task PauseValidatesTheDurationAndFitsTheLocalizedHeadingAtMinimumWidth(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var window = new PauseDurationWindow();
            try
            {
                var minutes = (TextBox)window.FindName("Minutes");
                var confirm = (Button)window.FindName("PauseButton");
                Assert.True(confirm.IsEnabled);
                foreach (string invalid in InvalidPauseDurations)
                {
                    minutes.Text = invalid;
                    Assert.False(confirm.IsEnabled);
                }
                foreach (string valid in ValidPauseDurations)
                {
                    minutes.Text = valid;
                    Assert.True(confirm.IsEnabled);
                }
                Assert.Null(window.SelectedDuration);
                var content = (FrameworkElement)window.Content;
                var heading = window.Heading;
                var language = new LocalizationService("en");
                LocalizationContext.SetService(window, language);
                foreach (LanguageOption option in LocalizationService.Languages)
                {
                    if (option.Code == "System") continue;
                    language.SetLanguage(option.Code);
                    Layout(window, window.MinWidth - 16, 450);
                    Assert.Equal(language["Ui_PauseAutomaticRoutinesText"], heading.Text);
                    Assert.Null(LayoutInformation.GetLayoutClip(heading));
                    Assert.True(heading.ActualWidth <= content.ActualWidth + 1);
                    // A 720p work area at 200% can leave only 257 DIPs of client height.
                    foreach (string text in LayoutDurations)
                    {
                        minutes.Text = text;
                        Layout(window, window.MinWidth - 16, 257);
                        double bottom = confirm.TranslatePoint(new Point(0, confirm.ActualHeight), content).Y;
                        Assert.True(bottom <= 257 - content.Margin.Top + 1, $"{option.Code} {text}: {bottom}");
                        Assert.Null(LayoutInformation.GetLayoutClip(confirm));
                        Assert.Null(LayoutInformation.GetLayoutClip(minutes));
                    }
                }
                WpfVisualAssertions.NoBindingErrors(content);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
}
