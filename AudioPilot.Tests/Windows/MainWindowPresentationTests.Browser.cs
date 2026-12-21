using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task BrowserConnectionFollowsMediaShortcutsAndShowsConsentAndStoreLinks(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var root = (FrameworkElement)window.Content;
        model.SettingsMediaShortcutsExpanded = true;
        await Layout(window, 480, 750);
        var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<BrowserConnectionPanel>());
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        Assert.Equal(Visibility.Collapsed, panel.Connection.Visibility);
        try
        {
            panel.ShowConnection(BrowserConnection.Off);
            Assert.Equal("https://haanuwaa.github.io/AudioPilot/browser.html#chrome", panel.ExtensionLink(panel.ChromiumStore)?.AbsoluteUri);
            Assert.Equal("https://haanuwaa.github.io/AudioPilot/browser.html#firefox", panel.ExtensionLink(panel.FirefoxStore)?.AbsoluteUri);
            Assert.Null(panel.ExtensionLink(panel.EnableButton));
            Assert.Equal("https://haanuwaa.github.io/AudioPilot/browser-privacy.html", panel.ExtensionLink(panel.Privacy)?.AbsoluteUri);
            Assert.Equal(Visibility.Collapsed, panel.Instructions.Visibility);
            Assert.Equal(Visibility.Visible, panel.Consent.Visibility);
            Assert.Equal(Visibility.Visible, panel.ChromiumLink.Visibility);
            Assert.Equal(Visibility.Visible, panel.FirefoxLink.Visibility);
            await Layout(window, 480, 750);
            var rows = (StackPanel)panel.Parent;
            Assert.Same(panel, rows.Children[^1]);
            var shortcuts = rows.Children.OfType<SettingsHotkeyRow>().ToArray();
            Assert.Equal([model.SettingsCyclePlayerHotkeyDraftCapture, model.SettingsShowCurrentTrackHotkeyDraftCapture,
                model.SettingsPlayPauseHotkeyDraftCapture, model.SettingsNextTrackHotkeyDraftCapture,
                model.SettingsPreviousTrackHotkeyDraftCapture], shortcuts.Select(row => row.Hotkey));
            var above = Assert.Single(WpfVisualTree.Descendants(shortcuts[^1]).OfType<HotkeyCaptureBox>());
            Assert.InRange(panel.Connection.TranslatePoint(new Point(), above).Y - above.ActualHeight, 7, 9);
            var media = Assert.Single(WpfVisualTree.Descendants(root).OfType<Expander>(), group => group.Name == "MediaShortcutsExpander");
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + media.TranslatePoint(new Point(), viewer).Y - 8);
            await Layout(window, 480, 750);
            Capture(root, $"connection-collapsed-{theme}", 480, 750);
            panel.Connection.IsExpanded = true;
            // Capture the disconnected panel before attaching preview players. Group subsequent
            // states by language so each locale change only rebuilds the settings bindings once.
            await CheckStates(BrowserConnection.Off);
            PrepareBrowser(panel.Players);
            await CheckStates(BrowserConnection.Enabled, BrowserConnection.Partial, BrowserConnection.Conflict,
                BrowserConnection.Mixed, BrowserConnection.Damaged, BrowserConnection.Unavailable);

            async Task CheckStates(params BrowserConnection[] states)
            {
                foreach (var language in LocalizationService.Languages)
                {
                    if (language.Code == "System") continue;
                    model.SettingsLanguageDraft = language.Code;
                    foreach (var state in states)
                    {
                        panel.ShowConnection(state, elevated: true);
                        Assert.Equal(Visibility.Collapsed, panel.ElevationWarning.Visibility);
                        if (state == BrowserConnection.Enabled)
                        {
                            Assert.Equal(Visibility.Visible, panel.Permissions.Visibility);
                            Assert.Equal(Visibility.Collapsed, panel.Setup.Visibility);
                        }
                        if (state is BrowserConnection.Off or BrowserConnection.Enabled)
                        {
                            await Layout(window, 480, 750);
                            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 118);
                            await Layout(window, 480, 750);
                            Capture(root, $"connection-{state}-{theme}-{language.Code}", 480, 750);
                        }
                        await Layout(window, 414, 600);
                        Assert.True(panel.Connection.ActualWidth > 250);
                        foreach (var button in new[] { panel.EnableButton, panel.DisableButton, panel.RefreshButton })
                        {
                            if (button.Visibility != Visibility.Visible) continue;
                            var bounds = button.TransformToAncestor(panel.Connection).TransformBounds(new Rect(button.RenderSize));
                            Assert.InRange(bounds.Right, 1, panel.Connection.ActualWidth + 1);
                            Assert.InRange(bounds.Bottom, 1, panel.Connection.ActualHeight + 1);
                        }
                        WpfVisualAssertions.NoBindingErrors(panel);
                    }
                }
            }
            BrowserHub.Pin = null;
            BrowserHub.SetPreview();
            panel.Players.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            panel.ShowConnection(BrowserConnection.Enabled, elevated: true);
            foreach (var language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                model.SettingsLanguageDraft = language.Code;
                await Layout(window, 480, 750);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 98);
                await Layout(window, 480, 750);
                Capture(root, $"connection-elevated-{theme}-{language.Code}", 480, 750);
                await Layout(window, 414, 600);
                Assert.Equal(Visibility.Visible, panel.ElevationWarning.Visibility);
                Assert.True(panel.ElevationWarning.ActualHeight > 0);
                Assert.Equal(Visibility.Collapsed, panel.Setup.Visibility);
                Assert.Equal(Visibility.Visible, panel.DisableButton.Visibility);
                Assert.Contains("AudioPilot", panel.ElevationWarning.Text);
                var bounds = panel.ElevationWarning.TransformToAncestor(panel.Connection)
                    .TransformBounds(new Rect(panel.ElevationWarning.RenderSize));
                Assert.InRange(bounds.Right, 1, panel.Connection.ActualWidth + 1);
                Assert.InRange(bounds.Bottom, 1, panel.DisableButton.TranslatePoint(new Point(), panel.Connection).Y);
                WpfVisualAssertions.NoBindingErrors(panel);
            }
            panel.ShowConnection(BrowserConnection.Enabled, elevated: false);
            Assert.Equal(Visibility.Collapsed, panel.ElevationWarning.Visibility);
            Assert.Equal(Visibility.Visible, panel.Setup.Visibility);
            Assert.Equal(Visibility.Visible, panel.Waiting.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.Connected.Visibility);
            Assert.Equal(Visibility.Visible, panel.Instructions.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.Permissions.Visibility);
            foreach (var link in new[] { panel.ChromiumStore, panel.FirefoxStore, panel.Privacy })
            {
                Assert.True(link.Focusable);
                Assert.Same(panel.FindResource("SettingsLinkStyle"), link.Style);
            }
            foreach (var language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                model.SettingsLanguageDraft = language.Code;
                await Layout(window, 480, 750);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + panel.TranslatePoint(new Point(), viewer).Y - 72);
                await Layout(window, 480, 750);
                Capture(root, $"stores-preview-{theme}-{language.Code}", 480, 750);
                await Layout(window, 414, 600);
                CheckLinkBounds(panel);
                WpfVisualAssertions.NoBindingErrors(panel);
            }
        }
        finally { ReleaseBrowser(panel.Players); }
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SharedTabSelectionPreservesThePreferredPlayerAcrossLanguages(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var root = (FrameworkElement)window.Content;
        model.SettingsMediaShortcutsExpanded = true;
        await Layout(window, 480, 750);
        var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<BrowserConnectionPanel>());
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        try
        {
            PrepareBrowser(panel.Players, theme == AppTheme.Dark ? "Edge" : "Chrome");
            panel.ShowConnection(BrowserConnection.Enabled, elevated: false);
            model.SettingsEditor.SettingsPreferredPlayerDraft = "site:music.youtube.com";
            model.SettingsEditor.UpdatePlayerOptions([new("site:music.youtube.com", "music.youtube.com")]);
            var media = Assert.Single(WpfVisualTree.Descendants(root).OfType<Expander>(), group => group.Name == "MediaShortcutsExpander");
            foreach (LanguageOption language in LocalizationService.Languages)
            {
                if (language.Code == "System") continue;
                model.SettingsLanguageDraft = language.Code;
                await Layout(window, 480, 840);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + media.TranslatePoint(new Point(), viewer).Y - 8);
                await Layout(window, 480, 840);
                CheckBrowser(panel.Players);
                Assert.Equal(Visibility.Visible, panel.Connection.Visibility);
                Assert.Equal(Visibility.Visible, panel.Connected.Visibility);
                AssertVisible(media, viewer);
                Capture(root, $"settings-{theme}-{language.Code}", 480, 840);
                await Layout(window, 414, 600);
                CheckBrowser(panel.Players);
            }
            Assert.Equal("site:music.youtube.com", model.SettingsEditor.SettingsPreferredPlayerDraft);
            BrowserHub.SetPreview(BrowserHub.Tabs[1]);
            panel.Players.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(-1, panel.Players.Targets.SelectedIndex);
            Assert.Equal(Visibility.Collapsed, panel.Players.MuteButton.Visibility);
            Assert.Equal(Visibility.Visible, panel.Players.Unavailable.Visibility);
            BrowserHub.SetPreview(BrowserHub.Tabs[0] with { Position = 15 });
            panel.Players.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(-1, panel.Players.Targets.SelectedIndex);
            panel.Players.Targets.SelectedIndex = 0;
            panel.Players.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(Visibility.Visible, panel.Players.MuteButton.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.Players.PlayerControls.Visibility);
            BrowserHub.SetPreview(BrowserHub.Tabs[0] with { Controls = BrowserControls.None, CanSeek = false, Volume = -1 });
            panel.Players.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.Equal(Visibility.Visible, panel.Players.PlayerControls.Visibility);
            Assert.DoesNotContain(" · ", panel.Players.PlayerControls.Text, StringComparison.Ordinal);
        }
        finally { ReleaseBrowser(panel.Players); }
    }, initialTab: 3);

    private static void CheckLinkBounds(BrowserConnectionPanel panel)
    {
        foreach (var link in new[] { panel.ChromiumLink, panel.FirefoxLink, panel.PrivacyLink })
        {
            Assert.Equal(Visibility.Visible, link.Visibility);
            var bounds = link.TransformToAncestor(panel.Connection).TransformBounds(new Rect(link.RenderSize));
            Assert.InRange(bounds.Right, 1, panel.Connection.ActualWidth + 1);
            Assert.InRange(bounds.Bottom, 1, panel.Connection.ActualHeight + 1);
            Assert.True(link.ActualWidth > 30);
            var hyperlink = Assert.Single(link.Inlines.OfType<Hyperlink>());
            Assert.Equal(new TextRange(hyperlink.ContentStart, hyperlink.ContentEnd).Text, new HyperlinkAutomationPeer(hyperlink).GetName());
        }
    }

    internal static void PrepareBrowser(BrowserPlayerPanel panel, string browser = "Floorp")
    {
        BrowserHub.SetPreview(new BrowserTab("fixture", "music.youtube.com", "Midnight City · M83", true, true, false, 84, 243, true, 1)
        {
            Browser = browser,
            Controls = BrowserControls.Playback | BrowserControls.Seek | BrowserControls.Previous | BrowserControls.Next,
        },
            new BrowserTab("second", "www.youtube.com", "Studio session", false, false, false, 10, 120, true, 1));
        BrowserHub.Pin = "fixture";
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        panel.Section.IsExpanded = true;
    }

    internal static void CheckBrowser(BrowserPlayerPanel panel)
    {
        Assert.Equal(2, panel.Targets.Items.Count);
        Assert.True(panel.Targets.ActualWidth > 100);
        Assert.True(panel.Section.ActualHeight > 60);
        Assert.Equal(Visibility.Visible, panel.PlayerControls.Visibility);
        Assert.Equal(4, panel.PlayerControls.Text.Split(" · ").Length);
        Assert.InRange(panel.PlayerControls.ActualWidth, 1, panel.ActualWidth + 1);
        Assert.Equal(Visibility.Visible, panel.PinBadge.Visibility);
        Assert.Equal(Visibility.Collapsed, panel.Active.Visibility);
        foreach (var button in new[] { panel.ClearButton, panel.MuteButton })
        {
            var bounds = button.TransformToAncestor(panel).TransformBounds(new Rect(button.RenderSize));
            Assert.InRange(bounds.Right, 1, panel.ActualWidth + 1);
            Assert.InRange(bounds.Bottom, 1, panel.ActualHeight + 1);
        }
        WpfVisualAssertions.NoBindingErrors(panel);
    }

    internal static void ReleaseBrowser(BrowserPlayerPanel panel)
    {
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        BrowserHub.Pin = null;
        BrowserHub.SetPreview();
    }
}
