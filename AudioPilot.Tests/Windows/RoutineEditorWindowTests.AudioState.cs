using System.Windows;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

public sealed partial class RoutineEditorWindowTests
{
    private static readonly bool[] AudioStateModes = [false, true];

    [Fact]
    public Task RoutineSectionKeysPreserveBindingsAndRespectRecordedShortcuts() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = new RoutineEditorViewModel([], [], preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                Layout(window, 700, 600);
                var tabs = new[] { window.ActionsSectionTab, window.TriggersSectionTab, window.ConditionsSectionTab };
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Tab)
                { RoutedEvent = Keyboard.KeyDownEvent, Source = window.ActionsSectionTab };
                Assert.True(SectionNavigation.Select(key, ModifierKeys.Control, tabs));
                Assert.True(model.IsTriggersSectionSelected);
                model.SelectedSection = RoutineEditorSection.Conditions;
                Assert.False(window.TriggersSectionTab.IsChecked);
                Assert.True(window.ConditionsSectionTab.IsChecked);
                Assert.False(SectionNavigation.Select(key, ModifierKeys.Control, tabs));
                Assert.True(model.IsConditionsSectionSelected);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task AudioStateLayout(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                var trigger = new RoutineTrigger { AppPath = @"C:\Apps\Discord.exe", ApplicationMode = ApplicationTriggerMode.CaptureActive };
                var state = new AudioStateSnapshot(false, false, false, false,
                    [new("Studio", [trigger.FormatAutomaticSummary(language, true)!], true, [new RoutineOwnedLevel(42, .8f, .2f, null, null, 75m)], [new(42, true, "Studio USB")])]);
                AudioEdit[] edits = [new AudioEdit(AudioEditKind.Sessions, true, Levels: [new(42, "s", .8f, .2f), new(43, "b", .4f, .1f)], Source: AudioEditSource.Shortcut),
                        new AudioEdit(AudioEditKind.AppMute, true, Source: AudioEditSource.Mixer, Mutes: [new(42, "s", true, .2f)])];
                var window = new AudioStateWindow(language, () => state, () => edits, pid => pid == 42 ? "Spotify" : "Music",
                    _ => Task.FromResult(AudioUndoResult.Incomplete), null, false, null, id => id == "dac" ? "Studio USB" : "Headphones");
                try
                {
                    var content = (FrameworkElement)window.Content;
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
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        Assert.True(window.Scroller.ViewportHeight > 0);
                        WpfVisualAssertions.NoBindingErrors(content);
                        Layout(window, 494, 504);
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        Assert.Equal(0, window.Scroller.ScrollableHeight);
                        WpfVisualAssertions.NoBindingErrors(content);
                        Capture(content, $"{(history ? "undo" : "state")}-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    }
                    edits = [new AudioEdit(AudioEditKind.OutputMute, true, Source: AudioEditSource.Shortcut, Mutes: [new(0, "dac", true, .45f)]),
                        new AudioEdit(AudioEditKind.Master, true, Source: AudioEditSource.Shortcut, Levels: [new(0, "dac", .65f, .45f)])];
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
