using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed partial class QuickMixerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FlyoutDeactivationDuringCloseDoesNotCloseTwice(bool mixer) =>
        WithWindow((mixerWindow, _, locale) =>
        {
            Window window = mixer ? mixerWindow : new QuickDevicePickerWindow(
                _ => Task.FromResult(new QuickDevicePickerSnapshot([])), _ => Task.FromResult(false), 0, localization: locale);
            TestPrivateAccess.SetField(window, "_ready", true);
            int closed = 0;
            window.Closing += (_, _) => TestPrivateAccess.InvokeNonPublic(window, "OnDeactivated", EventArgs.Empty);
            window.Closed += (_, _) => closed++;
            window.Close();
            Assert.Equal(1, closed);
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GuardedFlyout_LosingForegroundDuringLoadClosesBeforeReveal(bool mixer)
    {
        using var workspace = new TestSettingsWorkspace(nameof(GuardedFlyout_LosingForegroundDuringLoadClosesBeforeReveal));
        using var logger = Logger.CreateInMemoryForTests();
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new QuickPanelLayoutStore(Path.Combine(workspace.PrimaryDir, QuickPanelLayoutStore.FileName), logger);
        TestPrivateAccess.SetField(store, "_load", loaded.Task);
        bool originalForeground = true;
        bool CanPresent() => originalForeground;
        await WithWindow(async (mixerWindow, _, locale) =>
        {
            Window window = mixer ? mixerWindow : new QuickDevicePickerWindow(
                _ => throw new InvalidOperationException("The stale flyout must not read devices."),
                _ => Task.FromResult(false), 0, localization: locale, layouts: store, canPresent: CanPresent);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                Assert.False(window.ShowActivated);
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.False(closed.Task.IsCompleted);
                originalForeground = false;
                loaded.SetResult();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                Assert.Equal(0d, window.Opacity);
            }
            finally
            {
                loaded.TrySetResult();
                if (!closed.Task.IsCompleted) window.Close();
            }
        }, layouts: store, canPresent: CanPresent);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ResetPreferences_RequiresConfirmationAndPreservesSavedGeometry(bool pinned, bool confirm)
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var logger = Logger.CreateInMemoryForTests();
        string path = Path.Combine(workspace.PrimaryDir, QuickPanelLayoutStore.FileName);
        var store = new QuickPanelLayoutStore(path, logger);
        var originalLayout = new QuickPanelLayout(pinned, true, new(100, 100, 560, 500, 96, false));
        var pickerLayout = new QuickPanelLayout(true, false, null);
        string pin = new('A', 64);
        var originalPreferences = new QuickMixerPreferences(true, [pin]);
        await store.SaveAsync(QuickPanelKind.DevicePicker, pickerLayout);
        await store.SaveMixerPreferencesAsync(originalPreferences, originalLayout);
        var decision = new TaskCompletionSource<AppDialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialogs = new RecordingAppDialogService { PendingConfirmation = decision.Task };

        await WithWindow(async (window, mixer, locale) =>
        {
            var controller = TestPrivateAccess.GetField<QuickPanelWindowController>(window, "_layout");
            await controller.PrepareAsync();
            TestPrivateAccess.SetField(window, "_ready", true);
            TestPrivateAccess.SetField(window, "_preferences", originalPreferences);
            TestPrivateAccess.InvokeNonPublic(window, "UpdateSortMenu");
            var app = new AudioSessionItem("Player", 40, false, false, processId: 42) { MixerPinKey = pin };
            await AddAsync(mixer, app);
            using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher, originalPreferences);
            TestPrivateAccess.GetField<Dictionary<AudioMixerMode, QuickMixerPage>>(window, "_pages").Add(AudioMixerMode.Output, page);
            BindPage(window, page);

            Task reset = TestPrivateAccess.InvokeNonPublicTask(window, "ResetMixerPreferencesAsync");
            TestPrivateAccess.InvokeNonPublic(window, "OnWindowDeactivated", null, EventArgs.Empty);
            Assert.False(TestPrivateAccess.GetField<bool>(window, "_closed"));
            Assert.True(Assert.Single(page.Rows).IsPinnedApp);
            Assert.False(reset.IsCompleted);
            decision.SetResult(confirm ? AppDialogResult.Confirmed : AppDialogResult.Declined);
            await reset;

            var request = Assert.Single(dialogs.Requests);
            Assert.Same(window, request.Owner);
            Assert.Equal(AppDialogResult.Declined, Assert.Single(request.Actions, action => action.IsDefault).Result);
            Assert.Equal("Reset preferences?", request.Localize(locale).Caption);
            Assert.Equal(pinned && !confirm, window.IsPinned);
            Assert.Equal(!confirm, window.AlwaysOnTopItem.IsChecked);
            Assert.Equal(confirm, window.SortByNameItem.IsChecked);
            Assert.Equal(!confirm, Assert.Single(page.Rows).IsPinnedApp);
            Assert.Equal(40, app.Volume);
        }, layouts: store, dialogs: dialogs);

        await store.FlushAsync();
        var reopened = new QuickPanelLayoutStore(path, logger);
        CancellationToken token = TestContext.Current.CancellationToken;
        var savedLayout = await reopened.LoadAsync(QuickPanelKind.Mixer, token);
        Assert.Equal(confirm ? originalLayout with { Pinned = false, AlwaysOnTop = false } : originalLayout, savedLayout);
        Assert.Equal(pickerLayout, await reopened.LoadAsync(QuickPanelKind.DevicePicker, token));
        var savedPreferences = await reopened.LoadMixerPreferencesAsync(token);
        Assert.Equal(!confirm, savedPreferences.PlayingFirst);
        if (confirm) Assert.Empty(savedPreferences.PinnedApps);
        else Assert.Equal(pin, Assert.Single(savedPreferences.PinnedApps));
    }

    [Fact]
    public Task SessionReplacementKeepsPlaybackOrderUntilGraceExpires_AndIgnoresOldEndpointSamples() => WithWindow(async (window, mixer, _) =>
    {
        using var clock = new ManualTimeProvider();
        var idle = new AudioSessionItem("Alpha", 50, false, false, processId: 41);
        var playing = new AudioSessionItem("Zed", 50, false, false, processId: 42, sessionInstanceId: "old", endpointId: "out");
        await AddAsync(mixer, idle, playing);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher, new(true, []), timeProvider: clock);
        BindPage(window, page);
        var row = page.Rows[^1];
        Observe("old", "out");
        Assert.Same(row, page.Rows[0]);

        playing.UpdateRoutingMetadataFromSystem("player", "new", "replacement-out");
        clock.Advance(TimeSpan.FromSeconds(1));
        Observe("old", "out");
        Assert.Same(row, page.Rows[0]);
        clock.Advance(TimeSpan.FromSeconds(1));
        Observe("old", "out");
        Assert.Same(row, page.Rows[^1]);
        Observe("new", "replacement-out");
        Assert.Same(row, page.Rows[0]);

        void Observe(string session, string endpoint)
        {
            var reading = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, endpoint, session, playing.ProcessId), .4f);
            page.UpdatePlaybackOrder(new(1, clock.GetTimestamp(), new([reading], AudioMeterModes.Output), TimeSpan.Zero, 0, false));
            page.ApplyPendingOrder();
        }
    });

    [Fact]
    public Task PlayingFirst_TracksOffscreenAudioAndDefersMovesWithoutLosingSelection() => WithWindow(async (window, mixer, locale) =>
    {
        using var clock = new ManualTimeProvider();
        var output = new AudioSessionItem("Output Volume", 80, isOutputEndpoint: true, isInputEndpoint: false);
        var sounds = new AudioSessionItem("System Sounds", 50, false, false, isSystemSounds: true);
        var apps = Enumerable.Range(1, 64).Select(index => new AudioSessionItem($"App {index:D2}", 50, false, false,
            processId: (uint)index, sessionInstanceId: $"session-{index}", endpointId: "output")).ToArray();
        await AddAsync(mixer, [output, sounds, .. apps]);
        DependencyObject? pointer = null, focus = null;
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher,
            isOrderHeld: () => TestPrivateAccess.InvokeNonPublic<bool>(window, "IsOrderHeldForInput", pointer, focus), timeProvider: clock);
        TestPrivateAccess.GetField<Dictionary<AudioMixerMode, QuickMixerPage>>(window, "_pages").Add(AudioMixerMode.Output, page);
        BindPage(window, page);
        var content = (FrameworkElement)window.Content;
        Layout(content);
        var player = page.Rows[^1];
        Assert.Null(window.SessionList.ItemContainerGenerator.ContainerFromItem(player));
        Assert.True(window.SortByNameItem.IsChecked);
        LocalizationContext.SetService(window.MixerOptionsMenu, locale);
        Assert.Equal("Sort apps · Name (A–Z)", window.SortAppsMenu.Header);
        var selected = page.Rows[3];
        window.SessionList.SelectedItem = selected;

        window.SortPlayingFirstItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(window.SortPlayingFirstItem.IsChecked);
        Assert.False(window.SortByNameItem.IsChecked);
        Assert.Equal("Sort apps · Playing first", window.SortAppsMenu.Header);
        locale.SetLanguage("es");
        Assert.Equal("Ordenar apps · En reproducción primero", window.SortAppsMenu.Header);
        locale.SetLanguage("en");
        var source = new AudioMeterSource(AudioMixerMode.Output, "output", apps[^1].SessionInstanceId, apps[^1].ProcessId);
        AudioMeterSnapshot Sample(float peak, bool muted = false) => new(1, clock.GetTimestamp(),
            new([AudioMeterReading.FromPeak(source, peak, .5f, muted)], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        page.UpdatePlaybackOrder(Sample(.8f, muted: true));
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[^1]);

        int moves = 0;
        page.Rows.CollectionChanged += (_, change) => { if (change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move) moves++; };
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Down) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(key);
        page.UpdatePlaybackOrder(Sample(.8f));
        page.ApplyPendingOrder();
        Assert.False(key.Handled);
        Assert.Same(player, page.Rows[^1]);
        TestPrivateAccess.SetField(window, "_holdOrderUntil", 0L);
        var selectedContainer = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(selected));
        pointer = Assert.Single(WpfVisualTree.Descendants(selectedContainer).OfType<Slider>());
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[^1]);
        focus = pointer;
        pointer = null;
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[^1]);
        focus = null;
        page.ApplyPendingOrder();
        Assert.Equal([output, sounds, player.Source], page.Rows.Take(3).Select(x => x.Source));
        Assert.Equal(1, moves);

        page.ToggleSelectionMode();
        clock.Advance(TimeSpan.FromSeconds(1));
        page.UpdatePlaybackOrder(Sample(0));
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[2]);
        clock.Advance(TimeSpan.FromSeconds(1));
        page.UpdatePlaybackOrder(Sample(0));
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[2]);
        page.ClearSelection();
        page.ApplyPendingOrder();
        Layout(content);
        Assert.Same(player, page.Rows[^1]);
        Assert.Same(selected, window.SessionList.SelectedItem);
        Assert.Equal(2, moves);
        Assert.InRange(WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>().Count(), 1, 10);

        page.UpdatePlaybackOrder(Sample(.8f));
        page.ApplyPendingOrder();
        Assert.Same(player, page.Rows[2]);
        window.SortByNameItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        page.ApplyPendingOrder();
        Assert.True(window.SortByNameItem.IsChecked);
        Assert.Equal("Sort apps · Name (A–Z)", window.SortAppsMenu.Header);
        Assert.Same(player, page.Rows[^1]);
    });

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public Task PinMenu_UsesAppIdentityAndKeepsRowSelection(AudioMixerMode mode) => WithWindow(async (window, mixer, locale) =>
    {
        string key = new('A', 64);
        var first = new AudioSessionItem("Alpha", 50, false, false, processId: 42);
        var pinned = new AudioSessionItem("Zed", 50, false, false, processId: 43) { MixerPinKey = key };
        var sameApp = new AudioSessionItem("Zed (second process)", 50, false, false, processId: 44) { MixerPinKey = key };
        await AddAsync(mixer, first, pinned, sameApp);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        TestPrivateAccess.GetField<Dictionary<AudioMixerMode, QuickMixerPage>>(window, "_pages").Add(mode, page);
        BindPage(window, page);
        Layout((FrameworkElement)window.Content);
        Assert.Equal(mode == AudioMixerMode.Output ? Visibility.Visible : Visibility.Collapsed, window.SortAppsMenu.Visibility);
        var target = page.Rows.Single(row => ReferenceEquals(row.Source, pinned));
        window.SessionList.SelectedItem = target;
        var container = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(target));

        OpenAppMenuFromKeyboard(container);
        Assert.Equal(Visibility.Collapsed, window.MixerDeviceRouting.Visibility);
        Assert.Equal(locale["QuickMixer_PinApp"], window.PinAppItem.Header);
        window.PinAppItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        page.ApplyPendingOrder();
        Layout((FrameworkElement)window.Content);
        Assert.Equal([pinned, sameApp, first], page.Rows.Select(row => row.Source));
        Assert.Same(target, window.SessionList.SelectedItem);
        Assert.Equal(locale["QuickMixer_AppPinned"], AutomationProperties.GetItemStatus(
            Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(target))));

        locale.SetLanguage("es");
        OpenAppMenuFromKeyboard(window.SessionList);
        Assert.Equal(locale["QuickMixer_UnpinApp"], window.PinAppItem.Header);
        window.PinAppItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        page.ApplyPendingOrder();
        Assert.Same(first, page.Rows[0].Source);
        Assert.All(page.Rows, row => Assert.False(row.IsPinnedApp));
    }, mode: mode);

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public Task EndpointMenuOpensTheCorrespondingDeviceReview(AudioMixerMode mode) => WithWindow(async (window, mixer, locale) =>
    {
        var endpoint = new AudioSessionItem("Endpoint", 45, mode == AudioMixerMode.Output, mode == AudioMixerMode.Input);
        await AddAsync(mixer, endpoint);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        Layout((FrameworkElement)window.Content);
        window.SessionList.SelectedItem = Assert.Single(page.Rows);
        AudioSessionItem? reviewed = null;
        window.ReviewAudio = (row, history, routing) =>
        {
            Assert.False(history);
            Assert.True(routing);
            reviewed = row;
        };
        OpenAppMenuFromKeyboard(window.SessionList);
        Assert.Equal(Visibility.Visible, window.MixerDeviceRouting.Visibility);
        Assert.Equal(locale["Routing_Check"], window.MixerDeviceRouting.Header);
        var changes = Assert.Single(window.AppOptionsMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, locale["AudioState_Changes"]));
        Assert.Equal("Ctrl+Z", changes.InputGestureText);
        window.MixerDeviceRouting.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Same(endpoint, reviewed);
    }, mode: mode);

    private static void OpenAppMenuFromKeyboard(FrameworkElement origin)
    {
        var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            [origin, true, -1d, -1d], null)!;
        origin.RaiseEvent(opening);
        Assert.False(opening.Handled);
    }

    [Fact]
    public Task IconBackpressureWaitsBrieflyButANewSessionCanRequestImmediately() => SharedStaDispatcherHost.RunAsync(() =>
    {
        using var fixture = new MixerTestFixture();
        using var clock = new ManualTimeProvider();
        var app = new AudioSessionItem("Player", 50, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out");
        using var row = new QuickMixerRow(fixture.Mixer, app, clock);
        Assert.True(row.CanRequestIcon);
        row.IconRequested = true;
        row.DeferIconRequest();
        Assert.False(row.CanRequestIcon);
        clock.Advance(TimeSpan.FromMilliseconds(249));
        Assert.False(row.CanRequestIcon);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(row.CanRequestIcon);
        row.IconRequested = true;
        row.DeferIconRequest();
        app.UpdateRoutingMetadataFromSystem("player", "replacement", "other-out");
        Assert.True(row.CanRequestIcon);
        row.Dispose();
        Assert.False(row.CanRequestIcon);
        return Task.CompletedTask;
    });

    [Fact]
    public Task MovingVisibleAppOffscreen_ReusesDetachedContainerWithFreshBindings() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, [.. Enumerable.Range(1, 64).Select(i => new AudioSessionItem($"Player {i:D2}", i,
            isOutputEndpoint: false, isInputEndpoint: false, processId: (uint)i, sessionInstanceId: $"session-{i}", endpointId: "output"))]);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        Layout(root);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var list = window.SessionList;
        Assert.Same(list.FindResource(typeof(ListBox)), list.Style);
        var generator = list.ItemContainerGenerator;
        var moved = page.Rows[1];
        var selected = page.Rows[2];
        list.SelectedItem = selected;
        var container = Assert.IsType<ListBoxItem>(generator.ContainerFromItem(moved));
        var before = Assert.Single(WpfVisualTree.Descendants(container).OfType<Slider>());
        Assert.Equal((double)moved.Volume, before.Value);
        float original = moved.Volume;
        QuickMixerRow? movingDuringNotification = null;
        page.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move)
                movingDuringNotification = page.Rows.MovingRow;
        };

        page.Rows.Move(1, page.Rows.Count - 1);
        Assert.Same(moved, movingDuringNotification);
        Assert.Null(page.Rows.MovingRow);
        Layout(root);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        Assert.Null(generator.ContainerFromItem(moved));
        var replacement = Assert.IsType<QuickMixerRow>(generator.ItemFromContainer(container));
        Assert.NotSame(moved, replacement);
        Assert.Same(container, generator.ContainerFromItem(replacement));
        Assert.Same(replacement, container.Content);
        Assert.Same(replacement, container.DataContext);
        Assert.False(container.IsSelected);
        Assert.Same(selected, list.SelectedItem);
        Assert.True(Assert.IsType<ListBoxItem>(generator.ContainerFromItem(selected)).IsSelected);

        var slider = Assert.Single(WpfVisualTree.Descendants(container).OfType<Slider>());
        Assert.Same(replacement, slider.DataContext);
        Assert.Equal((double)replacement.Volume, slider.Value);
        Assert.Equal(replacement.Source.DisplayName, AutomationProperties.GetName(slider));
        var name = Assert.Single(WpfVisualTree.Descendants(container).OfType<Button>(), b => b.Name == "ApplicationNameButton");
        Assert.Equal(replacement.Source.DisplayName, Assert.IsType<TextBlock>(name.Content).Text);

        // The recycled slider must write to its new application only, in both binding directions.
        slider.SetCurrentValue(Slider.ValueProperty, 91d);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(91f, replacement.Source.Volume);
        Assert.Equal(original, moved.Source.Volume);
        moved.Source.SetVolumeFromSystem(17);
        replacement.Source.SetVolumeFromSystem(83);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(83d, slider.Value);
    });

    [Fact]
    public Task MovingSelectedAppOffscreen_KeepsSelectionOnTheItemThroughOrdinaryScrolling() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, [.. Enumerable.Range(1, 64).Select(i => new AudioSessionItem($"Player {i:D2}", i,
            isOutputEndpoint: false, isInputEndpoint: false, processId: (uint)i, sessionInstanceId: $"session-{i}", endpointId: "output"))]);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var list = window.SessionList;
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var scroll = WpfVisualTree.Descendants(list).OfType<ScrollViewer>().First();
        var selected = page.Rows[1];
        list.SelectedItem = selected;
        Assert.True(Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(selected)).IsSelected);

        page.Rows.Move(1, page.Rows.Count - 1);
        Layout(root);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckViewport(false);
        scroll.ScrollToEnd();
        Layout(root);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckViewport(true);
        scroll.ScrollToTop();
        Layout(root);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CheckViewport(false);

        void CheckViewport(bool selectedVisible)
        {
            Assert.Null(page.Rows.MovingRow);
            Assert.Same(selected, list.SelectedItem);
            Assert.Equal(page.Rows.Count - 1, list.SelectedIndex);
            var visible = WpfVisualTree.Descendants(list).OfType<ListBoxItem>()
                .Where(item => list.ItemContainerGenerator.ItemFromContainer(item) is QuickMixerRow).ToArray();
            Assert.InRange(visible.Length, 1, 12);
            Assert.Equal(selectedVisible ? 1 : 0, visible.Count(item => item.IsSelected));
            foreach (var item in visible)
            {
                var row = Assert.IsType<QuickMixerRow>(item.Content);
                Assert.Same(row, item.DataContext);
                Assert.Equal(ReferenceEquals(row, selected), item.IsSelected);
                var slider = Assert.Single(WpfVisualTree.Descendants(item).OfType<Slider>());
                Assert.Equal((double)row.Volume, slider.Value);
                Assert.Equal(row.Source.DisplayName, AutomationProperties.GetName(slider));
            }
        }
    });

    [Fact]
    public Task VirtualizingRows_ReleasesIconsAndCancelsPendingAssignments() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, [.. Enumerable.Range(1, 64).Select(index => new AudioSessionItem($"Application {index:D3}", 30, false, false,
            processId: (uint)index, sessionInstanceId: $"session-{index}", endpointId: "output"))]);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        window.SessionList.ItemsSource = page.Rows;
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var scroll = WpfVisualTree.Descendants(window.SessionList).OfType<ScrollViewer>().First();
        var visibleRows = WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>()
            .Select(container => Assert.IsType<QuickMixerRow>(container.Content)).Take(2).ToArray();
        Assert.Equal(2, visibleRows.Length);
        var first = visibleRows[0];
        var second = visibleRows[1];
        var icon = new DrawingImage();
        icon.Freeze();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int reads = 0;
        using var provider = new MixerAppIconProvider((pid, _) =>
        {
            Interlocked.Increment(ref reads);
            if (pid == second.Source.ProcessId)
            {
                started.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Icon read was not released.");
            }
            return icon;
        });
        TestPrivateAccess.SetField(window, "_icons", provider);
        var token = TestContext.Current.CancellationToken;
        try
        {
            await TestPrivateAccess.InvokeNonPublicTask(window, "LoadIconAsync", first);
            Assert.Same(icon, first.Icon);
            Task waiting = TestPrivateAccess.InvokeNonPublicTask(window, "LoadIconAsync", second);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var nativeRequest = provider.GetAsync(second.Source.ProcessId!.Value, second.Source.SessionInstanceId, null);
            Assert.NotNull(nativeRequest);

            scroll.ScrollToEnd(); Layout(root);
            Assert.Null(first.Icon);
            Assert.True(first.CanRequestIcon);
            await waiting.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(second.CanRequestIcon);
            Assert.False(nativeRequest.IsCompleted);
            release.Set();
            Assert.Same(icon, await nativeRequest.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Null(second.Icon);

            scroll.ScrollToTop(); Layout(root);
            await TestPrivateAccess.InvokeNonPublicTask(window, "LoadIconAsync", first);
            await TestPrivateAccess.InvokeNonPublicTask(window, "LoadIconAsync", second);
            Assert.Same(icon, first.Icon);
            Assert.Same(icon, second.Icon);
            Assert.Equal(2, reads);
        }
        finally { release.Set(); }
    });

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task BothPanelMenusUseTheAppThemeAndShowTheirCheckedState(AppTheme theme) => WithWindow(async (mixer, _, locale) =>
    {
        var picker = new QuickDevicePickerWindow(_ => Task.FromResult(new QuickDevicePickerSnapshot([])), _ => Task.FromResult(false), 0, localization: locale);
        try
        {
            WindowThemeResolver.ApplyWindowTheme(picker, theme);
            foreach (var (window, button, pin) in new (Window, Button, ToggleButton)[]
                { (mixer, mixer.WindowOptionsButton, mixer.KeepOpenToggle), (picker, picker.WindowOptionsButton, picker.KeepOpenToggle) })
            {
                var controller = TestPrivateAccess.GetField<QuickPanelWindowController>(window, "_layout");
                await controller.PrepareAsync();
                pin.IsChecked = true;
                var menu = Assert.IsType<ContextMenu>(button.ContextMenu);
                menu.PlacementTarget = button;
                LocalizationContext.SetService(menu, locale);
                LayoutMenu();
                Assert.True(menu.OverridesDefaultStyle);
                Assert.Equal(Assert.IsType<SolidColorBrush>(window.FindResource("PanelBackgroundBrush")).Color,
                    Assert.IsType<SolidColorBrush>(menu.Background).Color);
                var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Name == "AlwaysOnTopItem");
                Assert.True(item.OverridesDefaultStyle);
                var icon = Assert.IsType<FrameworkElement>(item.Icon, exactMatch: false);
                Assert.Equal("Always on top · Off", item.Header);
                Assert.False(window.Topmost);
                TestPrivateAccess.InvokeNonPublic(item, "OnClick");
                await menu.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background);
                LayoutMenu();
                await menu.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.DataBind);
                Assert.True(item.IsChecked);
                Assert.True(window.Topmost);
                Assert.Equal("Always on top · On", item.Header);
                Assert.Equal(Visibility.Visible, icon.Visibility);
                CaptureMenu(menu, "AUDIOPILOT_TEST_CAPTURE_DIR", $"{window.GetType().Name}-options-{theme}.png");
                controller.ToggleTopmost();
                await menu.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.DataBind);
                menu.UpdateLayout();
                Assert.False(item.IsChecked);
                Assert.False(window.Topmost);
                Assert.Equal("Always on top · Off", item.Header);
                Assert.Equal(Visibility.Collapsed, icon.Visibility);
                locale.SetLanguage("es");
                Assert.Equal("Siempre encima · Desactivado", item.Header);
                Assert.Equal("Siempre encima", AutomationProperties.GetName(item));
                Assert.Equal("Selector de dispositivos", picker.Title);
                locale.SetLanguage("en");
                Assert.Equal("Device picker", picker.Title);

                void LayoutMenu()
                {
                    menu.Measure(new Size(320, double.PositiveInfinity));
                    menu.Arrange(new Rect(menu.DesiredSize));
                    menu.UpdateLayout();
                }
            }
        }
        finally { picker.Close(); }
    }, theme);

    [Fact]
    public Task ShellMixerAction_ReusesFlyoutWithoutShowingTheMainWindow() => WithWindow(async (window, _, _) =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
        var host = (AppRuntimeHost)RuntimeHelpers.GetUninitializedObject(typeof(AppRuntimeHost));
        var originalLifetime = TestPrivateAccess.GetField<CancellationTokenSource>(harness.ViewModel, "_backgroundWorkCts");
        using var lifetime = new CancellationTokenSource();
        TestPrivateAccess.SetField(harness.ViewModel, "_backgroundWorkCts", lifetime);
        TestPrivateAccess.SetField(host, "_appVm", harness.ViewModel);
        TestPrivateAccess.SetField(harness.ViewModel, "_quickMixerWindow", window);
        try
        {
            Assert.True(await App.ExecuteShellActionAsync(host, Dispatcher.CurrentDispatcher, ShellAction.VolumeMixer, TestContext.Current.CancellationToken));
            Assert.Same(window, TestPrivateAccess.GetField(harness.ViewModel, "_quickMixerWindow"));
            harness.ViewModel.ToggleQuickMixer();
            Assert.False(window.IsMeterPolling);
        }
        finally
        {
            TestPrivateAccess.SetField<QuickMixerWindow?>(harness.ViewModel, "_quickMixerWindow", null);
            TestPrivateAccess.SetField(harness.ViewModel, "_backgroundWorkCts", originalLifetime);
        }
    });

    [Fact]
    public Task SingleRowEdits_DoNotBorrowMainGroupAndRejectRemovedRows() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var first = new AudioSessionItem("Music", 20, false, false, processId: 42);
        var second = new AudioSessionItem("Game", 50, false, false, processId: 43);
        await AddAsync(fixture.Mixer, first, second);
        // Exercise the real group propagation callback without any native writer.
        first.VolumeChanged += fixture.Mixer.PropagateGroupVolume;
        second.VolumeChanged += fixture.Mixer.PropagateGroupVolume;
        fixture.Mixer.ToggleApplicationSelection(first); fixture.Mixer.ToggleApplicationSelection(second);
        fixture.Mixer.BeginGroupVolumeEdit(first);
        using var row = new QuickMixerRow(fixture.Mixer, first);
        row.Volume = 40;
        row.ToggleMuteCommand.Execute(null);
        Assert.Equal(40, first.Volume);
        Assert.Equal(50, second.Volume);
        Assert.True(first.IsMuted); Assert.False(second.IsMuted);
        Assert.Equal(2, fixture.Mixer.SelectedApplicationCount);
        fixture.Mixer.EndGroupVolumeEdit(); fixture.Mixer.BeginGroupVolumeEdit(first);
        first.Volume = 50;
        Assert.Equal(60, second.Volume);
        await fixture.Mixer.ApplyRefreshResultsAsync(0, ["pid:42"], null, null, TestContext.Current.CancellationToken);
        row.Volume = 90; row.ToggleMuteCommand.Execute(null);
        Assert.Equal(50, first.Volume); Assert.True(first.IsMuted);
    });

    [Fact]
    public Task QuickGroupPreservesOffsetsAndDoesNotBorrowTheMainSelection() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var first = new AudioSessionItem("Music", 30, false, false, processId: 41);
        var second = new AudioSessionItem("Game", 80, false, false, processId: 42);
        var other = new AudioSessionItem("Browser", 45, false, false, processId: 43);
        var system = new AudioSessionItem("System Sounds", 75, false, false, isSystemSounds: true);
        await AddAsync(fixture.Mixer, first, second, other, system);
        first.VolumeChanged += fixture.Mixer.PropagateGroupVolume;
        fixture.Mixer.ToggleApplicationSelection(first);
        fixture.Mixer.ToggleApplicationSelection(other);
        fixture.Mixer.BeginGroupVolumeEdit(first);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        var music = page.Rows.Single(row => ReferenceEquals(row.Source, first));
        var game = page.Rows.Single(row => ReferenceEquals(row.Source, second));
        var systemRow = page.Rows.Single(row => ReferenceEquals(row.Source, system));
        music.SelectApplicationCommand.Execute(null);
        game.ToggleApplicationSelectionCommand.Execute(null);
        systemRow.ToggleApplicationSelectionCommand.Execute(null);
        Assert.Equal(2, page.SelectedApplicationCount);
        Assert.False(systemRow.IsGroupSelected);
        Assert.False(second.IsGroupSelected);

        music.BeginVolumeEdit();
        music.Volume = 80;
        Assert.Equal(100, second.Volume);
        music.Volume = 40;
        Assert.Equal(90, second.Volume);
        Assert.Equal(45, other.Volume);
        music.EndVolumeEdit();
        music.ToggleMuteCommand.Execute(null);
        Assert.True(first.IsMuted && second.IsMuted);
        Assert.False(other.IsMuted || system.IsMuted);

        fixture.Mixer.ResetMixerInteractions();
        Assert.Equal(2, page.SelectedApplicationCount);
        page.SuspendInteractions();
        Assert.Equal(0, page.SelectedApplicationCount);
        Assert.False(music.IsGroupSelected || game.IsGroupSelected);
    });

    [Fact]
    public Task ClickingApplicationNameInQuickMixer_EntersSelectionModeAddsAppsAndAutoExitsWhenEmpty() => WithWindow(async (window, mixer, _) =>
    {
        var first = new AudioSessionItem("Music", 40, false, false, processId: 41);
        var second = new AudioSessionItem("Chat", 60, false, false, processId: 42);
        await AddAsync(mixer, first, second);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        Layout(root);

        var music = page.Rows.Single(row => ReferenceEquals(row.Source, first));
        var chat = page.Rows.Single(row => ReferenceEquals(row.Source, second));
        Assert.False(page.IsSelectingApplications);
        Assert.Empty(WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>());

        music.SelectApplicationCommand.Execute(null);
        Layout(root);
        Assert.True(page.IsSelectingApplications);
        Assert.Equal(1, page.SelectedApplicationCount);
        Assert.True(music.IsGroupSelected);
        Assert.Equal(2, WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>().Count());

        chat.SelectApplicationCommand.Execute(null);
        Assert.True(page.IsSelectingApplications);
        Assert.Equal(2, page.SelectedApplicationCount);
        Assert.True(chat.IsGroupSelected);

        music.SelectApplicationCommand.Execute(null);
        Assert.True(page.IsSelectingApplications);
        Assert.Equal(1, page.SelectedApplicationCount);
        Assert.False(music.IsGroupSelected);

        chat.SelectApplicationCommand.Execute(null);
        Layout(root);
        Assert.False(page.IsSelectingApplications);
        Assert.Equal(0, page.SelectedApplicationCount);
        Assert.Empty(WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>());

        // Explicit Select apps button still opens checkboxes with 0 selected.
        page.ToggleSelectionMode();
        Layout(root);
        Assert.True(page.IsSelectingApplications);
        Assert.Equal(0, page.SelectedApplicationCount);
        Assert.Equal(2, WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>().Count());
        page.ClearSelection();
        Assert.False(page.IsSelectingApplications);
        Assert.True(page.ShowSelectAppsButton);

        // Removing the last selected app exits selection mode; removing all apps hides Select apps.
        music.SelectApplicationCommand.Execute(null);
        Assert.True(page.IsSelectingApplications);
        await mixer.ApplyRefreshResultsAsync(0, ["pid:41", "pid:42"], null, null, TestContext.Current.CancellationToken);
        await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.DataBind);
        Assert.False(page.IsSelectingApplications);
        Assert.False(page.ShowSelectAppsButton);
    });

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task RecordingHeaderChoosesInputsAndNeverShowsAPlaybackRoute(AppTheme theme) => WithWindow(async (window, mixer, locale) =>
    {
        var mic = new AudioSessionItem("Input Volume", 60, false, true, endpointId: "mic", endpointName: "Studio USB");
        var chat = new AudioSessionItem("Discord", 75, false, false, processId: 42);
        await mixer.ApplyRefreshResultsAsync(0, null, [("input:primary", mic), ("pid:42", chat)],
            null, TestContext.Current.CancellationToken, snapshot:
            [
                new("Input Volume", 60, "Studio USB", null, null, null, EndpointId: "mic"),
                new("Discord", 75, "Headset", "Discord", null, 42, EndpointId: "usb", ActiveDeviceUse: AudioSessionDeviceUse.One),
            ]);
        bool? picked = null;
        window.PickDevice = output => { picked = output; return null; };
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        foreach (var language in LocalizationService.Languages.Where(o => o.Code != "System"))
        {
            var previous = root.FlowDirection;
            locale.SetLanguage(language.Code);
            WpfWindowLayout.RemeasureIfMirrored(root, previous);
            Layout(root);
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Layout(root);
            Assert.Contains("Headset", locale.FormatValue(chat.MixerLabel));
            var picker = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<Button>(),
                button => button.Command == AudioPilot.Controls.RoutingDeviceComboBox.PickDevice && button.ActualWidth > 0);
            AudioPilot.Controls.RoutingDeviceComboBox.PickDevice.Execute(picker.CommandParameter, picker);
            Assert.False(picked);
            WpfWindowLayout.Capture(root, $"inputs-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
            var row = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>(),
                container => container.Content is QuickMixerRow item && ReferenceEquals(item.Source, chat));
            var controls = WpfVisualTree.Descendants(row).OfType<FrameworkElement>().ToArray();
            var status = Assert.Single(controls.OfType<TextBlock>(), text => text.Name == "RecordingState");
            var editors = controls.Where(element => element.Name is "LevelSlider" or "LevelText" or "MuteButton").ToArray();
            Assert.Equal(3, editors.Length);
            Assert.Equal(Visibility.Collapsed, status.Visibility);
            Assert.All(editors, editor => Assert.Equal(Visibility.Visible, editor.Visibility));
            chat.UpdateActiveDeviceUse(AudioSessionDeviceUse.Multiple);
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Layout(root);
            Assert.Equal(Visibility.Visible, status.Visibility);
            Assert.Equal(locale["Mixer_MultipleInputs"], status.Text);
            Assert.All(editors, editor => Assert.Equal(Visibility.Collapsed, editor.Visibility));
            chat.UpdateActiveDeviceUse(AudioSessionDeviceUse.One);
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Layout(root);
        }
    }, theme, mode: AudioMixerMode.Input);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task EndpointPickerAndActiveRouteCuesShareExistingMixerRows(AppTheme theme) => WithWindow(async (window, mixer, locale) =>
    {
        var master = new AudioSessionItem("Output Volume", 60, true, false, endpointId: "out", endpointName: "Studio speakers");
        var music = new AudioSessionItem("Music", 34, false, false, processId: 41, sessionInstanceId: "music", endpointId: "usb", endpointName: "USB headphones");
        var chat = new AudioSessionItem("Discord", 75, false, false, processId: 42);
        var sounds = new AudioSessionItem("System Sounds", 20, false, false, isSystemSounds: true);
        await mixer.ApplyRefreshResultsAsync(0, null,
            [("output:primary", master), ("system:sounds", sounds), ("pid:41", music), ("pid:42", chat)],
            null, TestContext.Current.CancellationToken, snapshot:
            [
                new("Music", 34, "USB headphones", "Music", null, 41, SessionInstanceId: "music", EndpointId: "usb", ActiveDeviceUse: AudioSessionDeviceUse.One),
                new("Discord", 75, "Studio speakers", "Discord", null, 42, EndpointId: "out", ActiveDeviceUse: AudioSessionDeviceUse.Multiple),
                new("Output Volume", 60, "Studio speakers", null, null, null, EndpointId: "out"),
            ]);
        bool? picked = null;
        window.PickDevice = output => { picked = output; return null; };
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var frame = new AudioMeterSnapshot(1, 0, new([
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out"), .11f),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "usb", "music", 41), .09f, .34f, false),
        ], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        foreach (var row in page.Rows)
        {
            page.UpdateRowMeter(row, frame);
            Assert.Equal(row.Source == master || row.Source == music, row.Level > 0);
        }
        var root = (FrameworkElement)window.Content;
        foreach (var language in LocalizationService.Languages.Where(o => o.Code != "System"))
        {
            var previous = root.FlowDirection;
            locale.SetLanguage(language.Code);
            WpfWindowLayout.RemeasureIfMirrored(root, previous);
            Layout(root);
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            Layout(root);
            var picker = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<Button>(),
                button => button.Command == AudioPilot.Controls.RoutingDeviceComboBox.PickDevice && button.ActualWidth > 0);
            Assert.Equal(locale["Picker_Title"], AutomationProperties.GetHelpText(picker));
            Assert.Contains("USB headphones", locale.FormatValue(music.MixerLabel));
            Assert.Contains(locale["Mixer_MultipleOutputs"], locale.FormatValue(chat.MixerLabel));
            var name = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<Button>(),
                button => button.Name == "ApplicationNameButton" && button.DataContext is QuickMixerRow item && ReferenceEquals(item.Source, chat));
            Assert.Equal(locale.FormatValue(chat.MixerLabel), AutomationProperties.GetName(name));
            Assert.Contains(WpfVisualTree.Descendants(window.SessionList).OfType<TextBlock>(),
                text => text.Text == locale["Mixer_SystemSounds"] && text.ActualWidth > 0);
            WpfWindowLayout.Capture(root, $"routes-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
            AudioPilot.Controls.RoutingDeviceComboBox.PickDevice.Execute(picker.CommandParameter, picker);
            Assert.True(picked);
        }
        music.UpdateRouteCue("USB");
        Assert.Equal("Music", music.MixerLabel);
        music.UpdateActiveDeviceUse(AudioSessionDeviceUse.None);
        music.UpdateRouteCue("out");
        Assert.Equal("Music", music.MixerLabel);
    }, theme);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task AppGroupsHelpFollowsTheLanguageInQuickMixer(AppTheme theme) => WithWindow(async (window, mixer, locale) =>
    {
        var item = new AudioSessionItem("Music", 50, false, false, processId: 42);
        await AddAsync(mixer, item);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var button = window.MixerGroupsButton;
        var help = Assert.Single(Interaction.GetBehaviors(button).OfType<HoverInfoPopupBehavior>());
        page.Rows.Single(row => ReferenceEquals(row.Source, item)).SelectApplicationCommand.Execute(null);
        foreach (var language in LocalizationService.Languages.Where(o => o.Code != "System"))
        {
            locale.SetLanguage(language.Code);
            Layout((FrameworkElement)window.Content);
            Assert.Equal(Visibility.Visible, window.GroupSummary.Visibility);
            Assert.Equal(locale["Groups_ButtonHelp"], help.Text);
            Assert.Equal(locale["QuickMixer_RefreshDescription"], AutomationProperties.GetHelpText(window.RefreshButton));
            Assert.Equal(locale["QuickMixer_RefreshHelp"], Assert.Single(
                Interaction.GetBehaviors(window.RefreshButton).OfType<HoverInfoPopupBehavior>()).Text);
            Assert.Equal(help.Text, AutomationProperties.GetHelpText(button));
        }
    }, theme);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task QuickRoutingCheckIsReachableInAllLanguages(AppTheme theme) => WithWindow(async (window, mixer, locale) =>
    {
        var item = new AudioSessionItem("Discord", 50, false, false, processId: 42);
        await AddAsync(mixer, item);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var row = page.Rows.Single(r => ReferenceEquals(r.Source, item));
        row.ToggleRoutingCommand.Execute(null);
        foreach (var language in LocalizationService.Languages.Where(o => o.Code != "System"))
        {
            var previous = root.FlowDirection;
            locale.SetLanguage(language.Code);
            WpfWindowLayout.RemeasureIfMirrored(root, previous);
            Layout(root);
            var check = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<Button>(),
                button => button.Command == AudioPilot.Controls.RoutingDeviceComboBox.CheckRouting);
            Assert.True(check.IsEnabled);
            Assert.Equal(locale["Routing_Check"], AutomationProperties.GetName(check));
            Assert.True(check.ActualWidth > 0 && check.ActualHeight > 0);
            WpfWindowLayout.Capture(root, $"quick-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
        }
    }, theme, routing: new((_, _, _, _) => Task.FromResult(new ApplicationRoutingInventory(new(true, false, null),
        [new() { Id = "a", Name = "Speakers" }], 123)), (_, _, _, _, _) => throw new InvalidOperationException()));

    [Theory]
    [InlineData(AudioMixerMode.Output, "Mixer_OutputDevice")]
    [InlineData(AudioMixerMode.Input, "Mixer_InputDevice")]
    public Task QuickRoutingKeepsItsOwnExpansionAndLetsAnApprovedWriteSettle(AudioMixerMode mode, string label)
    {
        bool playback = mode == AudioMixerMode.Output;
        string? saved = null;
        var write = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = new List<(uint Pid, bool Playback, long Identity, string? Device)>();
        var operations = new ApplicationRoutingOperations(
            (pid, _, _, _) => Task.FromResult(new ApplicationRoutingInventory(new(true, false, pid == 41 ? saved : null),
                [new() { Id = "new-device", Name = "Other device" }], 123)),
            async (pid, output, identity, device, token) =>
            {
                writes.Add((pid, output, identity, device));
                await write.Task.WaitAsync(token);
                saved = device;
                return new(ProcessAudioRoutingResult.Applied, new(true, false, device));
            });
        return WithWindow(async (window, mixer, locale) =>
        {
            var first = new AudioSessionItem("Player", 40, false, false, processId: 41);
            var second = new AudioSessionItem("Chat", 60, false, false, processId: 42);
            first.UpdateRoutingMetadataFromSystem("player", "live", "current", endpointName: "Active device");
            first.UpdateActiveDeviceUse(AudioSessionDeviceUse.One);
            await AddAsync(mixer, first, second);
            using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
            BindPage(window, page);
            var root = (FrameworkElement)window.Content;
            Layout(root);
            Assert.Equal(playback ? Visibility.Visible : Visibility.Collapsed, window.SelectAppsButton.Visibility);
            Assert.Empty(WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>());
            if (playback)
            {
                page.ToggleSelectionMode();
                Layout(root);
                Assert.Equal(2, WpfVisualTree.Descendants(window.SessionList).OfType<CheckBox>().Count());
                page.ToggleSelectionMode();
            }
            var quickFirst = page.Rows.Single(row => ReferenceEquals(row.Source, first));
            if (!playback)
            {
                first.UpdateActiveDeviceUse(AudioSessionDeviceUse.One, sharesInput: true);
                Layout(root);
                var container = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(quickFirst));
                Assert.Contains(WpfVisualTree.Descendants(container).OfType<TextBlock>(),
                    text => text.Text == first.DisplayName && text.ActualWidth > 0);
                var indicator = Assert.Single(WpfVisualTree.Descendants(container).OfType<Border>(), b => b.Name == "SharedInput");
                Assert.Equal(Visibility.Visible, indicator.Visibility);
                Assert.Equal(locale["Mixer_SharedInputHelp"], AutomationProperties.GetName(indicator));
                var slider = Assert.Single(WpfVisualTree.Descendants(container).OfType<Slider>());
                Assert.Contains(locale["Mixer_SharedInputHelp"], AutomationProperties.GetHelpText(slider), StringComparison.Ordinal);
                Assert.Contains(locale["Ui_RightClickTheSliderKnobOrPressSpace"], AutomationProperties.GetHelpText(slider), StringComparison.Ordinal);
                first.UpdateActiveDeviceUse(AudioSessionDeviceUse.One);
                Layout(root);
                Assert.Equal(Visibility.Collapsed, indicator.Visibility);
                Assert.Equal(locale["Ui_RightClickTheSliderKnobOrPressSpace"], AutomationProperties.GetHelpText(slider));
            }
            var quickSecond = page.Rows.Single(row => ReferenceEquals(row.Source, second));
            mixer.ExpandApplicationCommand.Execute(first);
            quickSecond.ToggleRoutingCommand.Execute(null);
            Assert.NotNull(first.RoutingDetails);
            Assert.Null(second.RoutingDetails);
            Assert.True(quickSecond.IsRoutingExpanded);
            quickFirst.ToggleRoutingCommand.Execute(null);
            Assert.False(quickSecond.IsRoutingExpanded);
            var quick = Assert.IsType<ApplicationRoutingDetails>(quickFirst.RoutingDetails);
            var main = Assert.IsType<ApplicationRoutingDetails>(first.RoutingDetails);
            Assert.NotSame(main, quick);
            Layout(root);
            var combo = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<ComboBox>());
            var review = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<Button>(),
                button => button.Command == AudioPilot.Controls.RoutingDeviceComboBox.CheckRouting);
            Assert.Same(quickFirst, review.CommandParameter);
            AudioSessionItem? reviewed = null;
            window.ReviewAudio = (item, _, check) => reviewed = check ? item : null;
            AudioPilot.Controls.RoutingDeviceComboBox.CheckRouting.Execute(review.CommandParameter, review);
            Assert.Same(first, reviewed);
            Assert.Same(quick.SelectedDevice, combo.SelectedValue);
            Assert.Equal(locale[label], AutomationProperties.GetName(combo));
            Assert.Same(window.FindResource(typeof(ComboBoxItem)), combo.ItemContainerStyle.BasedOn);
            Assert.Equal("Active on: Active device", locale.FormatValue(quick.ActiveDeviceText));
            locale.SetLanguage("es");
            Layout(root);
            Assert.Equal(locale[label], AutomationProperties.GetName(combo));
            Assert.Contains(WpfVisualTree.Descendants(window.SessionList).OfType<TextBlock>(),
                text => text.Text == "Dispositivo en uso: Active device");
            first.UpdateActiveDeviceUse(AudioSessionDeviceUse.Multiple);
            Assert.Equal("Varios dispositivos en uso", locale.FormatValue(quick.ActiveDeviceText));
            Assert.Equal("Varios dispositivos en uso", locale.FormatValue(main.ActiveDeviceText));
            WpfVisualAssertions.NoBindingErrors(root);
            try
            {
                combo.SetCurrentValue(Selector.SelectedValueProperty, quick.Devices.Single(device => device.Id == "new-device"));
                Assert.True(main.IsBusy && quick.IsBusy);
                page.SuspendInteractions();
                Assert.Null(quickFirst.RoutingDetails);
                Assert.Same(main, first.RoutingDetails);
            }
            finally { write.TrySetResult(); }
            await TestExecutionGuards.WaitUntilAsync(() => !main.IsBusy, "Main mixer did not pick up the settled Quick Mixer route.");
            Assert.Equal("new-device", main.SelectedDevice!.Id);
            Assert.Equal((41u, playback, 123L, "new-device"), Assert.Single(writes));
        }, mode: mode, routing: operations);
    }

    [VisualIntegrationTheory]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    [InlineData("en", "win", Key.Enter, false)]
    [InlineData("es", "pre", Key.Escape, false)]
    [InlineData("es", "áUR", Key.Enter, true)]
    [InlineData("en", "win", Key.F4, false)]
    public Task RoutingTypeAheadPreviewsTheVisibleLabelUntilConfirmed(string language, string prefix, Key closeKey, bool alreadyOpen) => WithWindow(async (mixer, _, locale) =>
    {
        var current = new ApplicationRoutingDevice("speakers", "Speakers");
        var unavailable = new ApplicationRoutingDevice("old", "Áuriculares (unavailable)", IsSelectable: false);
        var headset = new ApplicationRoutingDevice("headset", "Áuriculares USB");
        var system = new ApplicationRoutingDevice(null, "Windows default") { LabelResource = "Mixer_WindowsDefault" };
        var details = new ApplicationRoutingDetails { IsBusy = false };
        details.SetDevices([system, current, unavailable, headset], current);
        var writes = new List<ApplicationRoutingDevice>();
        details.SelectionRequested += writes.Add;
        var content = new ContentControl
        {
            Content = new { RoutingDetails = details },
            ContentTemplate = (DataTemplate)mixer.FindResource("MixerRoutingDetailsTemplate"),
        };
        var window = TestWindowFactory.CreateOffscreenWindow(width: 380, height: 180, theme: AppTheme.Dark);
        LocalizationContext.SetService(window, locale);
        window.Content = content;
        try
        {
            TestWindowFactory.ShowWindowForTest(window);
            var combo = Assert.Single(WpfVisualTree.Descendants(content).OfType<ComboBox>());
            Assert.Same(current, combo.SelectedValue);
            locale.SetLanguage(language);
            UIElement textTarget = combo;
            if (alreadyOpen)
            {
                details.IsChoosingDevice = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                textTarget = Assert.IsType<ComboBoxItem>(combo.ItemContainerGenerator.ContainerFromIndex(1));
            }
            var text = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, textTarget, prefix))
            {
                RoutedEvent = TextCompositionManager.TextInputEvent,
            };
            textTarget.RaiseEvent(text);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            int expectedIndex = prefix == "áUR" ? 3 : 0;
            Assert.True(details.IsChoosingDevice);
            Assert.Same(current, details.SelectedDevice);
            Assert.Empty(writes);
            var highlighted = Assert.IsType<ComboBoxItem>(combo.ItemContainerGenerator.ContainerFromIndex(expectedIndex));
            Assert.True(highlighted.IsHighlighted);
            Assert.Contains(WpfVisualTree.Descendants(highlighted).OfType<TextBlock>(),
                label => label.Text == (expectedIndex == 0 ? locale["Mixer_WindowsDefault"] : headset.Name));

            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(combo)!, Environment.TickCount, closeKey)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            combo.RaiseEvent(key);
            if (!key.Handled)
            {
                key.RoutedEvent = Keyboard.KeyDownEvent;
                combo.RaiseEvent(key);
            }
            Assert.False(details.IsChoosingDevice);
            if (closeKey == Key.Enter)
            {
                var expected = expectedIndex == 0 ? system : headset;
                Assert.Same(expected, details.SelectedDevice);
                Assert.Same(expected, Assert.Single(writes));
            }
            else
            {
                Assert.Same(current, details.SelectedDevice);
                Assert.Empty(writes);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task RejectedRouteReloadsBothPanelsAndDistinguishesIncompleteDiscovery() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var present = new CycleDevice { Id = "present", Name = "Speakers" };
        var old = new CycleDevice { Id = "old", Name = "Headphones" };
        var refreshed = new TaskCompletionSource<ApplicationRoutingInventory>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool reconnecting = false;
        int refreshes = 0;
        var operations = new ApplicationRoutingOperations((_, _, _, _) =>
        {
            if (!reconnecting) return Task.FromResult(new ApplicationRoutingInventory(new(true, false, null), [present, old], 123));
            refreshes++;
            return refreshed.Task;
        }, (_, _, _, id, _) =>
        {
            Assert.Equal(old.Id, id);
            reconnecting = true;
            return Task.FromResult(new ApplicationRoutingChange(ProcessAudioRoutingResult.Failed, default, MayHaveWritten: false, TargetUnavailable: true));
        });
        using var fixture = new MixerTestFixture(routing: operations);
        var player = new AudioSessionItem("Player", 40, false, false, processId: 41);
        await AddAsync(fixture.Mixer, player);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        fixture.Mixer.ExpandApplicationCommand.Execute(player);
        page.Rows[0].ToggleRoutingCommand.Execute(null);
        var main = Assert.IsType<ApplicationRoutingDetails>(player.RoutingDetails);
        var quick = Assert.IsType<ApplicationRoutingDetails>(page.Rows[0].RoutingDetails);

        quick.IsChoosingDevice = true;
        quick.SelectedDevice = quick.Devices.Single(device => device.Id == old.Id);
        Assert.False(quick.IsChoosingDevice);
        Assert.False(quick.CanEdit);
        Assert.False(main.CanEdit);
        refreshed.SetResult(new(new(true, false, old.Id), new AudioDeviceInventory([present], isComplete: false), 123));
        await TestExecutionGuards.WaitUntilAsync(() => !main.IsBusy && !quick.IsBusy, "Both routing panels should refresh after rejection.");

        Assert.Equal(2, refreshes);
        Assert.Contains("no longer available", quick.Status);
        foreach (var details in new[] { quick, main })
        {
            Assert.True(details.CanRetry);
            Assert.Contains(details.Devices, device => device.Id == present.Id && device.IsSelectable);
            Assert.DoesNotContain(details.Devices, device => device.Id == old.Id && device.IsSelectable);
            Assert.Equal("Mixer_RoutingDeviceStatusUnavailable", details.SelectedDevice!.LabelResource);
        }
    });

    [Fact]
    public Task SuspendingQuickRoutingCancelsItsReadButKeepsTheMainPanel() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var readCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new ApplicationRoutingOperations(async (pid, _, _, cancellationToken) =>
        {
            if (pid == 42)
            {
                using var registration = cancellationToken.Register(() => readCanceled.TrySetResult());
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return new(new(true, false, null), [], 123);
        }, (_, _, _, _, _) => throw new InvalidOperationException("No routing write was requested."));
        using var fixture = new MixerTestFixture(routing: operations);
        var first = new AudioSessionItem("Player", 40, false, false, processId: 41);
        var second = new AudioSessionItem("Chat", 60, false, false, processId: 42);
        await AddAsync(fixture.Mixer, first, second);
        fixture.Mixer.ExpandApplicationCommand.Execute(first);
        var main = Assert.IsType<ApplicationRoutingDetails>(first.RoutingDetails);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        var quick = page.Rows.Single(row => ReferenceEquals(row.Source, second));
        quick.ToggleRoutingCommand.Execute(null);
        Assert.True(quick.RoutingDetails!.IsReading);
        page.SuspendInteractions();
        await readCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(quick.IsRoutingExpanded);
        Assert.Same(main, first.RoutingDetails);
        Assert.Equal("Windows default", Assert.Single(main.Devices).Name);
    });

    [Fact]
    public Task QuickDeafenUsesTheAppMuteStateAndNotifiesMicrophoneOwnership() => WithWindow(async (_, mixer, locale) =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        using var sampler = new AudioMeterSampler(() => throw new InvalidOperationException("Off-screen test."));
        var model = harness.ViewModel;
        var requests = new List<bool>();
        model.DeafenChangeRequested += requests.Add;
        var inputWrites = new List<bool>();
        var outputWrites = new List<bool>();
        var window = new QuickMixerWindow(_ => mixer, _ => new TestLease(), (_, _, _) => Task.CompletedTask, sampler, 0,
            localization: locale, muteControls: model);
        try
        {
            AudioDeviceService.SetMicrophoneMuteOverrideForTests = inputWrites.Add;
            AudioDeviceService.SetPlaybackMuteOverrideForTests = outputWrites.Add;
            Layout((FrameworkElement)window.Content);
            window.DeafenToggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Assert.True(model.Deafen);
            Assert.False(model.MuteInput || model.MuteOutput);
            Assert.Equal([true], requests);
            await model.WaitForQueuedBackgroundTasksForTestsAsync();
            model.Deafen = false;
            Assert.False(window.DeafenToggle.IsChecked);
            Assert.Equal([true, false], requests);
            await model.WaitForQueuedBackgroundTasksForTestsAsync();
            Assert.Equal([true, false], inputWrites);
            Assert.Equal([true, false], outputWrites);
        }
        finally
        {
            window.Close();
            try { await model.CleanupAsync(); }
            finally { AudioDeviceService.ResetTestHooks(); }
        }
    });

    [Fact]
    public Task Projection_ReusesRowsAndDoesNotExposeTheOtherEndpoint() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture(AudioMixerMode.Input);
        var master = new AudioSessionItem("Output Volume", 60, true, false, endpointId: "output");
        var mic = new AudioSessionItem("Input Volume", 70, false, true, endpointId: "input");
        var app = new AudioSessionItem("Recorder", 30, false, false, processId: 77, sessionInstanceId: "capture", endpointId: "input");
        await AddAsync(fixture.Mixer, master, mic, app);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        Assert.Equal(2, page.Rows.Count); Assert.Same(mic, page.Rows[0].Source);
        QuickMixerRow original = page.Rows[1];
        app.SetVolumeFromSystem(42);
        page.Synchronize();
        Assert.Same(original, page.Rows[1]); Assert.Equal(42, original.Volume);
        Assert.DoesNotContain(page.Rows, row => row.Source.IsOutputEndpoint);
    });

    [Fact]
    public Task MeterIndex_ReusesStorageAcrossProcessChangesWithoutMixingSessions() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var app = new AudioSessionItem("Player", 100, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out", sessionCount: 2);
        await AddAsync(fixture.Mixer, app);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        var row = page.Rows.Single(item => item.Source == app);
        var readings = ImmutableArray.CreateBuilder<AudioMeterReading>();
        for (uint pid = 100; pid < 165; pid++)
            readings.Add(AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "other", pid), .9f));
        var first = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), .2f);
        var second = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "two", 42), .8f);
        Project([.. readings, first, second]);
        AssertDecibelPercent(.8, row.Level);
        Project(readings.ToImmutable());
        Assert.False(row.MeterAvailable);
        Project([.. readings, AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 99), .7f)]);
        Assert.False(row.MeterAvailable);
        Project([first, .. readings]);
        Assert.False(row.MeterAvailable);
        Project([first, .. readings, second with { Peak = .1f }]);
        Assert.True(row.MeterAvailable);
        AssertDecibelPercent(.2, row.Level);

        void Project(ImmutableArray<AudioMeterReading> frame) =>
            page.UpdateRowMeter(row, new(1, 0, new(frame, AudioMeterModes.Output), TimeSpan.Zero, 0, false));
    });

    [Fact]
    public Task MeterProjection_CombinesSessionsButRejectsUnknownAbsenceAndReusedPid() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var app = new AudioSessionItem("Player", 50, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out", sessionCount: 2);
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app);
        var readings = ImmutableArray.Create(
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), .2f),
            AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "other-out", "two", 42), .8f));
        var snapshot = new AudioMeterSnapshot(1, 0, new(readings, AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        row.UpdateMeter(snapshot, AudioMixerMode.Output);
        Assert.True(row.MeterAvailable); AssertDecibelPercent(.4, row.Level);
        var locale = new LocalizationService("en");
        Assert.Equal(locale["QuickMixer_MeterHelp"], locale.Format(row.MeterHelp));
        Assert.Equal(50, row.Volume);
        app.SetVolumeFromSystem(25);
        AssertDecibelPercent(.2, row.Level);
        AssertDecibelPercent(.2, row.Peak);
        app.SetMuteFromSystem(true);
        Assert.Equal(0, row.Level); Assert.Equal(0, row.Peak);
        app.SetMuteFromSystem(false);
        AssertDecibelPercent(.2, row.Level);
        row.UpdateMeter(snapshot with { Batch = new(readings, AudioMeterModes.None) }, AudioMixerMode.Output);
        Assert.False(row.MeterAvailable);
        Assert.Equal(locale["QuickMixer_MeterUnavailableHelp"], locale.Format(row.MeterHelp));
        row.UpdateMeter(snapshot with { Batch = new([readings[1]], AudioMeterModes.Output) }, AudioMixerMode.Output);
        Assert.False(row.MeterAvailable);
        app.UpdateRoutingMetadataFromSystem(null, "replacement", "out", 1);
        row.UpdateMeter(snapshot, AudioMixerMode.Output);
        Assert.False(row.MeterAvailable); Assert.Equal(0, row.Level);
        row.UpdateMeter(null, AudioMixerMode.Output);
        Assert.False(row.MeterAvailable);
    });

    [Fact]
    public Task ReplacedSingleSession_IgnoresRetiredPeaksForMeterAndPlayingFirst() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        using var clock = new ManualTimeProvider();
        var app = new AudioSessionItem("Player", 100, false, false, processId: 42, sessionInstanceId: "retired", endpointId: "old-out");
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app);
        var retired = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "old-out", "retired", 42), .9f, 1f, false);
        var replacement = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "new-out", "current", 42), .5f, 1f, true);
        app.UpdateRoutingMetadataFromSystem(null, "current", "new-out", 1);

        AssertSample(replacement, meterAvailable: true, playing: false, level: 0);
        AssertSample(replacement with { Status = AudioMeterStatus.Unavailable, Peak = null }, meterAvailable: false, playing: false, level: 0);
        AssertSample(replacement with { IsMuted = false }, meterAvailable: true, playing: true, level: .5);

        void AssertSample(AudioMeterReading current, bool meterAvailable, bool playing, double level)
        {
            var snapshot = new AudioMeterSnapshot(1, clock.GetTimestamp(), new([retired, current], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
            row.UpdateMeter(snapshot, AudioMixerMode.Output);
            foreach (var reading in snapshot.Batch.Readings) row.CollectPlaybackSample(reading);
            row.UpdatePlaybackState(clock.GetTimestamp(), clock);
            Assert.Equal(meterAvailable, row.MeterAvailable);
            Assert.Equal(playing, row.IsPlaying);
            if (level == 0) Assert.Equal(0, row.Level);
            else AssertDecibelPercent(level, row.Level);
        }
    });

    [Fact]
    public Task MeterProjection_DoesNotCombineOneSessionsPeakWithAnotherSessionsVolume() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var app = new AudioSessionItem("Player", 100, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out", sessionCount: 2);
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app);
        var quiet = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), .9f, .1f, false);
        var loud = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "two", 42), .2f, 1f, false);
        var snapshot = new AudioMeterSnapshot(1, 0, new([quiet, loud], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        row.UpdateMeter(snapshot, AudioMixerMode.Output);
        AssertDecibelPercent(.2, row.Level);
        row.UpdateMeter(snapshot with { Batch = new([quiet with { IsMuted = true }, loud with { VolumeScalar = .5f }], AudioMeterModes.Output) }, AudioMixerMode.Output);
        AssertDecibelPercent(.1, row.Level);
        AssertDecibelPercent(.1, row.Peak);
    });

    [Fact]
    public Task MeterProjection_TrustsFreshSessionMuteAndHonorsPendingLocalMute() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        using var clock = new ManualTimeProvider();
        var app = new AudioSessionItem("Player", 50, false, false, processId: 42, isMuted: true, sessionInstanceId: "one", endpointId: "out");
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app, clock);
        var fresh = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), .8f, .5f, false);
        var frame = new AudioMeterSnapshot(1, 0, new([fresh], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        row.UpdateMeter(frame, AudioMixerMode.Output);
        AssertDecibelPercent(.4, row.Level);

        app.SetMuteFromSystem(false);
        row.ToggleMuteCommand.Execute(null);
        row.UpdateMeter(frame, AudioMixerMode.Output);
        Assert.Equal(0, row.Level);
        Assert.Equal(0, row.Peak);

        clock.Advance(TimeSpan.FromMilliseconds(251));
        row.UpdateMeter(frame, AudioMixerMode.Output);
        AssertDecibelPercent(.4, row.Level);
        row.UpdateMeter(frame with { Batch = new([fresh with { IsMuted = true }], AudioMeterModes.Output) }, AudioMixerMode.Output);
        Assert.Equal(0, row.Level);
    });

    [Fact]
    public Task MeterProjection_UsesBoundedFeedbackUntilNativeVolumeConvergesAndRejectsPartialControls() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        using var clock = new ManualTimeProvider();
        var app = new AudioSessionItem("Player", 100, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out", sessionCount: 2);
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app, clock);
        var first = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), .9f, .1f, false);
        var second = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "two", 42), .2f, 1f, false);
        var old = new AudioMeterSnapshot(1, 0, new([first, second], AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        row.UpdateMeter(old, AudioMixerMode.Output);
        row.Volume = 50;
        AssertDecibelPercent(.45, row.Level);
        row.UpdateMeter(old, AudioMixerMode.Output);
        AssertDecibelPercent(.45, row.Level);
        clock.Advance(TimeSpan.FromMilliseconds(251));
        row.UpdateMeter(old, AudioMixerMode.Output);
        AssertDecibelPercent(.2, row.Level);
        var converged = old with { Batch = new([first with { VolumeScalar = .5f }, second with { VolumeScalar = .5f }], AudioMeterModes.Output) };
        row.UpdateMeter(converged, AudioMixerMode.Output);
        AssertDecibelPercent(.45, row.Level);
        row.UpdateMeter(old with { Batch = new([first, second with { VolumeScalar = null, IsMuted = null }], AudioMeterModes.Output) }, AudioMixerMode.Output);
        Assert.False(row.MeterAvailable); Assert.Equal(0, row.Level); Assert.Equal(0, row.Peak);
    });

    [Fact]
    public Task MeterProjection_InputDoesNotDoubleApplyTheSharedMicrophoneLevelOrMute() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture(AudioMixerMode.Input);
        var mic = new AudioSessionItem("Microphone", 10, false, true, endpointId: "input");
        mic.SetMuteFromSystem(true);
        await AddAsync(fixture.Mixer, mic);
        using var row = new QuickMixerRow(fixture.Mixer, mic);
        var reading = AudioMeterReading.FromPeak(new(AudioMixerMode.Input, "input"), .01f);
        row.UpdateMeter(new(1, 0, new([reading], AudioMeterModes.Input), TimeSpan.Zero, 0, false), AudioMixerMode.Input);
        Assert.Equal("QuickMixer_InputMeterHelp", row.MeterHelp.Key);
        Assert.True(row.MeterAvailable); Assert.InRange(row.Level, 33.32, 33.34);
        mic.SetVolumeFromSystem(0);
        Assert.InRange(row.Level, 33.32, 33.34);
        Assert.True(mic.IsMuted);
    });

    [Fact]
    public Task CacheDemand_FollowsOverlappingPresentationsEvenWhenBackgroundWorkIsUnavailable() => SharedStaDispatcherHost.RunAsync(() =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: false);
        var model = harness.ViewModel;
        var sessions = TestPrivateAccess.GetField<AudioSessionService>(harness.Audio, "_sessionService");
        var cache = TestPrivateAccess.GetField<AudioSessionProcessCacheCoordinator>(sessions, "_processCacheCoordinator");
        bool Paused()
        {
            cache.Clear();
            Assert.True(cache.TryGetOrAddEntry((uint)Environment.ProcessId,
                () => AudioSessionProcessCacheCoordinator.CacheEntry.Create("Test", "Test", null), out _));
            return cache.ProcessCacheCount == 0;
        }
        model.MarkStartupVisibilityResolved();
        model.HandleWindowVisibilityChanged(false);
        Assert.True(Paused());
        using var input = model.AcquireMixerPresentation(AudioMixerMode.Input);
        Assert.False(Paused());
        using var output = model.AcquireMixerPresentation(AudioMixerMode.Output);
        input.Dispose();
        Assert.False(Paused());
        model.HandleWindowVisibilityChanged(true);
        output.Dispose();
        Assert.False(Paused());
        model.HandleWindowVisibilityChanged(false);
        Assert.True(Paused());
        using (model.AcquireMixerPresentation(AudioMixerMode.Output)) Assert.False(Paused());
        Assert.True(Paused());
        model.HandleWindowVisibilityChanged(true);
        Assert.False(Paused());
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task QuickMixerDropsUnverifiedRowsEvenWhenOpeningTheOtherMode(bool input) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: false);
        var model = harness.ViewModel;
        var mixer = model.Mixer;
        Assert.True(await mixer.ApplyRefreshResultsAsync(mixer.BeginRefreshGeneration(), null,
            [("output:primary", new AudioSessionItem("Output Volume", 50, true, false))], null, TestContext.Current.CancellationToken));
        model.HandleWindowVisibilityChanged(false, keepMixerRows: true);
        Assert.True(mixer.HasParkedRows);
        Assert.Null(mixer.GetEndpointRow(AudioMixerMode.Output));
        using var lease = model.AcquireMixerPresentation(input ? AudioMixerMode.Input : AudioMixerMode.Output);
        Assert.Empty(mixer.Sessions);
    });

    [Fact]
    public Task TrayOnlyDemand_DoesNotCreateTheOtherMixerAndSurvivesMainHide() => SharedStaDispatcherHost.RunAsync(() =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(QuickMixerTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
        AppViewModel model = harness.ViewModel;
        using var first = model.AcquireMixerPresentation(AudioMixerMode.Input);
        using var second = model.AcquireMixerPresentation(AudioMixerMode.Input);
        model.InputMixer.Sessions.Add(new("Input Volume", 50, false, true));
        model.HandleWindowVisibilityChanged(false);
        Assert.Null(TestPrivateAccess.GetField<MixerViewModel?>(model, "_mixer"));
        Assert.Equal(MixerRefreshTarget.Input, TestPrivateAccess.GetField<MixerRefreshTarget?>(model, "_mixerSessionMonitoringTarget"));
        Assert.Single(model.InputMixer.Sessions);
        first.Dispose();
        Assert.Single(model.InputMixer.Sessions);
        using (model.AcquireMixerPresentation(AudioMixerMode.Output))
            Assert.Equal(MixerRefreshTarget.Both, TestPrivateAccess.GetField<MixerRefreshTarget?>(model, "_mixerSessionMonitoringTarget"));
        second.Dispose();
        Assert.Null(TestPrivateAccess.GetField<MixerRefreshTarget?>(model, "_mixerSessionMonitoringTarget"));
        Assert.Empty(model.InputMixer.Sessions);
        Assert.Equal(0, model.SelectedSettingsTabIndex);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AppShutdownWait_IsCancellableWithoutReleasingAnActiveNativeReader(bool completed) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace("quick-mixer-shutdown");
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
        using var release = new ManualResetEventSlim(completed);
        var backend = new BlockingBackend(release);
        using var sampler = new AudioMeterSampler(() => backend);
        using var visible = sampler.AcquireVisibility(AudioMixerMode.Output);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        TestPrivateAccess.SetField(harness.ViewModel, "_quickMixerMeters", sampler);
        try
        {
            if (completed) await harness.ViewModel.StopQuickMixerMetersAsync(TestContext.Current.CancellationToken);
            else
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => harness.ViewModel.StopQuickMixerMetersAsync(new CancellationToken(true)));
                Assert.False(backend.Disposed);
                Assert.False(sampler.Completion.IsCompleted);
            }
            Assert.Null(TestPrivateAccess.GetField<AudioMeterSampler?>(harness.ViewModel, "_quickMixerMeters"));
        }
        finally { release.Set(); }
        await sampler.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(backend.Disposed);
        Assert.True(backend.Released);
    });

    [Theory]
    [InlineData(AppTheme.Dark, 8)]
    [InlineData(AppTheme.Light, 64)]
    [InlineData(AppTheme.Dark, 256)]
    public Task Layout_VirtualizesAndKeepsMidListScrollThroughLiveLanguageAndThemeChanges(AppTheme theme, int count) => WithWindow(async (window, mixer, locale) =>
    {
        await AddAsync(mixer, [.. Enumerable.Range(1, count).Select(index => new AudioSessionItem($"Application {index:D3}", 30, false, false,
            processId: (uint)index, sessionInstanceId: $"session-{index}", endpointId: "output"))]);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var content = (FrameworkElement)window.Content;
        Layout(content);
        var viewport = WpfVisualTree.Descendants(window.SessionList).OfType<ScrollContentPresenter>().First();
        int fullyVisible = WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>().Count(item =>
        {
            double top = item.TranslatePoint(new Point(0, 0), viewport).Y;
            return top >= -0.5 && top + item.ActualHeight <= viewport.ActualHeight + 0.5;
        });
        Assert.InRange(fullyVisible, 5, count);
        var scroll = WpfVisualTree.Descendants(window.SessionList).OfType<ScrollViewer>().First();
        scroll.ScrollToVerticalOffset(120); Layout(content);
        double offset = scroll.VerticalOffset;
        var realized = WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>().ToArray();
        Assert.InRange(realized.Length, 1, 10);
        Assert.All(WpfVisualTree.Descendants(window.SessionList).OfType<Slider>(), slider => Assert.True(slider.ActualWidth >= 100));
        locale.SetLanguage("es"); Layout(content);
        Assert.Equal("Mezclador rápido", window.Title);
        Assert.InRange(Math.Abs(scroll.VerticalOffset - offset), 0, 1);
        var itemsHost = WpfVisualTree.Descendants(window.SessionList).OfType<VirtualizingStackPanel>().First();
        WindowThemeHelper.ApplyThemeResources(Application.Current.Resources,
            theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark, highContrast: false);
        Layout(content);
        Assert.True(window.SessionList.IsAncestorOf(scroll));
        Assert.True(window.SessionList.IsAncestorOf(itemsHost));
        Assert.InRange(Math.Abs(scroll.VerticalOffset - offset), 0, 1);
        Assert.InRange(itemsHost.Children.Count, 1, 10);
        WpfVisualAssertions.NoBindingErrors(content);
        Assert.False(window.IsMeterPolling);
    }, theme);

    [Fact]
    public Task InputMeterHelpUpdatesInSpanishAndFitsTheFooter() => WithWindow(async (window, _, locale) =>
    {
        var help = Assert.IsType<TextBlock>(window.FindName("HelpText"));
        Assert.Equal(locale["QuickMixer_InputHelp"], help.Text);
        locale.SetLanguage("es");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Layout((FrameworkElement)window.Content);
        Assert.Contains("El medidor puede seguir activo al silenciarlo.", help.Text, StringComparison.Ordinal);
        Assert.InRange(help.DesiredSize.Height, 1, 32);
    }, mode: AudioMixerMode.Input);

    [Fact]
    public Task InputMeter_UsesMutedGrayBrushesWhileMutedAndKeepsUnavailablePrecedence() => WithWindow(async (window, mixer, _) =>
    {
        var mic = new AudioSessionItem("Microphone", 80, isOutputEndpoint: false, isInputEndpoint: true, isMuted: false, endpointId: "input-a");
        await AddAsync(mixer, mic);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        Layout(root);

        var row = page.Rows.Single();
        var reading = AudioMeterReading.FromPeak(new(AudioMixerMode.Input, "input-a"), .25f);
        row.UpdateMeter(new(1, 0, new([reading], AudioMeterModes.Input), TimeSpan.Zero, 0, false), AudioMixerMode.Input);
        Layout(root);

        var meter = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<AudioPilot.Controls.AudioLevelMeter>());
        var normalLow = Application.Current.FindResource("AudioMeterLowBrush");
        var mutedBrush = Application.Current.FindResource("MutedTextBrush");
        Assert.Same(normalLow, meter.LowLevelBrush);
        Assert.Equal(1d, meter.Opacity);
        Assert.True(row.Level > 0);

        mic.SetMuteFromSystem(true);
        Layout(root);
        Assert.Same(mutedBrush, meter.LowLevelBrush);
        Assert.Same(mutedBrush, meter.MidLevelBrush);
        Assert.Same(mutedBrush, meter.HighLevelBrush);
        Assert.Same(mutedBrush, meter.PeakBrush);
        Assert.Equal(0.72d, meter.Opacity, 6);
        Assert.True(row.Level > 0);

        row.UpdateMeter(new(2, 1, new([], AudioMeterModes.None), TimeSpan.Zero, 0, false), AudioMixerMode.Input);
        Layout(root);
        Assert.Equal(0.32d, meter.Opacity, 6);

        mic.SetMuteFromSystem(false);
        row.UpdateMeter(new(3, 2, new([reading], AudioMeterModes.Input), TimeSpan.Zero, 0, false), AudioMixerMode.Input);
        Layout(root);
        Assert.Same(normalLow, meter.LowLevelBrush);
        Assert.Equal(1d, meter.Opacity);
    }, mode: AudioMixerMode.Input);

    [Fact]
    public Task RowLabels_KeepTooltipsAndAccessibilityInSyncWithLanguageAndMute() => WithWindow(async (window, mixer, locale) =>
    {
        var endpoint = new AudioSessionItem("Output Volume", 70, isOutputEndpoint: true, isInputEndpoint: false);
        await AddAsync(mixer, endpoint);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        window.SessionList.ItemsSource = page.Rows;
        Layout((FrameworkElement)window.Content);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        var row = Assert.Single(WpfVisualTree.Descendants(window.SessionList).OfType<ListBoxItem>());
        var slider = Assert.Single(WpfVisualTree.Descendants(row).OfType<Slider>());
        var muteButton = Assert.Single(WpfVisualTree.Descendants(row).OfType<Button>(), button => button.Name == "MuteButton");
        var sessionName = Assert.Single(WpfVisualTree.Descendants(row).OfType<TextBlock>(), text => text.Name == "SessionName");
        var deviceName = Assert.Single(WpfVisualTree.Descendants(row).OfType<TextBlock>(), text => text.Name == "DeviceName");
        var deviceButton = Assert.Single(WpfVisualTree.Descendants(row).OfType<Button>(),
            button => button.Command == AudioPilot.Controls.RoutingDeviceComboBox.PickDevice);

        void AssertLabels(string muteKey)
        {
            Assert.Equal(locale["Mixer_OutputVolume"], sessionName.Text);
            Assert.Equal(sessionName.Text, AutomationProperties.GetName(slider));
            Assert.Equal(locale.FormatKey(muteKey, endpoint.DisplayLabel), AutomationProperties.GetName(muteButton));
            Assert.Equal(sessionName.Text, HoverText(sessionName));
            Assert.Equal(locale["Mixer_DeviceUnavailable"], deviceName.Text);
            Assert.Equal(deviceName.Text, HoverText(deviceButton));
            Assert.Equal(deviceName.Text, AutomationProperties.GetName(deviceButton));
            Assert.Equal(AutomationProperties.GetName(muteButton), HoverText(muteButton));
        }

        static string? HoverText(FrameworkElement element) => Assert.Single(Interaction.GetBehaviors(element).OfType<HoverInfoPopupBehavior>()).Text;

        AssertLabels("QuickMixer_Mute");
        locale.SetLanguage("es");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        AssertLabels("QuickMixer_Mute");
        endpoint.SetMuteFromSystem(true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        AssertLabels("QuickMixer_Unmute");
    });

    [Fact]
    public Task Refresh_PreservesBottomAlignmentWhenViewportHeightChanges() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, [.. Enumerable.Range(1, 64).Select(index => new AudioSessionItem($"Application {index}", 30, false, false, processId: (uint)index))]);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        TestPrivateAccess.SetField(window, "_page", page);
        TestPrivateAccess.SetField<IDisposable>(window, "_presentation", new TestLease());
        window.SessionList.ItemsSource = page.Rows;
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var scroll = WpfVisualTree.Descendants(window.SessionList).OfType<ScrollViewer>().First();
        scroll.ScrollToEnd(); root.UpdateLayout();
        TestPrivateAccess.SetField(window, "_scroll", scroll);
        TestPrivateAccess.InvokeNonPublic(window, "SaveViewState");
        Assert.True(page.WasAtBottom);
        root.Measure(new Size(460, 420)); root.Arrange(new Rect(0, 0, 460, 420)); root.UpdateLayout();
        Assert.InRange(Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset), 0, 1);
        await TestPrivateAccess.InvokeNonPublicTask(window, "RefreshAsync");
        root.UpdateLayout();
        Assert.Empty(window.StatusText.Text);
        Assert.InRange(Math.Abs(scroll.ScrollableHeight - scroll.VerticalOffset), 0, 1);
    });

    [Fact]
    public Task Refresh_DoesNotUndoScrollingPerformedWhileTheReadIsPending()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return WithWindow(async (window, mixer, _) =>
        {
            await AddAsync(mixer, [.. Enumerable.Range(1, 64).Select(index => new AudioSessionItem($"Application {index}", 30, false, false, processId: (uint)index))]);
            using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
            TestPrivateAccess.SetField(window, "_page", page);
            TestPrivateAccess.SetField<IDisposable>(window, "_presentation", new TestLease());
            window.SessionList.ItemsSource = page.Rows;
            var root = (FrameworkElement)window.Content;
            Layout(root);
            var scroll = WpfVisualTree.Descendants(window.SessionList).OfType<ScrollViewer>().First();
            TestPrivateAccess.SetField(window, "_scroll", scroll);
            scroll.ScrollToVerticalOffset(120); root.UpdateLayout();
            TestPrivateAccess.InvokeNonPublic(window, "SaveViewState");
            Task refresh = TestPrivateAccess.InvokeNonPublicTask(window, "RefreshAsync");
            scroll.ScrollToVerticalOffset(480); root.UpdateLayout();
            double newerOffset = scroll.VerticalOffset;
            pending.SetResult();
            await refresh;
            root.UpdateLayout();
            Assert.InRange(Math.Abs(scroll.VerticalOffset - newerOffset), 0, 1);
        }, refresh: (_, _, _) => pending.Task);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ProductionFlyout_PinSurvivesDeactivationButExplicitCloseReleasesDemand(bool pinned) => WithWindow((window, _, _) =>
    {
        bool closed = false;
        var presentation = new TestLease();
        var meter = new TestLease();
        TestPrivateAccess.SetField<IDisposable>(window, "_presentation", presentation);
        TestPrivateAccess.SetField<IDisposable>(window, "_meterLease", meter);
        window.KeepOpenToggle.IsChecked = pinned;
        window.Closed += (_, _) => closed = true;
        TestPrivateAccess.SetField(window, "_ready", true);
        TestPrivateAccess.InvokeNonPublic(window, "OnWindowDeactivated", null, EventArgs.Empty);
        Assert.Equal(!pinned, closed);
        Assert.Equal(!pinned, presentation.Disposed);
        Assert.Equal(!pinned, meter.Disposed);
        if (pinned) window.Dismiss();
        Assert.True(closed);
        Assert.True(presentation.Disposed); Assert.True(meter.Disposed);
        Assert.False(window.IsMeterPolling);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ManualRefreshDuringOpen_CoalescesAndRespectsClose(bool close)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<bool> reads = [];
        return WithWindow(async (window, mixer, _) =>
        {
            using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
            TestPrivateAccess.SetField(window, "_page", page);
            TestPrivateAccess.SetField<IDisposable>(window, "_presentation", new TestLease());
            Task opening = TestPrivateAccess.InvokeNonPublicTask(window, "RefreshAsync");
            for (int i = 0; i < 5; i++)
                await TestPrivateAccess.InvokeNonPublicTask(window, "RefreshFromUserAsync");
            Assert.False(Assert.Single(reads));
            if (close) window.Close();
            pending.SetResult();
            await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (close) Assert.False(Assert.Single(reads));
            else Assert.Equal([false, true], reads);
        }, refresh: (_, manual, _) =>
        {
            reads.Add(manual);
            return reads.Count == 1 ? pending.Task : Task.CompletedTask;
        });
    }

    [Fact]
    public Task Close_DetachesAnUncooperativeRefreshAndReleasesPresentation()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken captured = default;
        return WithWindow(async (window, mixer, _) =>
        {
            var lease = new TestLease();
            TestPrivateAccess.SetField<IDisposable>(window, "_presentation", lease);
            Task refresh = TestPrivateAccess.InvokeNonPublicTask(window, "RefreshAsync");
            Assert.True(captured.CanBeCanceled);
            window.Close();
            await refresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(captured.IsCancellationRequested);
            Assert.True(lease.Disposed);
            Assert.False(window.IsMeterPolling);
            Assert.False(pending.Task.IsCompleted);
            pending.SetResult();
        }, refresh: (_, _, token) => { captured = token; return pending.Task; });
    }

    [Fact]
    public Task OutputMeter_UsesDecibelScaleWithInstantAttackAndTimedRelease() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        using var clock = new ManualTimeProvider();
        var app = new AudioSessionItem("Player", 100, false, false, processId: 42, sessionInstanceId: "one", endpointId: "out");
        await AddAsync(fixture.Mixer, app);
        using var row = new QuickMixerRow(fixture.Mixer, app, clock);
        AudioMeterSnapshot Frame(float peak) => new(1, clock.GetTimestamp(),
            new([AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "out", "one", 42), peak, 1f, false)], AudioMeterModes.Output),
            TimeSpan.Zero, 0, false);

        // A -20 dBFS signal fills two thirds of the bar instead of the one tenth a linear scale shows.
        row.UpdateMeter(Frame(.1f), AudioMixerMode.Output);
        Assert.InRange(row.Level, 66.6, 66.7);

        row.UpdateMeter(Frame(1f), AudioMixerMode.Output);
        Assert.Equal(100, row.Level, 6);
        Assert.Equal(100, row.Peak, 6);

        // The live bar releases at 48 dB/s while the peak marker holds for 350 ms, then decays at 55 dB/s.
        clock.Advance(TimeSpan.FromMilliseconds(250));
        row.UpdateMeter(Frame(.001f), AudioMixerMode.Output);
        Assert.Equal(AudioMeterPresentation.DbToPercent(-12), row.Level, 6);
        Assert.Equal(100, row.Peak, 6);

        clock.Advance(TimeSpan.FromMilliseconds(350));
        row.UpdateMeter(Frame(.001f), AudioMixerMode.Output);
        Assert.Equal(AudioMeterPresentation.DbToPercent(-28.8), row.Level, 6);
        Assert.Equal(AudioMeterPresentation.DbToPercent(-13.75), row.Peak, 6);

        // A volume edit resets the envelopes so a stale bar never hides the effect of the control.
        app.SetVolumeFromSystem(50);
        row.UpdateMeter(Frame(.5f), AudioMixerMode.Output);
        AssertDecibelPercent(.5, row.Level);
    });

    [Theory]
    [InlineData("en", Key.Right, Key.Left)]
    [InlineData("ar", Key.Left, Key.Right)]
    public Task RowKeyboard_AdjustsVolumeMutesPinsAndMovesBetweenRows(string language, Key increase, Key decrease) => WithWindow(async (window, mixer, locale) =>
    {
        locale.SetLanguage(language);
        string key = new('B', 64);
        var master = new AudioSessionItem("Output Volume", 50, isOutputEndpoint: true, isInputEndpoint: false);
        var music = new AudioSessionItem("Music", 40, false, false, processId: 41) { MixerPinKey = key };
        var chat = new AudioSessionItem("Chat", 60, false, false, processId: 42);
        await AddAsync(mixer, master, music, chat);
        // Simulate the pointer or focus resting on an app row, which holds passive reordering.
        bool held = false;
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher, isOrderHeld: () => held);
        TestPrivateAccess.GetField<Dictionary<AudioMixerMode, QuickMixerPage>>(window, "_pages").Add(AudioMixerMode.Output, page);
        BindPage(window, page);
        var root = (FrameworkElement)window.Content;
        Layout(root);
        held = true;
        var musicRow = page.Rows.Single(row => ReferenceEquals(row.Source, music));
        var chatRow = page.Rows.Single(row => ReferenceEquals(row.Source, chat));
        Assert.Equal([master, chat, music], page.Rows.Select(row => row.Source));
        Assert.Equal([false, true, false], page.Rows.Select(row => row.ShowSectionDivider));

        window.SessionList.SelectedItem = musicRow;
        Layout(root);
        var container = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(musicRow));
        Button PinButton(QuickMixerRow row) => Assert.Single(WpfVisualTree.Descendants(
            Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(row))).OfType<Button>(),
            button => button.Name == "PinAppButton");
        // The pin takes no space on idle rows, so long names keep their full width.
        Assert.Equal(Visibility.Visible, PinButton(musicRow).Visibility);
        Assert.Equal(Visibility.Collapsed, PinButton(chatRow).Visibility);
        Assert.True(RaiseKey(container, increase).Handled);
        Assert.Equal(41, music.Volume);
        Assert.True(RaiseKey(container, decrease).Handled);
        Assert.True(RaiseKey(container, decrease).Handled);
        RaiseKey(container, decrease, up: true);
        Assert.Equal(39, music.Volume);
        Assert.Equal(60, chat.Volume);

        Assert.True(RaiseKey(container, Key.Space).Handled);
        Assert.True(music.IsMuted);
        Assert.True(RaiseKey(container, Key.M).Handled);
        Assert.False(music.IsMuted);

        Assert.True(RaiseKey(container, Key.P).Handled);
        Assert.True(musicRow.IsPinnedApp);
        Assert.Equal(locale["QuickMixer_UnpinApp"], locale.Format(musicRow.PinLabel));
        // The explicit pin moves the app immediately even though passive reordering is held,
        // and the app stays selected at its new position.
        Assert.Equal([master, music, chat], page.Rows.Select(row => row.Source));
        Assert.Same(musicRow, window.SessionList.SelectedItem);
        Assert.True(musicRow.ShowSectionDivider);
        Assert.False(chatRow.ShowSectionDivider);
        Layout(root);
        Assert.False(RaiseKey(Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(page.Rows[0])), Key.P).Handled);

        Layout(root);
        container = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(musicRow));
        var slider = Assert.Single(WpfVisualTree.Descendants(container).OfType<Slider>());
        Assert.True(RaiseKey(slider, Key.Down).Handled);
        Assert.Same(chatRow, window.SessionList.SelectedItem);
        Assert.Equal(39, music.Volume);
        Layout(root);
        var chatSlider = Assert.Single(WpfVisualTree.Descendants(
            Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(chatRow))).OfType<Slider>());
        Assert.True(RaiseKey(chatSlider, Key.Up).Handled);
        Assert.Same(musicRow, window.SessionList.SelectedItem);
        Assert.Equal(60, chat.Volume);
        window.SessionList.SelectedItem = chatRow;
        Layout(root);
        Assert.Equal(Visibility.Visible, PinButton(musicRow).Visibility);

        // Group selection takes AutomationProperties.ItemStatus precedence over pinned state,
        // and deactivation ends an in-flight keyboard volume edit so later keys still move the group.
        window.SessionList.SelectedItem = musicRow;
        Layout(root);
        container = Assert.IsType<ListBoxItem>(window.SessionList.ItemContainerGenerator.ContainerFromItem(musicRow));
        Assert.Equal(locale["QuickMixer_AppPinned"], System.Windows.Automation.AutomationProperties.GetItemStatus(container));
        musicRow.SelectApplication(extend: true);
        chatRow.SelectApplication(extend: true);
        Layout(root);
        Assert.Equal(locale["Message_SelectedForGroupVolumeAndMute"], System.Windows.Automation.AutomationProperties.GetItemStatus(container));

        Assert.True(RaiseKey(container, increase).Handled);
        Assert.Equal(40, music.Volume);
        Assert.Equal(61, chat.Volume);
        TestPrivateAccess.InvokeNonPublic(window, "OnWindowDeactivated", window, EventArgs.Empty);
        Assert.Null(TestPrivateAccess.GetField(window, "_keyboardVolumeRow"));
        Assert.True(RaiseKey(container, increase).Handled);
        RaiseKey(container, increase, up: true);
        Assert.Equal(41, music.Volume);
        Assert.Equal(62, chat.Volume);

        // Clicking blank background resets focus to the window, and Up/Down resume list navigation.
        ((UIElement)window.Content).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseDownEvent,
        });
        Assert.Same(window, FocusManager.GetFocusedElement(window));
        Assert.True(RaiseKey(window, Key.Down).Handled);
        Assert.Same(chatRow, window.SessionList.SelectedItem);
    });

    [Fact]
    public Task FindUpdatesEmptyMessageWhenMatchingSessionsStartAndStop() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, new AudioSessionItem("Chat", 50, false, false, processId: 41));
        using var page = new QuickMixerPage(mixer, window.Dispatcher);
        BindPage(window, page);
        TestPrivateAccess.SetField(window, "_ready", true);
        ApplicationCommands.Find.Execute(null, window);
        window.SearchBox.Text = "music";
        Assert.Equal(Visibility.Visible, window.SearchEmpty.Visibility);

        await AddAsync(mixer, new AudioSessionItem("Music", 40, false, false, processId: 42));
        page.Synchronize();
        Assert.Single(window.SessionList.Items);
        Assert.Equal(Visibility.Collapsed, window.SearchEmpty.Visibility);

        await mixer.ApplyRefreshResultsAsync(0, ["pid:42"], null, null, TestContext.Current.CancellationToken);
        page.Synchronize();
        Assert.Single(page.Rows);
        Assert.True(window.SessionList.Items.IsEmpty);
        Assert.Equal(Visibility.Visible, window.SearchEmpty.Visibility);
    });

    [Fact]
    public Task FindJumpsBetweenMatchesWithoutChangingAppGroups() => WithWindow(async (window, mixer, _) =>
    {
        var master = new AudioSessionItem("Output Volume", 50, isOutputEndpoint: true, isInputEndpoint: false);
        var first = new AudioSessionItem("Music One", 45, false, false, processId: 42);
        var second = new AudioSessionItem("Music Two", 50, false, false, processId: 43);
        var chat = new AudioSessionItem("Chat", 60, false, false, processId: 44);
        await AddAsync(mixer, master, first, second, chat);
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        TestPrivateAccess.SetField(window, "_ready", true);
        Layout((FrameworkElement)window.Content);
        var chatRow = page.Rows.Single(row => ReferenceEquals(row.Source, chat));
        Assert.True(chatRow.ShowSectionDivider);
        chatRow.SelectApplicationCommand.Execute(null);
        first.IsGroupSelected = true;

        Assert.Equal(Visibility.Collapsed, window.SearchPanel.Visibility);
        ApplicationCommands.Find.Execute(null, window);
        Assert.Equal(Visibility.Visible, window.SearchPanel.Visibility);
        window.SearchBox.Text = "zzz";
        Assert.True(window.SessionList.Items.IsEmpty);
        Assert.Equal(Visibility.Visible, window.SearchEmpty.Visibility);
        window.SearchBox.Text = "chat";
        Assert.False(chatRow.ShowSectionDivider);
        Assert.Same(chatRow, Assert.Single(window.SessionList.Items));
        window.SearchBox.Text = "music";
        Assert.Equal(Visibility.Collapsed, window.SearchEmpty.Visibility);
        Assert.Equal(2, window.SessionList.Items.Count);
        Assert.Same(first, Assert.IsType<QuickMixerRow>(window.SessionList.SelectedItem).Source);
        var source = new TestKeyboardSource();
        var next = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.SearchBox.RaiseEvent(next);
        Assert.True(next.Handled);
        Assert.Same(second, Assert.IsType<QuickMixerRow>(window.SessionList.SelectedItem).Source);
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.SearchBox.RaiseEvent(escape);
        Assert.True(escape.Handled);
        Assert.Equal(Visibility.Collapsed, window.SearchPanel.Visibility);
        Assert.True(chatRow.ShowSectionDivider);
        Assert.True(chatRow.IsGroupSelected);
        Assert.Equal(1, page.SelectedApplicationCount);
        Assert.True(first.IsGroupSelected);
        Assert.False(chat.IsGroupSelected);
        Assert.Equal(4, window.SessionList.Items.Count);

        window.FilterAppsItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(Visibility.Visible, window.SearchPanel.Visibility);
        window.SearchBox.Text = "chat";
        Assert.Same(chatRow, Assert.Single(window.SessionList.Items));
        window.CloseSearchButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Collapsed, window.SearchPanel.Visibility);
        Assert.Empty(window.SearchBox.Text);
        Assert.Equal(4, window.SessionList.Items.Count);
        Assert.True(chatRow.IsGroupSelected);
    });

    [Fact]
    public Task EscapeClearsTheGroupThenClosesButVolumeNavigationIsNotIntercepted() => WithWindow(async (window, mixer, _) =>
    {
        await AddAsync(mixer, new AudioSessionItem("Music", 40, false, false, processId: 41));
        using var page = new QuickMixerPage(mixer, Dispatcher.CurrentDispatcher);
        BindPage(window, page);
        page.Rows[0].SelectApplicationCommand.Execute(null);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        var source = new TestKeyboardSource();
        var right = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Right) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(right);
        Assert.False(right.Handled); Assert.False(closed);
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(escape);
        Assert.True(escape.Handled); Assert.False(closed);
        Assert.Equal(0, page.SelectedApplicationCount);
        escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(escape);
        Assert.True(escape.Handled); Assert.True(closed);
    });

    [Fact]
    public Task QuickMixerRow_UpdateMeter_ReevaluatesWhenEndpointIdChangesOnSameSnapshot() => WithWindow(async (_, mixer, _) =>
    {
        var master = new AudioSessionItem("Output Volume", 100, isOutputEndpoint: true, isInputEndpoint: false, isMuted: false, endpointId: "endpoint-a");
        await AddAsync(mixer, master);
        using var row = new QuickMixerRow(mixer, master);

        AudioMeterReading first = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint-a"), 0.25f);
        AudioMeterReading second = AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "endpoint-b"), 0.75f);
        var snapshot = new AudioMeterSnapshot(1, 0, new([first, second], AudioMeterModes.Output), TimeSpan.Zero, 0, false);

        row.UpdateMeter(snapshot, AudioMixerMode.Output);
        AssertDecibelPercent(.25, row.Level);

        master.UpdateRoutingMetadataFromSystem(null, string.Empty, "endpoint-b", sessionCount: 1, endpointName: "Headphones");
        row.UpdateMeter(snapshot, AudioMixerMode.Output);
        AssertDecibelPercent(.75, row.Level);
    });

    [Fact]
    public Task QuickMixer_LiveHotplugUpdatesEmptyStatusText() => WithWindow(async (window, mixer, locale) =>
    {
        var master = new AudioSessionItem("Output Volume", 100, isOutputEndpoint: true, isInputEndpoint: false, isMuted: false, endpointId: "endpoint-a");
        using var page = new QuickMixerPage(mixer, window.Dispatcher);
        BindPage(window, page);
        await AddAsync(mixer, master);
        page.Synchronize();
        Assert.Equal(string.Empty, window.StatusText.Text);

        await mixer.ApplyRefreshResultsAsync(0, ["output:primary"], null, null, TestContext.Current.CancellationToken);
        page.Synchronize();
        Assert.Equal(locale["QuickMixer_Empty"], window.StatusText.Text);
    });

    [Fact]
    public Task WorkAreaConstraints_RespectUpdatedPinModeConstraints() => WithWindow((window, _, _) =>
    {
        DialogWindowHelper.SetBaseSizeConstraints(window, 0, 0, double.PositiveInfinity, double.PositiveInfinity);
        DialogWindowHelper.ApplyWorkAreaConstraints(window, new(1200, 800), 1.0);
        Assert.Equal(0, window.MinWidth);
        Assert.Equal(0, window.MinHeight);

        window.ResizeMode = ResizeMode.CanResizeWithGrip;
        DialogWindowHelper.SetBaseSizeConstraints(window, 360, 300, double.PositiveInfinity, double.PositiveInfinity);
        DialogWindowHelper.ApplyWorkAreaConstraints(window, new(1200, 800), 1.0);
        Assert.Equal(360, window.MinWidth);
        Assert.Equal(300, window.MinHeight);
        Assert.True(double.IsPositiveInfinity(window.MaxWidth));
        return Task.CompletedTask;
    });

    private static async Task AddAsync(MixerViewModel mixer, params AudioSessionItem[] rows)
    {
        static string Id(AudioSessionItem row) => row.IsOutputEndpoint ? "output:primary" : row.IsInputEndpoint ? "input:primary" : row.IsSystemSounds ? "system:sounds" : $"pid:{row.ProcessId}";
        await mixer.ApplyRefreshResultsAsync(0, null, [.. rows.Select(row => (Id(row), row))], null, TestContext.Current.CancellationToken);
        foreach (var row in rows) mixer.DetachOwnedVolumeChangedHandler(Id(row), row);
    }

    private static void CaptureMenu(ContextMenu menu, string variable, string name)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(menu);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SaveMixAsRoutineMenuUsesCurrentLanguage(AppTheme theme) => WithWindow(async (window, _, locale) =>
    {
        await TestPrivateAccess.GetField<QuickPanelWindowController>(window, "_layout").PrepareAsync();
        var menu = window.MixerOptionsMenu;
        menu.PlacementTarget = window.WindowOptionsButton;
        LocalizationContext.SetService(menu, locale);
        foreach (LanguageOption option in LocalizationService.Languages)
        {
            if (option.Code == "System") continue;
            locale.SetLanguage(option.Code);
            // Let translated headers and shared columns finish measuring before taking
            // the popup's actual size. An offscreen menu has no PopupRoot to do this.
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            for (int pass = 0; pass < 2; pass++)
            {
                menu.Measure(new Size(320, double.PositiveInfinity));
                menu.Arrange(new Rect(menu.DesiredSize));
                menu.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            }
            Assert.Equal(menu.DesiredSize.Width, menu.ActualWidth);
            Assert.Equal(locale["QuickMixer_FindApps"], window.FilterAppsItem.Header);
            Assert.Equal("Ctrl+F", window.FilterAppsItem.InputGestureText);
            Assert.Equal(locale["QuickMixer_CloseSearch"], AutomationProperties.GetName(window.CloseSearchButton));
            Assert.Equal(locale["Mix_SaveAsRoutine"], window.SaveMixItem.Header);
            Assert.True(window.SaveMixItem.ActualHeight >= 30);
            Assert.InRange(window.SaveMixItem.ActualWidth, 1, menu.ActualWidth);
            CaptureMenu(menu, "AUDIOPILOT_FEATURE_SHOTS", $"quick-{theme}-{option.Code}.png");
        }
    }, theme, openMainWindow: static () => { }, saveMix: static () => Task.CompletedTask);

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public Task SaveMixAsRoutineIsOnlyAvailableForPlayback(AudioMixerMode mode)
    {
        int opened = 0;
        return WithWindow((window, _, _) =>
        {
            Assert.Equal(mode == AudioMixerMode.Output ? Visibility.Visible : Visibility.Collapsed, window.SaveMixItem.Visibility);
            window.SaveMixItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(mode == AudioMixerMode.Output ? 1 : 0, opened);
            return Task.CompletedTask;
        }, mode: mode, saveMix: () => { opened++; return Task.CompletedTask; });
    }

    [Fact]
    public async Task OpenAudioPilotOption_IsVisibleOnlyWhenWired_AndDismissesUnpinnedMixer()
    {
        await WithWindow((window, _, _) =>
        {
            Assert.Equal(Visibility.Collapsed, window.OpenMainWindowItem.Visibility);
            Assert.Equal(Visibility.Collapsed, window.OpenMainWindowSeparator.Visibility);
            return Task.CompletedTask;
        });

        int opened = 0;
        await WithWindow((window, _, _) =>
        {
            Assert.Equal(Visibility.Visible, window.OpenMainWindowItem.Visibility);
            Assert.Equal(Visibility.Visible, window.OpenMainWindowSeparator.Visibility);
            TestPrivateAccess.InvokeNonPublic(window, "OnOpenMainWindow", window.OpenMainWindowItem, new RoutedEventArgs());
            Assert.Equal(1, opened);
            Assert.True(TestPrivateAccess.GetField<bool>(window, "_closed"));
            return Task.CompletedTask;
        }, openMainWindow: () => opened++);
    }

    [Fact]
    public Task QuickMixerRow_PushesClampedVolumeBackWhenOutputVolumeCapRejectsHigherSliderValue() =>
        SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var fixture = new MixerTestFixture(AudioMixerMode.Output, Dispatcher.CurrentDispatcher);
            fixture.Audio.ConfigureOutputVolumeCaps([new CycleDevice { Id = "out-1", Name = "Headphones", MaxVolumePercent = 40m }]);
            var master = new AudioSessionItem(
                "Output Volume",
                40f,
                isOutputEndpoint: true,
                isInputEndpoint: false,
                endpointId: "out-1",
                endpointName: "Headphones");
            await fixture.Mixer.ApplyRefreshResultsAsync(0, null, [("output:primary", master)], null, TestContext.Current.CancellationToken);
            fixture.Mixer.DetachOwnedVolumeChangedHandler("output:primary", master);

            using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
            QuickMixerRow row = Assert.Single(page.Rows);
            int volumeNotifications = 0;
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(QuickMixerRow.Volume))
                {
                    volumeNotifications++;
                }
            };

            row.Volume = 80f;
            await Dispatcher.CurrentDispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);

            Assert.Equal(40f, row.Volume);
            Assert.True(volumeNotifications >= 1, "Expected QuickMixerRow to re-notify Volume so TwoWay Slider snaps back to the cap.");
        });

    private static Task WithWindow(Func<QuickMixerWindow, MixerViewModel, LocalizationService, Task> action, AppTheme theme = AppTheme.Dark,
        Func<AudioMixerMode, bool, CancellationToken, Task>? refresh = null, AudioMixerMode mode = AudioMixerMode.Output,
        ApplicationRoutingOperations? routing = null, QuickPanelLayoutStore? layouts = null, IAppDialogService? dialogs = null,
        Func<bool>? canPresent = null, Action? openMainWindow = null, Func<Task>? saveMix = null)
        => SharedStaDispatcherHost.RunAsync(async () =>
        {
            var application = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = application.Resources;
            Window? previousWindow = application.MainWindow;
            var resources = new ResourceDictionary
            {
                ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
                ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter()
            };
            resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative) });
            application.Resources = resources;
            using var fixture = new MixerTestFixture(mode, routing: routing);
            using var sampler = new AudioMeterSampler(() => throw new InvalidOperationException("Off-screen layout must not activate native meters."));
            var locale = new LocalizationService("en");
            var window = new QuickMixerWindow(_ => fixture.Mixer, _ => new TestLease(), refresh ?? ((_, _, _) => Task.CompletedTask), sampler, 0,
                mode, localization: locale, layouts: layouts, dialogs: dialogs, canPresent: canPresent, openMainWindow: openMainWindow, readModifiers: static () => ModifierKeys.None, saveMix: saveMix);
            try { WindowThemeResolver.ApplyWindowTheme(window, theme); await action(window, fixture.Mixer, locale); }
            finally { window.Close(); application.Resources = previous; application.MainWindow = previousWindow; }
        });

    private static void BindPage(QuickMixerWindow window, QuickMixerPage page)
    {
        TestPrivateAccess.SetField(window, "_page", page);
        window.BindInteractionPage(page);
    }

    private static void Layout(FrameworkElement root) { root.Measure(new Size(460, 500)); root.Arrange(new Rect(0, 0, 460, 500)); root.UpdateLayout(); }
    private static void AssertDecibelPercent(double linear, double actual) => Assert.Equal(AudioMeterPresentation.ToPercent(linear), actual, 6);
    private static KeyEventArgs RaiseKey(UIElement target, Key key, bool up = false)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, key)
        {
            RoutedEvent = up ? Keyboard.PreviewKeyUpEvent : Keyboard.PreviewKeyDownEvent,
        };
        target.RaiseEvent(args);
        return args;
    }
    private sealed class TestLease : IDisposable { internal bool Disposed; public void Dispose() => Disposed = true; }
    private sealed class BlockingBackend(ManualResetEventSlim release) : IAudioMeterBackend
    {
        internal TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Disposed, Released;
        public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            Released = release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            return new([], modes);
        }
        public void Dispose() => Disposed = true;
    }
}
