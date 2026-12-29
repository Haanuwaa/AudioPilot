using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class MixBalanceWindowTests
{
    [Fact]
    public Task SelectionIsAnAllOrNothingDraftAndNeverOverridesASavedPair() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Light, () =>
        {
            const string a = @"C:\Apps\Chat.exe", b = @"C:\Apps\Game.exe";
            var settings = new Settings();
            Verify((b, a), 1, 0, false);
            Verify((b, b), -1, -1, false);
            Verify((b, null), -1, -1, false);
            Verify((b, @"C:\Apps\Gone.exe"), -1, -1, false);
            settings.Hotkeys.Volume.MixBalance = new(a, b);
            Verify((b, a), 0, 1, true);
            return Task.CompletedTask;

            void Verify((string?, string?) selection, int first, int second, bool saved)
            {
                var window = new MixBalanceWindow(LocalizationService.English, settings, [a, b], 0,
                    (_, _) => throw new InvalidOperationException(), _ => Assert.Fail("Changed audio"), selection: selection);
                try
                {
                    Assert.Equal(first, window.First.SelectedIndex);
                    Assert.Equal(second, window.Second.SelectedIndex);
                    Assert.Equal(!saved && first >= 0, window.Save.IsEnabled);
                    Assert.Equal(saved, window.Balance.IsEnabled);
                }
                finally { window.Close(); }
            }
        }));

    [Fact]
    public Task SavingAPairEnablesTheSliderAndShowsRegistrationWarningsImmediately() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var language = new LocalizationService("en");
            var window = new MixBalanceWindow(language, new Settings(), [@"C:\Apps\Game.exe", @"C:\Apps\Chat.exe"],
                0, (_, _) => Task.FromResult<string?>(null), _ => { }, (capture, direction) =>
                {
                    if (direction == -1 && capture.HasMainInput)
                        capture.SetRegistrationWarning(HotkeyWarningKind.ExternalConflict, "In use");
                });
            try
            {
                Layout(window, window.Width, window.Height);
                window.First.SelectedIndex = 0;
                window.Second.SelectedIndex = 1;
                window.FavorLeft.Hotkey!.LoadFromString("Ctrl+Alt+Q");
                Assert.True(window.Save.IsEnabled);
                // Offscreen layout has no Window template. Model inherited disabling
                // during persistence on the parent of the slider instead.
                window.Body.IsEnabled = false;
                window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Body.IsEnabled = true;
                Assert.True(window.Balance.IsEnabled);
                Assert.Equal(1, window.Balance.Opacity);
                Assert.Equal(language["Diag_RoutineShortcutWarning"], window.Status.Text);
                window.Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(window.First, FocusManager.GetFocusedElement(window));
                window.First.SelectedIndex = 0;
                window.Second.SelectedIndex = 1;
                window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(window.Balance, FocusManager.GetFocusedElement(window));
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task SavedBalanceShortcutConflictsRemainVisibleUntilEdited() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var language = new LocalizationService("en");
            var settings = new Settings();
            settings.Hotkeys.Volume.MixBalance = new(@"C:\Games\Racer.exe", @"C:\Apps\Chat.exe", FavorLeft: "Ctrl+Alt+Q");
            var window = new MixBalanceWindow(language, settings, [], 0, (_, _) => Task.FromResult<string?>(null), _ => { },
                (capture, direction) =>
                {
                    if (direction == -1 && capture.ToHotkeyString() == "Ctrl+Alt+Q")
                        capture.SetRegistrationWarning(HotkeyWarningKind.ExternalConflict, "In use");
                    else capture.ClearRegistrationWarning();
                });
            try
            {
                Assert.Equal(language["Diag_RoutineShortcutWarning"], window.Status.Text);
                Assert.Equal(HotkeyWarningKind.ExternalConflict, window.FavorLeft.Hotkey!.WarningKind);
                Assert.Equal(HotkeyWarningKind.None, window.FavorRight.Hotkey!.WarningKind);
                Assert.True(window.Balance.IsEnabled);
                window.FavorLeft.Hotkey.Reset();
                Assert.True(window.Save.IsEnabled);
                Assert.Equal(language["Balance_Save"], window.Status.Text);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task BalanceAndShortcutsFitAllLanguages(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages.Where(l => l.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                var empty = new MixBalanceWindow(language, new Settings(), [], 0, (_, _) => Task.FromResult<string?>(null), _ => { });
                try
                {
                    // Reserve the title bar and resize borders when measuring the client area.
                    Layout(empty, empty.Width - 16, empty.Height - 44);
                    Assert.Equal(language["Groups_Empty"], empty.Status.Text);
                    Assert.Equal(0, empty.Scroller.ScrollableHeight);
                    Assert.Equal(empty.Status.Text, AutomationProperties.GetHelpText(empty.First));
                    Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(empty.Second)));
                }
                finally { empty.Close(); }

                var settings = new Settings();
                const string game = @"C:\Games\Racer.exe";
                const string chat = @"C:\Apps\Discord.exe";
                var group = new SpecificAppHotkeys("Games", Members: [game, @"C:\Games\Rally.exe"]);
                settings.Hotkeys.Volume.SpecificApps = [group];
                settings.Hotkeys.Volume.MixBalance = new("id:" + group.GroupId, chat);
                var writes = new List<int>();
                var window = new MixBalanceWindow(language, settings, [game, chat], -30, (_, _) => Task.FromResult<string?>(null), writes.Add);
                try
                {
                    Layout(window, window.Width, window.Height);
                    Assert.True(window.Balance.IsEnabled);
                    Assert.Contains("70", window.Status.Text);
                    Assert.Equal(FlowDirection.LeftToRight, window.Amount.FlowDirection);
                    Assert.Equal("← 30%", window.Amount.Text);
                    Assert.True(window.Matches(settings.Hotkeys.Volume));
                    Assert.False(window.Matches(new HotkeysVolumeSettings { MixBalance = settings.Hotkeys.Volume.MixBalance }));
                    Assert.True(window.Center.IsEnabled);
                    Assert.False(window.Save.IsEnabled);
                    Assert.Empty(writes);
                    WpfVisualAssertions.NoBindingErrors(window);
                    Capture((FrameworkElement)window.Content, $"balance-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    window.Shortcuts.IsExpanded = true;
                    Layout(window, window.Width, 600);
                    Capture((FrameworkElement)window.Content, $"balance-shortcuts-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    Assert.True(string.IsNullOrEmpty(AutomationProperties.GetHelpText(window.First)));
                    window.Balance.Value = 42;
                    Assert.Equal([42], writes);
                    window.SyncStoppedBalance();
                    Assert.False(window.Center.IsEnabled);
                    Assert.Equal(language["Balance_Changed"], window.Status.Text);
                    window.UpdateOffset(0, "failed");
                    window.SyncStoppedBalance();
                    Assert.Equal(language["Balance_Unavailable"], window.Status.Text);
                    window.UpdateOffset(0, "changed");
                    Assert.False(window.Center.IsEnabled);
                    Assert.Equal(language["Balance_Changed"], window.Status.Text);
                    window.Second.SelectedIndex = 2;
                    Assert.False(window.Balance.IsEnabled || window.Save.IsEnabled);
                    window.First.SelectedIndex = 1;
                    Assert.True(window.Save.IsEnabled);
                    Layout(window, 380, 340);
                    WpfVisualAssertions.NoBindingErrors(window);
                    Assert.Equal([42], writes);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
