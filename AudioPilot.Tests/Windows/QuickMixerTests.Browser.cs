using System.Windows;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

public sealed partial class QuickMixerTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SharedTabsLeaveRoomForMixerSessionsInEveryLanguage(AppTheme theme) => WithWindow(async (window, mixer, locale) =>
    {
        var root = (FrameworkElement)window.Content;
        await AddAsync(mixer, new AudioSessionItem("Output Volume", 70, true, false),
            new AudioSessionItem("Spotify", 45, false, false, processId: 41),
            new AudioSessionItem("Floorp", 80, false, false, processId: 42));
        using var page = new QuickMixerPage(mixer, window.Dispatcher);
        BindPage(window, page);
        try
        {
            MainWindowPresentationTests.PrepareBrowser(window.BrowserPlayers);
            foreach (LanguageOption language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                var previous = root.FlowDirection;
                locale.SetLanguage(language.Code);
                WpfWindowLayout.RemeasureIfMirrored(root, previous);
                Layout(root);
                await window.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Layout(root);
                MainWindowPresentationTests.CheckBrowser(window.BrowserPlayers);
                Assert.True(window.SessionList.ActualHeight >= 100);
                MainWindowPresentationTests.Capture(root, $"mixer-{theme}-{language.Code}", 460, 500);
            }
            var panel = window.BrowserPlayers;
            var replacement = BrowserHub.Tabs[1];
            BrowserHub.Pin = null;
            BrowserHub.SetPreview();
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(Visibility.Collapsed, panel.Body.Visibility);
            BrowserHub.SetPreview(replacement);
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(-1, panel.Targets.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, panel.MuteButton.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.PinButton.Visibility);
            BrowserHub.Pin = "app:Example.Player_1234567890abc!App";
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("Example Player", panel.TargetName.Text);
            BrowserHub.Pin = "app:MSEdge";
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal("Microsoft Edge", panel.TargetName.Text);
        }
        finally { MainWindowPresentationTests.ReleaseBrowser(window.BrowserPlayers); }
    }, theme);
}
