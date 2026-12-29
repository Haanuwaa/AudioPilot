using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using Microsoft.Xaml.Behaviors;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class NowPlayingTests
{
    [Theory]
    [InlineData("Example.Player_1234567890abc!App", "Example Player")]
    [InlineData("Example.Suite_1234567890abc!Radio", "Example Suite (Radio)")]
    [InlineData("site:music.example.org", "music.example.org")]
    [InlineData("Floorp;PrivateBrowsingAUMID", "Floorp")]
    [InlineData("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod", "Chrome (…jgod)")]
    [InlineData("MSEdge._crx_pjibgclleladliembfgfagdaldikeohf", "Microsoft Edge (…eohf)")]
    [InlineData("0123456789ABCDE", "Windows (…BCDE)")]
    [InlineData("1234567890ABCDEF", "Windows (…CDEF)")]
    public void PlayerLabelsDistinguishSourcesWithoutShowingRegistrationDetails(string id, string expected) =>
        Assert.Equal(expected, MediaPlayerOption.NameFor(id));

    [Fact]
    public Task ReadFailureKeepsActualPinAndDisablesStaleTransport() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            string? previous = BrowserHub.Pin;
            var window = new NowPlayingWindow(new LocalizationService("en"), () => default, () => 10);
            try
            {
                BrowserHub.Pin = "app:Studio.exe";
                window.Render(null);
                Assert.Equal(1, window.Players.SelectedIndex);
                Assert.False(window.Toggle.IsEnabled);
                window.Players.SelectedIndex = 0;
                Assert.Null(BrowserHub.Pin);
            }
            finally
            {
                window.Close();
                BrowserHub.Pin = previous;
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task ConsecutiveSelectionsBeforeRefreshHonorTheLastChoiceAndRespectExternalPins() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            string? previous = BrowserHub.Pin;
            var window = new NowPlayingWindow(new LocalizationService("en"), () => default, () => 10);
            try
            {
                BrowserHub.Pin = null;
                window.Render(new(BrowserHub.CapturePin().Revision, null,
                    [new("app:Studio.exe", "Studio"), new("app:Radio.exe", "Radio")], null));
                window.Players.SelectedIndex = 1;
                Assert.Equal("app:Studio.exe", BrowserHub.Pin);
                window.Players.SelectedIndex = 2;
                Assert.Equal("app:Radio.exe", BrowserHub.Pin);
                Assert.False(window.Toggle.IsEnabled);
                BrowserHub.Pin = "app:External.exe";
                window.Players.SelectedIndex = 0;
                Assert.Equal("app:External.exe", BrowserHub.Pin);
            }
            finally
            {
                window.Close();
                BrowserHub.Pin = previous;
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task DeactivationDuringCloseDoesNotCloseTwice() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var window = new NowPlayingWindow(new LocalizationService("en"), () => default, () => 10);
            int closed = 0;
            window.Closed += (_, _) => closed++;
            // WPF can deliver WM_ACTIVATE while destroying the active flyout.
            window.Closing += (_, _) => TestPrivateAccess.InvokeNonPublic(window, "OnDeactivated", EventArgs.Empty);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            window.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Equal(1, closed);
            return Task.CompletedTask;
        }));

    [Fact]
    public Task PinAndCancelledClosePreserveClickAwayDismissal() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var window = new NowPlayingWindow(new LocalizationService("en"), () => default, () => 10);
            int attempts = 0;
            int closed = 0;
            window.Closing += (_, e) => e.Cancel = ++attempts == 1;
            window.Closed += (_, _) => closed++;
            window.KeepOpen.IsChecked = true;
            TestPrivateAccess.InvokeNonPublic(window, "OnDeactivated", EventArgs.Empty);
            Assert.Equal(0, attempts);
            window.KeepOpen.IsChecked = false;
            TestPrivateAccess.InvokeNonPublic(window, "OnDeactivated", EventArgs.Empty);
            Assert.Equal(1, attempts);
            Assert.Equal(0, closed);
            TestPrivateAccess.InvokeNonPublic(window, "OnDeactivated", EventArgs.Empty);
            Assert.Equal(2, attempts);
            Assert.Equal(1, closed);
            return Task.CompletedTask;
        }));

    [Fact]
    public void PlayerChoicesExcludeAmbiguousAndPrivateIdsAndKeepExactCommandIdentity()
    {
        var choices = new List<PlayerChoice>();
        NowPlayingSource.AddWindowsChoices(choices,
            ["Floorp.exe", "floorp.exe", "0123456789ABCDEF;PrivateBrowsingAUMID", "MSEdge"],
            TestContext.Current.CancellationToken);
        var player = Assert.Single(choices);
        Assert.Equal("Microsoft Edge", player.Name);
        Assert.Equal("app:MSEdge", player.Id);
    }

    [Fact]
    public Task AutomaticPlayerAndPinnedPlayerUseTheSameFriendlyBrowserName() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Light, () =>
        {
            var window = new NowPlayingWindow(new LocalizationService("en"), () => default, () => 10);
            try
            {
                const string source = "app:0123456789ABCDEF";
                var card = new PlayerCard(source, "Example video", "Creator", true, BrowserControls.Playback, 0, 60);
                var view = new PlayerView(-1, null, [new(source, "Floorp")], card);
                window.Render(view);
                Assert.Equal(0, window.Players.SelectedIndex);
                Assert.Equal("Floorp", window.Players.Items[1].ToString());
                Assert.Equal("Creator · Floorp", window.Artist.Text);
                window.Render(view with { Pin = source.ToLowerInvariant(), Card = card with { Title = "" } });
                Assert.Equal(2, window.Players.Items.Count);
                Assert.Equal(1, window.Players.SelectedIndex);
                Assert.Equal("Floorp", window.Track.Text);
                Assert.Equal("Creator", window.Artist.Text);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CleanupClosesStandalonePanelWithoutQuickMixer(bool player) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(NowPlayingTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Application.Current.Dispatcher);
            var language = new LocalizationService("en");
            Window panel = player
                ? new NowPlayingWindow(language, () => default, () => 10)
                : new MixBalanceWindow(language, new Settings(), [], 0, (_, _) => Task.FromResult<string?>(null), _ => { });
            bool closed = false;
            panel.Closed += (_, _) => closed = true;
            try
            {
                TestPrivateAccess.SetField(harness.ViewModel, player ? "_nowPlaying" : "_balanceWindow", panel);
                await harness.ViewModel.CleanupAsync();
                Assert.True(closed);
            }
            finally { if (!closed) panel.Close(); }
        }));

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task PlayerPanelUsesAvailableControlsAndPreservesMissingPin(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages.Where(l => l.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                var window = new NowPlayingWindow(language, () => default, () => 10);
                try
                {
                    Layout(window, window.Width, window.Height);
                    Assert.Equal(language["NowPlaying_Loading"], window.Track.Text);
                    Assert.False(TrimmedTextPopupBehavior.IsTextTrimmed(window.Track), option.Code);

                    var card = new PlayerCard("app:Studio.exe", "Under the Stars", "The Sound Library", true,
                        BrowserControls.Playback | BrowserControls.Next | BrowserControls.Previous | BrowserControls.Seek, 91, 256);
                    var view = new PlayerView(-1, card.Source, [new(card.Source, "Studio")], card);
                    window.Render(view);
                    Layout(window, window.Width, window.Height);
                    Assert.Equal("1:31", window.Elapsed.Text);
                    Assert.Equal(language["Ui_Pause"], AutomationProperties.GetName(window.Toggle));
                    Assert.Equal(language["NowPlaying_KeepOpenDescription"], AutomationProperties.GetHelpText(window.KeepOpen));
                    var help = Assert.Single(Interaction.GetBehaviors(window.Toggle).OfType<HoverInfoPopupBehavior>());
                    Assert.Equal(language["Ui_Pause"], help.Text);
                    Assert.Equal(language["Overlay_NextTrack"], AutomationProperties.GetName(window.Next));
                    Assert.Equal(language["Overlay_SeekBackward"], AutomationProperties.GetName(window.Back));
                    Assert.Equal("Ctrl+P", AutomationProperties.GetAcceleratorKey(window.KeepOpen));
                    var viewport = Assert.IsType<ScrollViewer>(Assert.IsType<Border>(window.Content).Child);
                    Assert.Equal(0, viewport.ScrollableHeight);
                    Assert.True(window.Next.IsEnabled && window.Toggle.IsEnabled && window.Forward.IsEnabled);
                    Assert.Equal(1, window.Players.SelectedIndex);
                    WpfVisualAssertions.NoBindingErrors(window);
                    Capture((FrameworkElement)window.Content, $"now-playing-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    window.Render(view with { Card = card with { Playing = false, Duration = 0, Controls = BrowserControls.Playback, Title = new string('x', 500) } });
                    Layout(window, 320, 265);
                    Assert.Equal(language["NowPlaying_Play"], AutomationProperties.GetName(window.Toggle));
                    Assert.Equal(language["NowPlaying_Play"], help.Text);
                    Assert.False(window.Next.IsEnabled || window.Previous.IsEnabled || window.Back.IsEnabled);
                    Assert.True(window.Toggle.IsEnabled);
                    Assert.NotEqual(Visibility.Visible, window.Timeline.Visibility);
                    window.Render(view with { Card = card with { Title = "" } });
                    Assert.Equal(card.Artist, window.Artist.Text);
                    window.Render(view with { Card = card with { Title = "", Source = "tab", Artist = "example.org" } });
                    Assert.Equal("example.org", window.Track.Text);
                    Assert.Empty(window.Artist.Text);
                    window.Render(view with { Choices = [], Card = null });
                    Assert.False(window.Toggle.IsEnabled);
                    Assert.Equal(1, window.Players.SelectedIndex);
                    Assert.Equal(language["NowPlaying_Missing"], window.Track.Text);
                    Assert.Empty(window.Elapsed.Text);
                    Assert.Null(window.Cover.Source);
                    window.Render(view);
                    window.Players.SelectedIndex = 0;
                    Assert.False(window.Toggle.IsEnabled || window.Next.IsEnabled);
                    Assert.Equal(language["NowPlaying_Loading"], window.Track.Text);
                    // Revision -1 is stale. The next player refresh must not hide the failed selection.
                    Assert.Equal(language["NowPlaying_Failed"], window.Feedback.Text);
                    window.Render(view);
                    Assert.Equal(language["NowPlaying_Failed"], window.Feedback.Text);
                    Assert.Equal(1, window.Players.SelectedIndex);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public async Task MissingTabAndStalePinNeverFallThroughToWindows()
    {
        var tab = new BrowserTab("not-a-session", "example.org", "Live", true, true, false, 0, 0, false, -1);
        Assert.Equal(BrowserControls.None, NowPlayingSource.FromTab(tab).Controls);
        var card = NowPlayingSource.FromTab(tab with { Controls = BrowserControls.Playback });
        var view = new PlayerView(-1, tab.Id, [], card);
        var source = new NowPlayingSource();
        Assert.False(await source.SendAsync(view, BrowserControls.Playback, 0, TestContext.Current.CancellationToken));
        Assert.False(await source.SendAsync(view with { Revision = BrowserHub.CapturePin().Revision },
            BrowserControls.Playback, 0, TestContext.Current.CancellationToken));
    }
}
