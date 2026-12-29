using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

public sealed partial class QuickMixerTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SavedGroupsShowUnavailableMembersAndKeepTheirIdentitiesOnRename(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(theme, async () =>
        {
            const string player = @"C:\Audio\Player.exe";
            const string game = @"C:\Games\Rally.exe";
            const string chat = "Studio.Chat_abc123!Chat";
            var group = new SpecificAppHotkeys("Game night", "Ctrl+F22", Members: [player, game, chat]);
            foreach (var language in LocalizationService.Languages.Where(static option => option.Code != "System"))
            {
                var locale = new LocalizationService(language.Code);
                SpecificAppHotkeys? saved = null;
                var window = new AppGroupWindow(locale, [group], [player, game, game.ToUpperInvariant(), @"C:\Browser\Browser.exe"],
                    [with(StringComparer.OrdinalIgnoreCase)], (_, update) =>
                    {
                        saved = update;
                        return Task.FromResult<string?>(null);
                    }, static _ => Task.FromResult(false));
                try
                {
                    var root = (FrameworkElement)window.Content;
                    WpfWindowLayout.Layout(window, 530, 540);
                    await Dispatcher.Yield(DispatcherPriority.DataBind);
                    WpfWindowLayout.Layout(window, 530, 540);
                    Assert.Equal(locale.FormatKey("Groups_Available", 2, 3), window.Available.Text);
                    Assert.Equal(4, window.Choices.Items.Count);
                    WpfVisualAssertions.RowNames(window.Choices, locale["Ui_Application"]);
                    Assert.True(window.Recall.IsEnabled);
                    var checks = WpfVisualTree.Descendants(root).OfType<CheckBox>().ToList();
                    Assert.NotEmpty(checks);
                    var unavailable = Assert.Single(checks, box => AutomationProperties.GetHelpText(box) == chat);
                    Assert.Equal(locale["Tray_Unavailable"], AutomationProperties.GetItemStatus(unavailable));
                    Assert.All(checks.Where(box => box != unavailable), box => Assert.True(string.IsNullOrEmpty(AutomationProperties.GetItemStatus(box))));
                    Assert.All(checks, box => Assert.Same(root.FindResource(typeof(CheckBox)), box.Style));
                    Assert.False(window.Save.IsEnabled);
                    WpfWindowLayout.Capture(root, $"groups-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    // UI Automation can toggle the check state without raising Button.Click.
                    var member = checks.First(box => box.IsChecked == true);
                    member.IsChecked = false;
                    Assert.True(window.Save.IsEnabled);
                    Assert.False(window.Recall.IsEnabled);
                    member.IsChecked = true;
                    Assert.False(window.Save.IsEnabled);
                    Assert.True(window.Recall.IsEnabled);
                    window.GroupName.Text = "Evening 🎧";
                    Assert.False(window.Recall.IsEnabled);
                    window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.NotNull(saved);
                    Assert.Equal("Evening 🎧", saved.Target);
                    Assert.Same(window.Recall, FocusManager.GetFocusedElement(window));
                    Assert.Equal("Ctrl+F22", saved.Up);
                    Assert.Contains(chat, saved.Members!.Value);
                    Assert.Equal(3, saved.Members.Value.Length);

                    // Small client area, wrapped footer and a long translated validation error.
                    window.GroupName.Text = "";
                    window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(locale["Groups_Invalid"], window.Error.Text);
                    WpfWindowLayout.Layout(window, 380, 370);
                    Assert.True(window.AppScroll.ViewportHeight >= 60);
                    Assert.True(window.AppScroll.ScrollableHeight > 0);
                    WpfWindowLayout.AssertFieldsWithin(window.Editor, window.AppScroll);
                    window.AppScroll.ScrollToEnd();
                    WpfWindowLayout.Layout(window, 380, 370);
                    Assert.True(window.AppScroll.VerticalOffset > 0);
                    WpfVisualAssertions.NoBindingErrors(window);
                }
                finally { window.Close(); }
            }
        }));

    [Fact]
    public Task QuickMixerHandsBothSelectedAppsToBalanceBeforeDismissing() => WithWindow(async (window, mixer, _) =>
    {
        var a = new AudioSessionItem("Chat", 50, false, false, processId: 11);
        var b = new AudioSessionItem("Game", 50, false, false, processId: 12);
        await AddAsync(mixer, a, b);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        foreach (var row in page.Rows) row.SelectApplicationCommand.Execute(null);
        AudioSessionItem[]? received = null;
        window.OpenMixBalance = selection => received = selection;
        TestPrivateAccess.InvokeNonPublic(window, "OnMixBalance", window.MixerOptionsMenu, new RoutedEventArgs());
        Assert.NotNull(received);
        Assert.Equal(2, received.Length);
        Assert.Contains(a, received);
        Assert.Contains(b, received);
        Assert.True(TestPrivateAccess.GetField<bool>(window, "_closed"));
    });

    [Fact]
    public Task GroupDraftsSurviveSwitchingThroughNewAndKeepUncheckedOfflineChoices() =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, () =>
        {
            const string a = @"C:\Apps\Chat.exe", b = @"C:\Apps\Game.exe";
            var group = new SpecificAppHotkeys("Saved", Members: [a, b]);
            var window = new AppGroupWindow(LocalizationService.English, [group], [a], [with(StringComparer.OrdinalIgnoreCase)],
                (_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
            try
            {
                window.GroupName.Text = "Renamed";
                Offline().IsChecked = false;
                window.Saved.SelectedIndex = -1;
                window.GroupName.Text = "New draft";
                window.Saved.SelectedIndex = 0;
                Assert.Equal("Renamed", window.GroupName.Text);
                Assert.False(Offline().IsChecked);
                Assert.False(window.Recall.IsEnabled);
                window.Saved.SelectedIndex = -1;
                Assert.Equal("New draft", window.GroupName.Text);
                Assert.Equal("Saved", group.Target);
            }
            finally { window.Close(); }
            return Task.CompletedTask;

            CheckBox Offline()
            {
                WpfWindowLayout.Layout(window, 530, 540);
                return Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<CheckBox>(),
                    box => AutomationProperties.GetHelpText(box) == b);
            }
        }));

    [Fact]
    public Task GroupActionsKeepFocusOnAvailableControlsWhenAllMembersAreOffline() =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, async () =>
        {
            var group = new SpecificAppHotkeys("Saved", Members: [@"C:\Audio\A.exe", @"C:\Audio\B.exe"]);
            TaskCompletionSource<string?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new AppGroupWindow(LocalizationService.English, [group], [],
                [with(StringComparer.OrdinalIgnoreCase)], (_, _) => pending.Task, static _ => Task.FromResult(false));
            try
            {
                WpfWindowLayout.Layout(window, 530, 540);
                window.GroupName.Text = "Renamed";
                FocusManager.SetFocusedElement(window, window.Save);
                window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WpfWindowLayout.CompleteAndWaitForEnabledAsync(window.Save, () => pending.SetResult("Repair_Stale"));
                Assert.Same(window.Save, FocusManager.GetFocusedElement(window));
                Assert.Equal(LocalizationService.English["Repair_Stale"], window.Error.Text);
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WpfWindowLayout.CompleteAndWaitForEnabledAsync(window.Delete, () => pending.SetResult(null));
                Assert.Empty(window.Error.Text);
                Assert.False(window.Recall.IsEnabled);
                Assert.Same(window.Saved, FocusManager.GetFocusedElement(window));
                window.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotEmpty(window.Error.Text);
                window.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.Saved.IsEnabled);
                Assert.Same(window.GroupName, FocusManager.GetFocusedElement(window));
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task LongGroupListsRecycleRowsWithoutMovingChecksBetweenApplications() =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, () =>
        {
            var apps = Enumerable.Range(0, 256).Select(i => @$"C:\Apps\Player{i:000}.exe").ToArray();
            var group = new SpecificAppHotkeys("Games", Members: [apps[0], apps[1]]);
            SpecificAppHotkeys? saved = null;
            var window = new AppGroupWindow(LocalizationService.English, [group], apps,
                [with(StringComparer.OrdinalIgnoreCase)], (_, next) =>
                {
                    saved = next;
                    return Task.FromResult<string?>(null);
                }, static _ => Task.FromResult(false));
            try
            {
                void Layout()
                {
                    WpfWindowLayout.Layout(window, 396, 410);
                    WpfWindowLayout.Layout(window, 396, 410);
                }
                List<CheckBox> Checkboxes() => [.. WpfVisualTree.Descendants(window.Choices).OfType<CheckBox>()];
                Layout();
                Assert.Equal(256, window.Choices.Items.Count);
                Assert.InRange(Checkboxes().Count, 2, 32);
                Assert.Equal(2, Checkboxes().Count(box => box.IsChecked == true));
                window.AppScroll.ScrollToEnd();
                Layout();
                Assert.InRange(Checkboxes().Count, 2, 32);
                Assert.All(Checkboxes(), box => Assert.False(box.IsChecked));
                var last = Assert.Single(Checkboxes(), box =>
                    System.Windows.Automation.AutomationProperties.GetHelpText(box) == apps[^1]);
                last.IsChecked = true;
                window.AppScroll.ScrollToHome();
                Layout();
                Assert.Equal(2, Checkboxes().Count(box => box.IsChecked == true));
                window.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotNull(saved);
                Assert.Equal<string>([apps[0], apps[1], apps[^1]], saved.Members!.Value);
                Assert.False(window.Save.IsEnabled);
                WpfVisualAssertions.NoBindingErrors(window);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public async Task CachedChoiceListsDoNotRetainAClosedGroupEditor()
    {
        List<object> cachedLists = [];
        WeakReference? closed = null;
        await SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, () =>
        {
            string[] apps = [@"C:\Music.exe", @"C:\Game.exe", @"C:\Chat.exe"];
            var window = new AppGroupWindow(LocalizationService.English,
                [new("Games", Members: [apps[1], apps[2]]), new("Music", Members: [apps[0], apps[2]])],
                apps, [with(StringComparer.OrdinalIgnoreCase)], (_, _) => Task.FromResult<string?>(null), _ => Task.FromResult(true));
            try
            {
                WpfWindowLayout.Layout(window, 530, 540);
                cachedLists.Add(window.Choices.ItemsSource);
                window.Saved.SelectedIndex = 1;
                cachedLists.Add(window.Choices.ItemsSource);
                Assert.NotSame(cachedLists[0], cachedLists[1]);
                closed = new WeakReference(window);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
        for (int i = 0; i < 3; i++)
        {
            await SharedStaDispatcherHost.RunAsync(async () => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle));
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.NotNull(closed);
        Assert.False(closed.IsAlive);
        GC.KeepAlive(cachedLists);
    }

    [Fact]
    public Task SavedGroupRecallIsLocalToEachMixerAndNeverWritesOrSelectsLaterLaunches() =>
        SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var fixture = new MixerTestFixture();
            var mixer = fixture.Mixer;
            var first = new AudioSessionItem("Player", 80, false, false, processId: 41, isMuted: true);
            var second = new AudioSessionItem("Game", 30, false, false, processId: 42);
            var third = new AudioSessionItem("Chat", 55, false, false, processId: 43);
            var master = new AudioSessionItem("Master", 60, true, false);
            var mic = new AudioSessionItem("Mic", 35, false, true);
            var sounds = new AudioSessionItem("System", 42, false, false, isSystemSounds: true);
            var later = new AudioSessionItem("Game", 75, false, false, processId: 44);
            await AddAsync(mixer, first, second, third, master, mic, sounds);
            using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
            Assert.True(mixer.RecallGroup(new HashSet<AudioSessionItem> { first, third, master, mic, sounds }));
            Assert.True(page.RecallGroup(new HashSet<AudioSessionItem> { first, second, later, master, sounds }));
            Assert.Equal(2, mixer.SelectedApplicationCount);
            Assert.Equal(2, page.SelectedApplicationCount);
            Assert.False(second.IsGroupSelected);
            Assert.True(third.IsGroupSelected);
            Assert.False(master.IsGroupSelected || mic.IsGroupSelected || sounds.IsGroupSelected);
            Assert.Equal(80, first.Volume);
            Assert.Equal(30, second.Volume);
            Assert.True(first.IsMuted);
            Assert.False(second.IsMuted);
            Assert.False(page.RecallGroup(new HashSet<AudioSessionItem> { later }));
            Assert.Equal(2, page.SelectedApplicationCount);
            await AddAsync(mixer, later);
            page.Synchronize();
            Assert.False(page.Rows.Single(row => row.Source == later).IsGroupSelected);
            Assert.Equal(75, later.Volume);
            var anchor = page.Rows.Single(row => row.Source == first);
            anchor.ToggleMuteCommand.Execute(null);
            Assert.True(first.IsMuted && second.IsMuted);
            Assert.False(third.IsMuted);
            anchor.BeginVolumeEdit();
            anchor.Volume = 90;
            anchor.EndVolumeEdit();
            Assert.Equal(40, second.Volume);
            Assert.Equal(55, third.Volume);
            mixer.ClearApplicationSelection();
            Assert.Equal(2, page.SelectedApplicationCount);
        });
}
