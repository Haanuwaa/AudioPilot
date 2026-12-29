using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class QuickMixerWindow : Window
{
    private readonly Func<AudioMixerMode, MixerViewModel> _getMixer;
    private readonly Func<AudioMixerMode, IDisposable> _acquirePresentation;
    private readonly Func<AudioMixerMode, bool, CancellationToken, Task> _refresh;
    private readonly AudioMeterSampler _meters;
    private readonly nint _previousWindow;
    private Func<bool>? _canPresent;
    private readonly bool _dismissOnDeactivate;
    private readonly Dictionary<AudioMixerMode, QuickMixerPage> _pages = [];
    private readonly CancellationTokenSource _lifetime = new();
    private MixerAppIconProvider? _icons;
    private readonly DispatcherTimer _meterTimer;
    private readonly DialogWorkAreaLifetime _workArea;
    private readonly QuickPanelWindowController _layout;
    private readonly QuickPanelLayoutStore? _layouts;
    private readonly IAppDialogService? _dialogs;
    private readonly Action? _openMainWindow;
    private readonly Func<Task>? _saveMix;
    private QuickMixerPreferences _preferences = QuickMixerPreferences.Default;
    private QuickMixerRow? _pinMenuRow;
    private QuickMixerRow? _keyboardVolumeRow;
    private IDisposable? _presentation, _meterLease;
    private CancellationTokenSource? _refreshCancellation;
    private QuickMixerPage? _page;
    private QuickMixerPage? _observedRowsPage;
    private VirtualizingStackPanel? _itemsHost;
    private ScrollViewer? _scroll;
    private bool _ready, _closed, _restoring, _confirmingReset, _refreshFailed, _systemSuspended;
    private bool _manualRefreshPending;
    private int _refreshRevision;
    private long _holdOrderUntil;
    internal AudioMixerMode Mode => MixerTabs.SelectedIndex == 1 ? AudioMixerMode.Input : AudioMixerMode.Output;
    internal bool IsMeterPolling => _meterTimer.IsEnabled;
    internal bool IsPinned => _layout.IsPinned;
    internal void FlushPendingLayoutSave() => _layout.FlushPendingSave();

    private readonly Func<ModifierKeys> _readModifiers;

    internal QuickMixerWindow(Func<AudioMixerMode, MixerViewModel> getMixer, Func<AudioMixerMode, IDisposable> acquirePresentation,
        Func<AudioMixerMode, bool, CancellationToken, Task> refresh, AudioMeterSampler meters, nint previousWindow,
        AudioMixerMode mode = AudioMixerMode.Output, LocalizationService? localization = null, bool dismissOnDeactivate = true,
        QuickPanelLayoutStore? layouts = null, AppViewModel? muteControls = null, IAppDialogService? dialogs = null, Func<bool>? canPresent = null, Action? openMainWindow = null,
        Func<ModifierKeys>? readModifiers = null, Func<Task>? saveMix = null)
    {
        _readModifiers = readModifiers ?? (() => Keyboard.Modifiers);
        _getMixer = getMixer;
        _acquirePresentation = acquirePresentation;
        _refresh = refresh;
        _meters = meters;
        _previousWindow = previousWindow;
        _dismissOnDeactivate = dismissOnDeactivate;
        _layouts = layouts;
        _dialogs = dialogs;
        _canPresent = canPresent;
        _openMainWindow = openMainWindow;
        _saveMix = saveMix;
        InitializeComponent();
        BrowserPlayers.FocusFallback = () => RefreshButton.Focus();
        if (_openMainWindow == null)
        {
            OpenMainWindowItem.Visibility = Visibility.Collapsed;
            OpenMainWindowSeparator.Visibility = Visibility.Collapsed;
        }
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        if (muteControls != null)
        {
            DeafenToggle.DataContext = muteControls;
            DeafenToggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(AppViewModel.Deafen)) { Mode = BindingMode.TwoWay });
        }
        else DeafenToggle.IsEnabled = false;
        SessionList.PreviewMouseDown += OnListPointerInput;
        SessionList.PreviewMouseMove += OnListPointerInput;
        SessionList.PreviewMouseWheel += OnListPointerInput;
        SessionList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        SessionList.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnRowButtonClick));
        SessionList.LostKeyboardFocus += OnListLostKeyboardFocus;
        ((INotifyCollectionChanged)SessionList.Items).CollectionChanged += OnFilteredItemsChanged;
        VirtualizingStackPanel.AddCleanUpVirtualizedItemHandler(SessionList, OnRowVirtualized);
        LocalizationContext.SetService(this, localization ?? LocalizationService.Default);
        MixerTabs.SelectedIndex = mode == AudioMixerMode.Input ? 1 : 0;
        UpdateSortMenu();
        LocalizationContext.SetText(HelpText, TextBlock.TextProperty, new(mode == AudioMixerMode.Input ? "QuickMixer_InputHelp" : "QuickMixer_Help"));
        WindowThemeResolver.ApplyOwnerOrMainWindowTheme(this);
        Opacity = 0;
        if (canPresent != null) ShowActivated = false;
        _layout = new(this, KeepOpenToggle, AlwaysOnTopItem, ResizeWindowItem, QuickPanelKind.Mixer,
            () => QuickPanelPlacement.Position(this, _previousWindow, 460, 500), layouts);
        _meterTimer = new(DispatcherPriority.Render, Dispatcher) { Interval = AudioMeterPresentation.RefreshInterval };
        _meterTimer.Tick += MeterTick;
        SourceInitialized += (_, _) => QuickPanelPlacement.Position(this, _previousWindow, 460, 500);
        _workArea = new(this);
        Loaded += OnLoaded;
        Activated += (_, _) => _page?.RefreshRoutingOnActivation();
        IsVisibleChanged += (_, _) => { if (_ready && !_closed) { if (IsVisible && !_systemSuspended && WindowState != WindowState.Minimized) ActivatePage(); else Suspend(); } };
        StateChanged += (_, _) => { if (_ready && !_closed) { if (WindowState == WindowState.Minimized) Suspend(); else if (!_systemSuspended && !_meterTimer.IsEnabled) ActivatePage(); } };
        Closing += (_, _) => { _closed = true; Suspend(); };
        Closed += (_, _) =>
        {
            _endpointPicker?.Closed -= PickerClosed;
            _endpointPicker = null;
            _meterTimer.Tick -= MeterTick;
            SessionList.LostKeyboardFocus -= OnListLostKeyboardFocus;
            ((INotifyCollectionChanged)SessionList.Items).CollectionChanged -= OnFilteredItemsChanged;
            _layout.Dispose();
            _workArea.Dispose();
            _lifetime.Cancel();
            _lifetime.Dispose();
            _icons?.Dispose();
            foreach (var page in _pages.Values) page.Dispose();
            _pages.Clear();
            BindingOperations.ClearBinding(DeafenToggle, ToggleButton.IsCheckedProperty);
            DeafenToggle.DataContext = null;
            BindInteractionPage(null);
            _page = null; _itemsHost = null; _scroll = null;
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready || _closed) return;
        try
        {
            Task prepareLayout = _layout.PrepareAsync();
            Task<QuickMixerPreferences>? loadPreferences = _layouts?.LoadMixerPreferencesAsync(_lifetime.Token);
            await prepareLayout;
            if (_closed) return;
            if (loadPreferences != null)
            {
                try { _preferences = await loadPreferences; }
                catch (OperationCanceledException) when (_closed) { return; }
            }
            if (_closed) return;
            UpdateSortMenu();
            nint handle = new WindowInteropHelper(this).Handle;
            if (!IsPinned && _previousWindow != 0 && _dismissOnDeactivate)
            {
                nint currentForeground = QuickDevicePickerWindow.GetForegroundWindow();
                if (currentForeground != _previousWindow && currentForeground != handle)
                {
                    Close();
                    return;
                }
            }
            Func<bool>? canPresent = _canPresent;
            _canPresent = null;
            if (canPresent?.Invoke() == false)
            {
                Close();
                return;
            }
            Opacity = 1;
            _ = Activate();
            if (canPresent != null && IsPinned && !Topmost && QuickDevicePickerWindow.GetForegroundWindow() != handle)
            {
                WindowFirstPresentationHelper.TryRaiseForShortcut(this, Logger.Instance, TimeSpan.FromSeconds(3),
                    expectedForeground: _previousWindow != 0 ? _previousWindow : null);
            }
            _ready = true;
            ActivatePage();
            SessionList.Focus();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickMixer", "quick-mixer-load-failed", nameof(OnLoaded), ex);
            if (!_closed) Close();
        }
    }

    internal void SetSystemActivitySuspended(bool suspended)
    {
        if (_closed || _systemSuspended == suspended) return;
        _systemSuspended = suspended;
        if (suspended)
        {
            Suspend();
        }
        else if (_ready && IsVisible && WindowState != WindowState.Minimized && !_meterTimer.IsEnabled)
        {
            ActivatePage();
        }
    }

    private void OnHelpExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        AppHelpTopic topic = Keyboard.FocusedElement is DependencyObject focused ? AppHelp.GetTopic(focused) : AppHelpTopic.None;
        _ = AppHelp.TryOpen(Logger.Instance, nameof(QuickMixerWindow), topic == AppHelpTopic.None ? AppHelpTopic.Mixer : topic);
    }

    private void ActivatePage()
    {
        if (_closed || _systemSuspended || !IsVisible || WindowState == WindowState.Minimized) return;
        SaveViewState();
        // Acquire the new mode before releasing the old one; monitoring never
        // briefly disappears during a tab change.
        IDisposable? nextPresentation = null, nextMeter = null;
        try
        {
            nextPresentation = _acquirePresentation(Mode);
            try { nextMeter = _meters.AcquireVisibility(Mode); }
            catch (ObjectDisposedException) when (_meters.Completion.IsCompleted) { _ = _meters.Completion.Exception; }
            Suspend();
            _presentation = nextPresentation; nextPresentation = null;
            _meterLease = nextMeter; nextMeter = null;
            LocalizationContext.SetText(HelpText, TextBlock.TextProperty, new(Mode == AudioMixerMode.Input ? "QuickMixer_InputHelp" : "QuickMixer_Help"));
            if (!_pages.TryGetValue(Mode, out _page))
                _pages.Add(Mode, _page = new(_getMixer(Mode), Dispatcher, _preferences, IsOrderHeld, togglePin: TogglePinnedApp));
            else
                _page.Synchronize();
            _restoring = true;
            try
            {
                SessionList.Items.Filter = null;
                BindInteractionPage(_page);
                ApplySearchFilter();
            }
            finally { _restoring = false; }
            _itemsHost = null;
            _scroll = null;
            foreach (var row in _page.Rows) row.UpdateMeter(null, Mode);
            _meterTimer.Start();
            _ = RefreshAsync();
        }
        catch (ObjectDisposedException) { Close(); }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickMixer", "quick-mixer-open-failed", nameof(ActivatePage), ex);
            Close();
        }
        finally { nextMeter?.Dispose(); nextPresentation?.Dispose(); }
    }

    internal void BindInteractionPage(QuickMixerPage? page)
    {
        if (!ReferenceEquals(_observedRowsPage, page))
        {
            _observedRowsPage?.Rows.CollectionChanged -= OnObservedRowsChanged;
            _observedRowsPage = page;
            _observedRowsPage?.Rows.CollectionChanged += OnObservedRowsChanged;
        }
        SessionList.DataContext = page;
        SelectAppsButton.DataContext = page;
        GroupSummary.DataContext = page;
        SessionList.ItemsSource = page?.Rows;
    }

    private void OnObservedRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_closed || _page == null || _refreshCancellation != null) return;
        if (_refreshFailed && _page.Rows.Count == 0) return;
        _refreshFailed = false;
        LocalizationContext.SetText(StatusText, TextBlock.TextProperty, new(_page.Rows.Count == 0 ? "QuickMixer_Empty" : "Common_Empty"));
    }

    private void SaveViewState()
    {
        if (_page == null) return;
        if (_scroll != null)
        {
            _page.ScrollOffset = _scroll.VerticalOffset;
            _page.WasAtBottom = _scroll.ScrollableHeight > 0 && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1;
        }
        if (!_restoring && SessionList.SelectedItem is QuickMixerRow selected) _page.SelectedIdentity = selected.Identity;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Layout changes are not a new navigation request. Keep deliberate scrolling
        // while a device read is pending, rather than restoring its old offset.
        if (_restoring || _page == null || !ReferenceEquals(e.OriginalSource, _scroll)) return;
        if (e.ViewportHeightChange != 0)
        {
            if (_page.WasAtBottom) _scroll?.ScrollToEnd();
            return;
        }
        if (e.VerticalChange == 0 || e.ExtentHeightChange != 0) return;
        SaveViewState();
    }

    private void Suspend()
    {
        SaveViewState();
        EndKeyboardVolumeEdit();
        _meterTimer.Stop();
        _meters.SetDisplayedEndpoint(Mode, null);
        AppOptionsMenu.IsOpen = false;
        _pinMenuRow = null;
        if (_page != null)
        {
            _page.SuspendInteractions();
            foreach (var row in _page.Rows) row.ReleaseIcon();
        }
        _refreshRevision++;
        _manualRefreshPending = false;
        _refreshCancellation?.Cancel();
        _refreshCancellation?.Dispose();
        _refreshCancellation = null;
        _meterLease?.Dispose(); _meterLease = null;
        _presentation?.Dispose(); _presentation = null;
    }

    private async Task RefreshAsync()
    {
        if (_closed || _presentation == null || _refreshCancellation != null) return;
        do
        {
            int revision = ++_refreshRevision;
            bool manual = _manualRefreshPending;
            _manualRefreshPending = false;
            await ReadPageAsync(revision, manual);
            if (_closed || revision != _refreshRevision) return;
        }
        while (_manualRefreshPending);
    }

    private async Task ReadPageAsync(int revision, bool manual)
    {
        AudioMixerMode mode = Mode;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _refreshCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        LocalizationContext.SetText(StatusText, TextBlock.TextProperty, new("QuickMixer_Loading"));
        Task? pending = null;
        try
        {
            if (manual) _meters.RequestRefresh();
            pending = _refresh(mode, manual, token);
            if (manual && revision == _refreshRevision && _page?.RefreshRoutingAsync() is { } routing && !routing.IsCompletedSuccessfully)
                pending = Task.WhenAll(pending, routing);
            await pending.WaitAsync(token);
            if (_closed || revision != _refreshRevision) return;
            _page!.Synchronize();
            bool refreshFailed = _getMixer(mode).LastRefreshFailed;
            _refreshFailed = refreshFailed;
            LocalizationContext.SetText(StatusText, TextBlock.TextProperty,
                new(refreshFailed ? "QuickMixer_RefreshFailed" : _page.Rows.Count == 0 ? "QuickMixer_Empty" : "Common_Empty"));
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || revision != _refreshRevision || _page == null) return;
                SessionList.UpdateLayout();
                _scroll = FindChild<ScrollViewer>(SessionList);
                _itemsHost = FindChild<VirtualizingStackPanel>(SessionList);
                if (_page.WasAtBottom) _scroll?.ScrollToEnd();
                else _scroll?.ScrollToVerticalOffset(_page.ScrollOffset);
                _restoring = true;
                try { SessionList.SelectedItem = _page.Rows.FirstOrDefault(row => row.Identity == _page.SelectedIdentity); }
                finally { _restoring = false; }
                if (SearchPanel.Visibility == Visibility.Visible) EnsureSearchSelection();
            }, DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (pending != null) _ = pending.ContinueWith(static completed => _ = completed.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            if (_closed || revision != _refreshRevision) return;
            _refreshFailed = true;
            LocalizationContext.SetText(StatusText, TextBlock.TextProperty, new("QuickMixer_RefreshFailed"));
            Logger.Instance.Warning("QuickMixer", "quick-mixer-refresh-failed", nameof(RefreshAsync), ex);
        }
        finally
        {
            if (ReferenceEquals(_refreshCancellation, cancellation)) _refreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private static void OnRowVirtualized(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is QuickMixerRow row) row.ReleaseIcon();
    }

    private async Task LoadIconAsync(QuickMixerRow row)
    {
        row.IconRequested = true;
        try
        {
            var pending = (_icons ??= new()).GetAsync(row.Source.ProcessId!.Value, row.Source.SessionInstanceId, row.Source.ProcessStartedTicks);
            if (pending == null) { row.DeferIconRequest(); return; }
            await row.WaitForIconAsync(pending);
        }
        catch (Exception ex) { Logger.Instance.Trace("QuickMixer", () => $"quick-mixer-icon-unavailable | error=0x{ex.HResult:X8}"); }
    }

    private void MeterTick(object? sender, EventArgs e)
    {
        if (_closed || !IsVisible || _page is not { } page) return;
        _meters.SetDisplayedEndpoint(page.Mode, page.Rows.Count > 0 && page.Rows[0].Source.IsEndpoint
            ? page.Rows[0].Source.EndpointId : null);
        _itemsHost ??= FindChild<VirtualizingStackPanel>(SessionList);
        _meters.TryGetLatest(Mode, out AudioMeterSnapshot? snapshot);
        if (_itemsHost != null)
        {
            foreach (UIElement child in _itemsHost.Children)
            {
                if (child is not ListBoxItem { Content: QuickMixerRow row }) continue;
                page.UpdateRowMeter(row, snapshot);
                if (row.Source.IsApplication && row.CanRequestIcon) _ = LoadIconAsync(row);
            }
        }
        page.UpdatePlaybackOrder(snapshot);
        page.ApplyPendingOrder();
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || !ReferenceEquals(e.Source, MixerTabs)) return;
        UpdateSortMenu();
        ActivatePage();
    }
    private void OnRowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_restoring || _page == null || !ReferenceEquals(e.Source, SessionList)) return;
        if (_keyboardVolumeRow != null && !ReferenceEquals(_keyboardVolumeRow, SessionList.SelectedItem)) EndKeyboardVolumeEdit();
        _page.SelectedIdentity = (SessionList.SelectedItem as QuickMixerRow)?.Identity;
    }
    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshFromUserGuardedAsync(nameof(OnRefreshClick));

    private async Task RefreshFromUserGuardedAsync(string caller)
    {
        try { await RefreshFromUserAsync(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { Logger.Instance.Warning("QuickMixer", "quick-mixer-refresh-click-failed", caller, ex); }
    }

    private Task RefreshFromUserAsync()
    {
        if (_closed || _presentation == null) return Task.CompletedTask;
        SaveViewState();
        _manualRefreshPending = true;
        return RefreshAsync();
    }
    private void OnCloseClick(object sender, RoutedEventArgs e) => Dismiss();
    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        EndKeyboardVolumeEdit();
        if (!_dismissOnDeactivate || !_ready || _closed || _confirmingReset || IsPinned || _layout.IsChangingMode
            || _choosingEndpoint || _endpointPicker != null || _showingGroups) return;
        if (!HasOpenMenu()) { Close(); return; }
        // A popup can close as a consequence of clicking outside the flyout.
        // Let WPF settle that transition before deciding whether the flyout lost focus.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_closed && !_confirmingReset && !_showingGroups && !IsActive && !IsPinned && !_layout.IsChangingMode && !HasOpenMenu()) Close();
        }));
    }

    private bool HasOpenMenu() => _page?.IsChoosingDevice == true || AppOptionsMenu.IsOpen || MixerOptionsMenu.IsOpen;

    private bool IsOrderHeld() => IsOrderHeldForInput(Mouse.DirectlyOver as DependencyObject, Keyboard.FocusedElement as DependencyObject);

    internal bool IsOrderHeldForInput(DependencyObject? pointer, DependencyObject? focus) =>
        _confirmingReset || HasOpenMenu() || Mouse.Captured != null || Environment.TickCount64 < _holdOrderUntil || IsAppControl(pointer) || IsAppControl(focus);

    private bool IsAppControl(DependencyObject? element) => element != null
        && ItemsControl.ContainerFromElement(SessionList, element) is ListBoxItem { Content: QuickMixerRow { Source.IsApplication: true } } row
        && !ReferenceEquals(row, element);

    private void OnListPointerInput(object sender, MouseEventArgs e) => HoldOrderBriefly();
    private void HoldOrderBriefly() => _holdOrderUntil = Environment.TickCount64 + 500;

    private void UpdateSortMenu()
    {
        var visibility = Mode == AudioMixerMode.Output ? Visibility.Visible : Visibility.Collapsed;
        SortAppsMenu.Visibility = SortOptionsSeparator.Visibility = visibility;
        SaveMixItem.Visibility = _saveMix == null ? Visibility.Collapsed : visibility;
        AppGroupsItem.Visibility = visibility;
        SortByNameItem.IsChecked = !_preferences.PlayingFirst;
        SortPlayingFirstItem.IsChecked = _preferences.PlayingFirst;
        var selectedSort = new LocalizedText(_preferences.PlayingFirst ? "QuickMixer_PlayingFirst" : "QuickMixer_SortByName");
        LocalizationContext.SetText(SortAppsMenu, HeaderedItemsControl.HeaderProperty, new("QuickMixer_SortApps", selectedSort));
    }

    private void OnSortApps(object sender, RoutedEventArgs e)
    {
        if (Mode != AudioMixerMode.Output) return;
        bool playingFirst = ReferenceEquals(sender, SortPlayingFirstItem);
        if (_preferences.PlayingFirst != playingFirst) SavePreferences(_preferences with { PlayingFirst = playingFirst });
        UpdateSortMenu();
    }

    private void OnAppMenuOpening(object sender, ContextMenuEventArgs e)
    {
        bool keyboard = e.CursorLeft < 0;
        var origin = e.OriginalSource as DependencyObject;
        var container = origin == null ? null : ItemsControl.ContainerFromElement(SessionList, origin) as ListBoxItem;
        var row = container?.Content as QuickMixerRow ?? (keyboard ? SessionList.SelectedItem as QuickMixerRow : null);
        if (row == null || (row.Source.MixerPinKey == null && ReviewAudio == null) || (!keyboard && HasSliderThumbAncestor(origin)))
        {
            e.Handled = true;
            return;
        }
        _pinMenuRow = row;
        MixerDeviceRouting.Visibility = ReviewAudio != null && row.Source.IsEndpoint ? Visibility.Visible : Visibility.Collapsed;
        MixerRoutine.Visibility = MixerActionSeparator.Visibility = row.Source.IsApplication && MixerAction != null ? Visibility.Visible : Visibility.Collapsed;
        MixerShortcuts.Visibility = MixerLower.Visibility = MixerStartingVolume.Visibility =
            Mode == AudioMixerMode.Output ? MixerRoutine.Visibility : Visibility.Collapsed;
        LocalizationContext.SetService(AppOptionsMenu, LocalizationContext.GetService(this));
        PinAppItem.Visibility = row.Source.MixerPinKey == null ? Visibility.Collapsed : Visibility.Visible;
        if (row.Source.MixerPinKey is not { } key) return;
        LocalizationContext.SetText(PinAppItem, HeaderedItemsControl.HeaderProperty,
            new(row.IsPinnedApp ? "QuickMixer_UnpinApp" : "QuickMixer_PinApp"));
        PinAppItem.IsEnabled = _preferences.PinnedApps.Contains(key) || _preferences.PinnedApps.Count < QuickMixerPreferences.MaxPinnedApps;
    }

    private static bool HasSliderThumbAncestor(DependencyObject? origin)
    {
        for (var element = origin; element != null && element is not ListBoxItem;)
        {
            if (element is Thumb) return true;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    internal Action<AudioSessionItem, bool, bool>? ReviewAudio { get; set; }
    internal Func<AudioSessionItem, MixerAppAction, Task>? MixerAction { get; set; }
    internal Action<AudioSessionItem[]>? OpenMixBalance { get; set; }
    private void OnMixBalance(object sender, RoutedEventArgs e)
    {
        if (_closed || OpenMixBalance == null) return;
        AudioSessionItem[] selection = Mode == AudioMixerMode.Output && _page is { SelectedApplicationCount: 2 }
            ? [.. _page.Rows.Where(static row => row.IsGroupSelected).Select(static row => row.Source)]
            : [];
        if (!IsPinned) Dismiss(restoreFocus: false);
        OpenMixBalance(selection);
    }

    internal Action? OpenNowPlaying { get; set; }
    private void OnNowPlaying(object sender, RoutedEventArgs e)
    {
        if (_closed || OpenNowPlaying == null) return;
        if (!IsPinned) Dismiss(restoreFocus: false);
        OpenNowPlaying();
    }

    internal Func<Task>? OpenTrayClicks { get; set; }
    internal Func<bool, QuickDevicePickerWindow?>? PickDevice { get; set; }

    private async void MixerAction_Click(object sender, RoutedEventArgs e)
    {
        var row = _pinMenuRow;
        if (_closed || row == null || MixerAction == null) return;
        AppOptionsMenu.IsOpen = false;
        if (!IsPinned) Dismiss(restoreFocus: false);
        await MixerAction(row.Source, sender == MixerRoute ? MixerAppAction.Route : sender == MixerLower ? MixerAppAction.Lower :
            sender == MixerCycle ? MixerAppAction.Cycle : sender == MixerStartingVolume ? MixerAppAction.StartingVolume : MixerAppAction.Shortcuts);
    }

    private async void OnTrayClicks(object sender, RoutedEventArgs e)
    {
        if (_closed || OpenTrayClicks == null) return;
        if (!IsPinned) Dismiss(restoreFocus: false);
        await OpenTrayClicks();
    }

    private void PickDeviceExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is QuickMixerRow { Source.IsEndpoint: true } row) OpenPicker(row);
    }

    private void OpenPicker(QuickMixerRow row)
    {
        if (_closed || PickDevice == null || _choosingEndpoint || _endpointPicker != null) return;
        _choosingEndpoint = true;
        try
        {
            var picker = PickDevice(row.Source.IsOutputEndpoint);
            if (picker == null || IsPinned) return;
            if (picker.IsPinned) { Dismiss(restoreFocus: false); return; }
            _endpointPicker = picker;
            picker.Closed += PickerClosed;
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickMixer", $"device-picker-open-failed | error={ex.GetType().Name}");
        }
        finally { _choosingEndpoint = false; }
    }

    private QuickDevicePickerWindow? _endpointPicker;
    private bool _choosingEndpoint;
    private void PickerClosed(object? sender, EventArgs e)
    {
        _endpointPicker?.Closed -= PickerClosed;
        _endpointPicker = null;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && !IsPinned && !IsActive && !_layout.IsChangingMode) Dismiss(restoreFocus: false);
        }, DispatcherPriority.Background);
    }

    private void OnExplainAudio(object sender, RoutedEventArgs e) => ReviewRow(_pinMenuRow, false);
    private void OnRecentChanges(object sender, RoutedEventArgs e) => ReviewRow(_pinMenuRow, true);
    private void OnDeviceRouting(object sender, RoutedEventArgs e) => ReviewRow(_pinMenuRow, false, checkRouting: true);

    private void CheckRoutingExecuted(object sender, ExecutedRoutedEventArgs e) =>
        ReviewRow(e.Parameter as QuickMixerRow, false, checkRouting: true);

    private void ReviewRow(QuickMixerRow? row, bool changes, bool checkRouting = false)
    {
        if (row == null || _closed || _confirmingReset || ReviewAudio == null) return;
        _confirmingReset = true;
        try
        {
            AppOptionsMenu.IsOpen = false;
            ReviewAudio(row.Source, changes, checkRouting);
        }
        finally { _confirmingReset = false; }
    }

    private void OnAppMenuClosed(object sender, RoutedEventArgs e) => _pinMenuRow = null;

    private void OnPinApp(object sender, RoutedEventArgs e)
    {
        var row = _pinMenuRow;
        AppOptionsMenu.IsOpen = false;
        if (row != null) TogglePinnedApp(row);
    }

    private void TogglePinnedApp(QuickMixerRow row)
    {
        if (row.Source.MixerPinKey is not { } key || _page is not { } page || !page.Rows.Contains(row)) return;
        var pins = _preferences.PinnedApps;
        var updated = pins.Remove(key);
        if (updated.Count == pins.Count)
        {
            if (pins.Count >= QuickMixerPreferences.MaxPinnedApps) return;
            updated = pins.Add(key);
        }
        SavePreferences(_preferences with { PinnedApps = updated });
        // A pin is a deliberate request: move the app now instead of waiting for the pointer or
        // focus to leave the list, and keep it selected and visible at its new position.
        bool focusInList = SessionList.IsKeyboardFocusWithin;
        page.ApplyPendingOrder(force: true);
        if (!SessionList.Items.Contains(row)) return;
        SelectAndReveal(row);
        if (focusInList) FocusSelectedRow();
    }

    private void SavePreferences(QuickMixerPreferences preferences, QuickPanelLayout? layout = null)
    {
        _preferences = preferences;
        foreach (var page in _pages.Values) page.SetPreferences(preferences);
        if (_layouts != null) _ = _layouts.SaveMixerPreferencesAsync(preferences, layout);
    }

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e) => _layout.Drag(e);
    private void OnWindowOptions(object sender, RoutedEventArgs e)
    {
        TrayClicksItem.Visibility = OpenTrayClicks == null ? Visibility.Collapsed : Visibility.Visible;
        _layout.OpenOptions((Button)sender);
    }
    private bool _showingGroups;
    internal Func<Window, QuickMixerPage?, Task>? ShowAppGroups { get; set; }

    private async void OnAppGroups(object sender, RoutedEventArgs e)
    {
        if (_closed || _showingGroups || Mode != AudioMixerMode.Output || _page == null || ShowAppGroups == null) return;
        _showingGroups = true;
        try
        {
            if (SearchPanel.Visibility == Visibility.Visible) CloseSearch();
            await ShowAppGroups(this, _page);
        }
        finally { _showingGroups = false; }
    }

    private async void OnSaveMix(object sender, RoutedEventArgs e)
    {
        if (_closed || Mode != AudioMixerMode.Output || _saveMix == null) return;
        if (!IsPinned) Dismiss(restoreFocus: false);
        await _saveMix();
    }
    private void OnOpenMainWindow(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (!IsPinned) Dismiss(restoreFocus: false);
        _openMainWindow?.Invoke();
    }
    private void OnMoveWindow(object sender, RoutedEventArgs e) => _layout.BeginMoveOrResize(false);
    private void OnResizeWindow(object sender, RoutedEventArgs e) => _layout.BeginMoveOrResize(true);
    private void OnResetWindowLayout(object sender, RoutedEventArgs e) => _layout.ResetLayout(
        () => QuickPanelPlacement.Position(this, new WindowInteropHelper(this).Handle, 460, 500));

    private async void OnResetMixerPreferences(object sender, RoutedEventArgs e) => await ResetMixerPreferencesAsync();

    private async Task ResetMixerPreferencesAsync()
    {
        if (!_ready || _closed || _confirmingReset) return;
        _confirmingReset = true;
        CancellationToken token = _lifetime.Token;
        try
        {
            var english = LocalizationService.English;
            var request = AppDialogRequest.Confirm(english["QuickMixer_ResetPreferencesMessage"], english["QuickMixer_ResetPreferencesTitle"],
                AppDialogKind.Warning, "_Reset", "_Cancel", AppDialogActionStyle.Destructive, owner: this) with
            {
                MessageResource = new("QuickMixer_ResetPreferencesMessage"),
                CaptionResource = new("QuickMixer_ResetPreferencesTitle"),
            };
            AppDialogResult result = await (_dialogs ?? AppDialogServiceProvider.Current).ShowAsync(request, token);
            if (_closed || result != AppDialogResult.Confirmed || _layout.ResetWindowOptions() is not { } layout) return;
            SavePreferences(QuickMixerPreferences.Default, layout);
            UpdateSortMenu();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickMixer", "quick-mixer-preferences-reset-failed", nameof(ResetMixerPreferencesAsync), ex);
        }
        finally { _confirmingReset = false; }
    }

    private void OnSelectAppsClick(object sender, RoutedEventArgs e) => _page?.ToggleSelectionMode();

    private void OnClearSelectionClick(object sender, RoutedEventArgs e)
    {
        if (_page?.ClearSelection() == true) FocusSelectedRow();
    }

    private void OnRowButtonClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Name: "ApplicationNameButton", DataContext: QuickMixerRow appRow })
        {
            SelectAndReveal(appRow);
            FocusSelectedRow();
            return;
        }

        if (e.OriginalSource is CheckBox { DataContext: QuickMixerRow checkRow })
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!_closed && _page?.IsSelectingApplications == false)
                {
                    SelectAndReveal(checkRow);
                    FocusSelectedRow();
                }
            }));
            return;
        }

        if (e.OriginalSource is not Button { Name: "RoutingButton", DataContext: QuickMixerRow row } button || row.IsRoutingExpanded) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!_closed && button.IsLoaded && ReferenceEquals(button.DataContext, row) && row.IsRoutingExpanded
                && ReferenceEquals(SessionList.ItemsSource, _page?.Rows))
                (ItemsControl.ContainerFromElement(SessionList, button) as FrameworkElement)?.BringIntoView();
        }));
    }

    private void OnRowPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || FindApplicationName(e.OriginalSource) is not { } row) return;
        row.SelectApplication(extend: true);
        e.Handled = true;
    }

    private static QuickMixerRow? FindApplicationName(object origin)
    {
        for (var element = origin as DependencyObject; element != null;)
        {
            if (element is Button { Name: "ApplicationNameButton", DataContext: QuickMixerRow row }) return row;
            if (element is ListBoxItem) return null;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    private void OnFilterApps(object sender, RoutedEventArgs e) => ApplicationCommands.Find.Execute(null, this);

    private void OnCloseSearch(object sender, RoutedEventArgs e) => CloseSearch();

    private void OnFindExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (_closed) return;
        SearchPanel.Visibility = Visibility.Visible;
        SearchBox.Focus();
        SearchBox.SelectAll();
        e.Handled = true;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || SearchPanel.Visibility != Visibility.Visible) return;
        ApplySearchFilter();
        EnsureSearchSelection();
    }

    private string SearchQuery => SearchPanel.Visibility == Visibility.Visible ? SearchBox.Text.Trim() : string.Empty;

    private static bool MatchesSearch(QuickMixerRow row, string query) => row.Source.IsApplication
        && (row.Source.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Source.ProcessName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);

    // The filtered view can change after an app starts or stops, even during a refresh.
    private void OnFilteredItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (SessionList.Items.Filter != null)
            SearchEmpty.Visibility = SessionList.Items.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    // Search narrows the list to matching apps; device and System Sounds rows return when it closes.
    private void ApplySearchFilter()
    {
        string query = SearchQuery;
        _page?.SetSectionDividerSuppressed(query.Length > 0);
        if (query.Length == 0)
        {
            if (SessionList.Items.Filter != null) SessionList.Items.Filter = null;
            SearchEmpty.Visibility = Visibility.Collapsed;
            return;
        }
        SessionList.Items.Filter = item => item is QuickMixerRow row && MatchesSearch(row, query);
        SearchEmpty.Visibility = SessionList.Items.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnsureSearchSelection()
    {
        if (SearchQuery.Length == 0 || SessionList.Items.IsEmpty) return;
        if (SessionList.SelectedItem is not QuickMixerRow selected || !SessionList.Items.Contains(selected))
            SelectAndReveal(SessionList.Items[0]);
    }

    private void FindNextApplication()
    {
        if (SearchQuery.Length == 0 || SessionList.Items.IsEmpty) return;
        int next = (SessionList.SelectedIndex + 1) % SessionList.Items.Count;
        SelectAndReveal(SessionList.Items[next]);
    }

    private void SelectAndReveal(object item)
    {
        SessionList.SelectedItem = item;
        SessionList.ScrollIntoView(item);
    }

    private void CloseSearch()
    {
        SearchPanel.Visibility = Visibility.Collapsed;
        SearchBox.Clear();
        ApplySearchFilter();
        if (SessionList.SelectedItem is { } selected) SessionList.ScrollIntoView(selected);
        FocusSelectedRow();
    }

    private void FocusSelectedRow()
    {
        if (SessionList.SelectedItem is not { } item) { SessionList.Focus(); return; }
        SessionList.UpdateLayout();
        if (SessionList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container) container.Focus();
        else SessionList.Focus();
    }

    // Focus on a row container itself (not a nested control) enables direct row shortcuts.
    private QuickMixerRow? FocusedRow(object? source) =>
        source is ListBoxItem { Content: QuickMixerRow row } container
        && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(container), SessionList) ? row : null;

    private bool MoveRowFocus(int delta)
    {
        int count = SessionList.Items.Count;
        if (count == 0) return false;
        int current = SessionList.SelectedIndex < 0 ? (delta > 0 ? -1 : count) : SessionList.SelectedIndex;
        int target = Math.Clamp(current + delta, 0, count - 1);
        if (target == SessionList.SelectedIndex) return true;
        SelectAndReveal(SessionList.Items[target]);
        FocusSelectedRow();
        return true;
    }

    private void AdjustRowVolume(QuickMixerRow row, double delta)
    {
        if (!ReferenceEquals(_keyboardVolumeRow, row))
        {
            EndKeyboardVolumeEdit();
            _keyboardVolumeRow = row;
            row.BeginVolumeEdit();
        }
        row.Volume = (float)Math.Clamp(Math.Round(row.Volume + delta, 1), 0, 100);
    }

    private void EndKeyboardVolumeEdit()
    {
        var row = Interlocked.Exchange(ref _keyboardVolumeRow, null);
        row?.EndVolumeEdit();
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right) EndKeyboardVolumeEdit();
    }

    private void OnListLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_keyboardVolumeRow != null && !ReferenceEquals(FocusedRow(e.NewFocus), _keyboardVolumeRow))
            EndKeyboardVolumeEdit();
    }

    private bool HandleRowKey(QuickMixerRow row, KeyEventArgs e)
    {
        ModifierKeys modifiers = _readModifiers();
        switch (e.Key)
        {
            case Key.Left or Key.Right when modifiers is ModifierKeys.None or ModifierKeys.Shift:
                double step = modifiers == ModifierKeys.Shift ? 5 : 1;
                bool increase = (e.Key == Key.Right) != (FlowDirection == FlowDirection.RightToLeft);
                AdjustRowVolume(row, increase ? step : -step);
                return true;
            case Key.Z when modifiers == ModifierKeys.Control && ReviewAudio != null:
                if (!e.IsRepeat) ReviewRow(row, true);
                return true;
            case Key.Space when modifiers == ModifierKeys.Control:
                if (!e.IsRepeat) row.SelectApplication(extend: true);
                return true;
            case Key.Space or Key.M when modifiers == ModifierKeys.None:
                if (!e.IsRepeat) row.ToggleMuteCommand.Execute(null);
                return true;
            case Key.Enter when modifiers == ModifierKeys.None && row.Source.IsApplication:
                if (!e.IsRepeat) row.ToggleRoutingCommand.Execute(null);
                return true;
            case Key.Enter when modifiers == ModifierKeys.None && row.Source.IsEndpoint && PickDevice != null:
                if (!e.IsRepeat) OpenPicker(row);
                return true;
            case Key.P when modifiers == ModifierKeys.None && row.CanPinApp:
                if (!e.IsRepeat) TogglePinnedApp(row);
                return true;
            default:
                return false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        HoldOrderBriefly();
        var source = e.OriginalSource as DependencyObject;
        if (BrowserPlayers.IsKeyboardFocusWithin && BrowserPlayers.Targets.IsDropDownOpen) return;
        bool inSearch = source != null && (ReferenceEquals(source, SearchBox) || SearchBox.IsAncestorOf(source));
        if (e.Key == Key.Escape)
        {
            if (!e.IsRepeat && !InfoPopupService.Instance.TryDismissKeyboardHelp(this) && _page?.CloseDeviceChoice() != true)
            {
                if (SearchPanel.Visibility == Visibility.Visible) CloseSearch();
                else if (_page?.ClearSelection() == true) FocusSelectedRow();
                else Dismiss();
            }
            e.Handled = true;
        }
        else if (inSearch && e.Key == Key.Enter && _readModifiers() == ModifierKeys.None)
        {
            FindNextApplication();
            e.Handled = true;
        }
        else if (inSearch && e.Key == Key.Down && _readModifiers() == ModifierKeys.None)
        {
            EnsureSearchSelection();
            FocusSelectedRow();
            e.Handled = true;
        }
        else if (FocusedRow(e.OriginalSource) is { } focusedRow && HandleRowKey(focusedRow, e))
        {
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down && _readModifiers() == ModifierKeys.None
            && ReferenceEquals(source, this) && ReferenceEquals(FocusManager.GetFocusedElement(this), this))
        {
            e.Handled = MoveRowFocus(e.Key == Key.Down ? 1 : -1);
        }
        else if (e.Key is Key.Up or Key.Down && _readModifiers() == ModifierKeys.None && source is Slider slider
            && SessionList.IsAncestorOf(slider))
        {
            // Sliders keep Left/Right for fine volume; Up/Down moves between rows like the list itself.
            if (ItemsControl.ContainerFromElement(SessionList, slider) is ListBoxItem container)
                SessionList.SelectedItem = container.Content;
            e.Handled = MoveRowFocus(e.Key == Key.Down ? 1 : -1);
        }
        else if (e.Key == Key.Space && (_readModifiers() & ModifierKeys.Control) != 0 && FindApplicationName(e.OriginalSource) is { } row)
        {
            if (!e.IsRepeat) row.SelectApplication(extend: true);
            e.Handled = true;
        }
        else if (e.Key == Key.P && _readModifiers() == ModifierKeys.Control)
        { if (!e.IsRepeat) KeepOpenToggle.IsChecked = KeepOpenToggle.IsChecked != true; e.Handled = true; }
        else if (e.Key == Key.T && _readModifiers() == ModifierKeys.Control && IsPinned)
        { if (!e.IsRepeat) _layout.ToggleTopmost(); e.Handled = true; }
        else if (e.Key == Key.F5 && _readModifiers() == ModifierKeys.None) { if (!e.IsRepeat) _ = RefreshFromUserGuardedAsync(nameof(OnPreviewKeyDown)); e.Handled = true; }
        else if (SectionNavigation.Target(e.Key, _readModifiers(), MixerTabs.SelectedIndex, 2) is int next)
        { if (!e.IsRepeat) MixerTabs.SelectedIndex = next; e.Handled = true; }
    }

    internal void Dismiss(bool restoreFocus = true)
    {
        if (_closed) return;
        bool restore = restoreFocus && !IsPinned && QuickDevicePickerWindow.GetForegroundWindow() == new WindowInteropHelper(this).Handle;
        Close();
        if (restore && _previousWindow != 0 && IsWindow(_previousWindow)) _ = SetForegroundWindow(_previousWindow);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }
        return null;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint window);
}
