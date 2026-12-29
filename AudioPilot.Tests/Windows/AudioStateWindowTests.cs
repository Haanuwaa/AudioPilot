using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class AudioStateWindowTests
{
    private static readonly bool[] AudioStateModes = [false, true];

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task AudioStateAndHistoryFitNarrowWindowsAndRefreshWhenEnabled(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                var trigger = new RoutineTrigger { AppPath = @"C:\Apps\Discord.exe", ApplicationMode = ApplicationTriggerMode.CaptureActive };
                string deviceName = locale == "ar" ? "سماعات Studio USB" : "Studio USB";
                var state = new AudioStateSnapshot(false, false, false, false,
                    [new("Studio", [trigger.FormatAutomaticSummary(language, true)!], true, [new RoutineOwnedLevel(42, .8f, .2f, null, null, 75m)], [new(42, true, deviceName)])]);
                AudioEdit[] edits = [new AudioEdit(AudioEditKind.Sessions, true, Levels: [new(42, "s", .8f, .2f), new(43, "b", .4f, .1f)], Source: AudioEditSource.Shortcut),
                        new AudioEdit(AudioEditKind.AppMute, true, Source: AudioEditSource.Mixer, Mutes: [new(42, "s", true, .2f)])];
                var window = new AudioStateWindow(language, () => state, () => edits, pid => pid == 42 ? "Spotify" : "Music",
                    _ => Task.FromResult(AudioUndoResult.Incomplete), null, false, null, id => id == "dac" ? deviceName : "Headphones",
                    new((_, _) => throw new InvalidOperationException("Routing must stay lazy."),
                        (_, _, _, _) => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException()));
                try
                {
                    var content = (FrameworkElement)window.Content;
                    Assert.Null(window.RoutingContent.Content);
                    var previousRows = window.Rows.ItemsSource;
                    window.Refresh.IsEnabled = false;
                    NavigationCommands.Refresh.Execute(null, window);
                    Assert.Same(previousRows, window.Rows.ItemsSource);
                    window.Refresh.IsEnabled = true;
                    NavigationCommands.Refresh.Execute(null, window);
                    Assert.NotSame(previousRows, window.Rows.ItemsSource);
                    foreach (bool history in AudioStateModes)
                    {
                        if (history) window.History.IsChecked = true;
                        Layout(window, 360, 400);
                        Assert.True(window.Rows.Items.Count >= 2);
                        if (history && locale == "ar")
                        {
                            var changes = window.Rows.Items.Cast<AudioStateRow>().ToArray();
                            Assert.EndsWith($"\u200E{edits[0].At:T}\u200F", changes[0].Title, StringComparison.Ordinal);
                            Assert.Contains("من 80% إلى 20%", changes[0].Detail, StringComparison.Ordinal);
                            Assert.Contains("من غير مكتوم إلى مكتوم", changes[1].Detail, StringComparison.Ordinal);
                        }
                        // Detached layouts can retain the previous view's automation children after ItemsSource changes.
                        var listPeer = UIElementAutomationPeer.CreatePeerForElement(window.Rows)!;
                        if (history) listPeer.ResetChildrenCache();
                        var rows = listPeer.GetChildren();
                        Assert.Equal(window.Rows.Items.Cast<AudioStateRow>().Select(row => row.Title), rows.Select(peer => peer.GetName()));
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        Assert.True(window.Scroller.ViewportHeight > 0);
                        WpfVisualAssertions.NoBindingErrors(content);
                        Layout(window, 524, 544);
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        Assert.Equal(0, window.Scroller.ScrollableHeight);
                        WpfVisualAssertions.NoBindingErrors(content);
                        Capture(content, $"{(history ? "undo" : "state")}-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    }
                    edits = [new AudioEdit(AudioEditKind.OutputMute, true, Source: AudioEditSource.Shortcut, Mutes: [new(0, "dac", true, .45f)]),
                        new AudioEdit(AudioEditKind.OutputVolume, true, Source: AudioEditSource.Shortcut, Levels: [new(0, "dac", .65f, .45f)])];
                    NavigationCommands.Refresh.Execute(null, window);
                    Layout(window, 494, 504);
                    Assert.Equal(0, window.Scroller.ScrollableWidth);
                    Capture(content, $"output-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    window.Result.Text = language["AudioState_MuteChanged"];
                    window.Result.Visibility = Visibility.Visible;
                    Layout(window, 360, 400);
                    Assert.True(window.Scroller.ViewportHeight > 0);
                    Assert.Equal(0, window.Scroller.ScrollableWidth);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"feedback-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
