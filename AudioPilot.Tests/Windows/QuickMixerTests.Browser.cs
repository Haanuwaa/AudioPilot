using System.Windows;
using AudioPilot.Localization;
using AudioPilot.Models;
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
        await AddAsync(mixer, new AudioSessionItem("Master Volume", 70, true, false),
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
                locale.SetLanguage(language.Code);
                Layout(root);
                await window.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Layout(root);
                MainWindowPresentationTests.CheckBrowser(window.BrowserPlayers);
                Assert.True(window.SessionList.ActualHeight >= 100);
                MainWindowPresentationTests.Capture(root, $"mixer-{theme}-{language.Code}", 460, 500);
            }
        }
        finally { MainWindowPresentationTests.ReleaseBrowser(window.BrowserPlayers); }
    }, theme);
}
