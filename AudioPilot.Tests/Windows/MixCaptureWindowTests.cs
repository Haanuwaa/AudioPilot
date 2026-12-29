using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class MixCaptureWindowTests
{
    [Fact]
    public Task MixIconsUseVerifiedIdentitiesAndReleaseTheReaderOnClose() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var language = LocalizationService.English;
            var snapshot = new RoutineMixSnapshot(
            [
                new(@"C:\Apps\First.exe", 50, true) { IconSource = (42, 500) },
                new(@"C:\Apps\Second.exe", 75, false) { IconSource = (43, 600) },
            ], false);
            var selection = new RoutineMixSelection(snapshot, null, language);
            var icon = new DrawingImage();
            icon.Freeze();
            var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            selection.Apps[0].PropertyChanged += (_, _) => painted.TrySetResult();
            var window = new MixCaptureWindow(language);
            MixerAppIconProvider provider;
            try
            {
                window.ShowSelection(selection, (pid, started) => pid == 42 && started == 500 ? icon : null);
                provider = TestPrivateAccess.GetField<MixerAppIconProvider>(window, "_icons");
                await painted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Same(icon, selection.Apps[0].Icon);
                Assert.Null(selection.Apps[1].Icon);
                Assert.Equal(2, selection.AppCount);
            }
            finally { window.Close(); }
            await provider.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task MixCaptureWindowSupportsLocalizedNarrowAndExpandedStates(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                var mix = new RoutineMixSnapshot(
                [
                    new(@"C:\Apps\Discord.exe", 80m, false),
                    new(@"C:\Apps\Firefox.exe", null, false) { OutputSkipped = true },
                    new(@"C:\Apps\Music.exe", 35.5m, false) { Output = new() { Id = "usb", Name = "Headphones (Studio USB Audio)" } },
                    new(@"C:\Apps\Studio.exe", 60m, true),
                ], false);
                var setup = new RoutineAudioSetupSnapshot("o", "Studio USB", null, "i", "USB Audio", null,
                    "co", "Office Headset", null, "ci", "USB Boom", null, 56m, 38m, RoutineMuteAction.Mute, RoutineMuteAction.Unmute);
                var selection = new RoutineMixSelection(mix, setup, language);
                var window = new MixCaptureWindow(language);
                try
                {
                    var content = (FrameworkElement)window.Content;
                    window.ShowSelection(selection);
                    Layout(window, 538, 513);
                    Assert.True(window.Review.IsEnabled);
                    Assert.False(window.DevicesExpander.IsExpanded);
                    AssertFieldsWithin((FrameworkElement)window.Options.Content, window.Options);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"mix-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    selection.ToggleApps();
                    window.DevicesExpander.IsExpanded = true;
                    Layout(window, 376, 420);
                    var lists = WpfVisualTree.Descendants(content).OfType<ItemsControl>().ToList();
                    WpfVisualAssertions.RowNames(Assert.Single(lists, list => list.ItemsSource == selection.Devices), language["Ui_AudioDevice"]);
                    WpfVisualAssertions.RowNames(Assert.Single(lists, list => list.ItemsSource == selection.Apps), language["Ui_Application"]);
                    Assert.False(window.Review.IsEnabled);
                    AssertFieldsWithin((FrameworkElement)window.Options.Content, window.Options);
                    selection.Devices[0].Selected = true;
                    Layout(window, 376, 420);
                    Assert.True(window.Review.IsEnabled);
                    Assert.True(window.Options.ScrollableHeight > 0);
                    Assert.True(window.Count.ActualHeight < 28);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"mix-devices-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
