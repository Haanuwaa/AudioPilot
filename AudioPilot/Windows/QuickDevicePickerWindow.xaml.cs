using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot;

public partial class QuickDevicePickerWindow : Window
{
    private static readonly TimeSpan RefreshFallbackInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RefreshRecoveryInterval = TimeSpan.FromSeconds(2);
    private readonly QuickDevicePickerViewModel _model = new();
    private readonly Func<CancellationToken, Task<QuickDevicePickerSnapshot>> _readDevices;
    private readonly Func<bool, CancellationToken, Task<QuickDevicePickerSnapshot>>? _readDirection;
    private Task<QuickDevicePickerSnapshot>? _initialRead;
    private CancellationTokenSource? _initialReadCts;
    private readonly CancellationTokenSource _readLifetime = new();
    private readonly Func<QuickDevicePickerItem, Task<bool>> _switchDevice;
    private readonly Func<bool, Task<bool>>? _saveViewPreference;
    private readonly AudioDeviceService? _deviceNotifications;
    private readonly Action? _openMainWindow;
    private readonly DispatcherTimer _refreshTimer;
    private readonly nint _previousWindow;
    private Func<bool>? _canPresent;
    private bool _closed;
    private bool _refreshing;
    private int _refreshRequested;
    private bool _acceptDeviceNotifications;
    private bool _ready;
    private bool _syncingShowAllDevices;
    private bool _refreshFailed;
    private bool _systemSuspended;
    private bool _outputReadFailed;
    private bool _inputReadFailed;
    private int _viewPreferenceRevision;
    private int _snapshotRevision;
    private double _desiredHeight = 330;
    private double _deviceRowHeight = 58;
    private bool _manuallyMoved;
    private string? _pressedDeviceId;
    private readonly QuickPanelWindowController _layout;
    private readonly DialogWorkAreaLifetime _workArea;
    internal bool IsPinned => _layout.IsPinned;
    internal void FlushPendingLayoutSave() => _layout.FlushPendingSave();

    internal event Action<bool>? DeviceSwitched;

    [LibraryImport("user32.dll")]
    internal static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint window);
    internal QuickDevicePickerWindow(Func<CancellationToken, Task<QuickDevicePickerSnapshot>> readDevices,
        Func<QuickDevicePickerItem, Task<bool>> switchDevice, nint previousWindow, bool output = true,
        bool showAllDevices = false, Func<bool, Task<bool>>? saveViewPreference = null, LocalizationService? localization = null,
        QuickPanelLayoutStore? layouts = null, AudioDeviceService? deviceNotifications = null, Func<bool>? canPresent = null,
        Func<bool, CancellationToken, Task<QuickDevicePickerSnapshot>>? readDirection = null,
        Task<QuickDevicePickerSnapshot>? initialRead = null,
        CancellationTokenSource? initialReadCts = null,
        Action? openMainWindow = null)
    {
        _readDevices = readDevices;
        _readDirection = readDirection;
        _initialRead = initialRead;
        _initialReadCts = initialReadCts;
        _switchDevice = switchDevice;
        _previousWindow = previousWindow;
        _saveViewPreference = saveViewPreference;
        _deviceNotifications = deviceNotifications;
        _canPresent = canPresent;
        _openMainWindow = openMainWindow;
        _model.ShowAllDevices = showAllDevices;
        InitializeComponent();
        if (_openMainWindow == null)
        {
            OpenMainWindowItem.Visibility = Visibility.Collapsed;
            OpenMainWindowSeparator.Visibility = Visibility.Collapsed;
        }
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        LocalizationContext.SetService(this, localization ?? LocalizationService.Default);
        DataContext = _model;
        DeviceTabs.SelectedIndex = output ? 0 : 1;
        WindowThemeResolver.ApplyOwnerOrMainWindowTheme(this);
        Opacity = 0;
        if (canPresent != null) ShowActivated = false;
        _layout = new(this, KeepOpenToggle, AlwaysOnTopItem, ResizeWindowItem, QuickPanelKind.DevicePicker,
            () => PositionOnTargetMonitor(force: true), layouts);
        _workArea = new(this);
        _refreshTimer = new DispatcherTimer(RefreshFallbackInterval, DispatcherPriority.Background, OnRefreshTick, Dispatcher);
        _refreshTimer.Stop();
        SourceInitialized += (_, _) => PositionOnTargetMonitor();
        AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => _pressedDeviceId = null), handledEventsToo: true);
        AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => _pressedDeviceId = null), handledEventsToo: true);
        DeviceList.LostMouseCapture += (_, _) => _pressedDeviceId = null;
        Loaded += OnLoaded;
        Closing += (_, _) =>
        {
            _closed = true;
            Volatile.Write(ref _acceptDeviceNotifications, false);
        };
        StateChanged += OnPresentationChanged;
        IsVisibleChanged += (_, _) => OnPresentationChanged(this, EventArgs.Empty);
        Closed += (_, _) =>
        {
            _closed = true;
            if (_deviceNotifications != null)
            {
                _deviceNotifications.DeviceStateChanged -= RequestDeviceRefresh;
                _deviceNotifications.DefaultRoleChanged -= OnDefaultRoleChanged;
                _deviceNotifications.DeviceDisplayNameChanged -= RequestDeviceRefresh;
            }
            _layout.Dispose();
            _workArea.Dispose();
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTick;
            _readLifetime.Cancel();
            _readLifetime.Dispose();
            if (_initialReadCts != null)
            {
                try { _initialReadCts.Cancel(); }
                catch (ObjectDisposedException) { }
                _initialReadCts.Dispose();
                _initialReadCts = null;
            }
            if (_initialRead is { } unusedInitial)
            {
                _initialRead = null;
                _ = unusedInitial.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready || _closed) return;
        try
        {
            await _layout.PrepareAsync();
            if (_closed) return;
            nint handle = new WindowInteropHelper(this).Handle;
            if (!IsPinned && _previousWindow != 0)
            {
                nint currentForeground = GetForegroundWindow();
                if (currentForeground != _previousWindow && currentForeground != handle)
                {
                    Dismiss(false);
                    return;
                }
            }
            Func<bool>? canPresent = _canPresent;
            _canPresent = null;
            if (canPresent?.Invoke() == false)
            {
                Dismiss(false);
                return;
            }
            Opacity = 1;
            bool activated = Activate();
            nint activatedForeground = GetForegroundWindow();
            Logger.Instance.Trace("QuickDevicePicker", () => $"device-picker-activation | activated={activated} hwnd=0x{handle:X} foreground=0x{activatedForeground:X}");
            if (!activated || activatedForeground != handle)
            {
                Logger.Instance.Debug("QuickDevicePicker", "device-picker-activation-deferred | reason=foreground-denied");
                if (canPresent != null && IsPinned && !Topmost)
                {
                    WindowFirstPresentationHelper.TryRaiseForShortcut(this, Logger.Instance, TimeSpan.FromSeconds(3),
                        expectedForeground: _previousWindow != 0 ? _previousWindow : null);
                }
            }
            SearchBox.Focus();
            _ready = true;
            Volatile.Write(ref _acceptDeviceNotifications, CanRefreshAutomatically);
            if (_deviceNotifications != null)
            {
                _deviceNotifications.DeviceStateChanged += RequestDeviceRefresh;
                _deviceNotifications.DefaultRoleChanged += OnDefaultRoleChanged;
                _deviceNotifications.DeviceDisplayNameChanged += RequestDeviceRefresh;
            }
            await RefreshAsync();
            if (!_closed && SearchBox.IsKeyboardFocusWithin && _model.Search.Length == 0 && DeviceList.HasItems)
                FocusSelectedListItem();
            if (CanRefreshAutomatically) _refreshTimer.Start();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickDevicePicker", "device-picker-load-failed", nameof(OnLoaded), ex);
            if (!_closed) Dismiss(false);
        }
    }

    private void PositionOnTargetMonitor(bool force = false, nint? referenceWindow = null)
    {
        if (force) _manuallyMoved = false;
        if (!force && _layout?.IsPinned == true) return;
        if (!force && _manuallyMoved)
        {
            Height = _desiredHeight;
            UpdateLayout();
            DialogWindowHelper.TryFitToWorkArea(this, null, center: false);
            return;
        }
        QuickPanelPlacement.Position(this, referenceWindow ?? _previousWindow, 460, _desiredHeight);
    }

    private async void OnRefreshTick(object? sender, EventArgs e)
    {
        try
        {
            if (CanRefreshAutomatically) await RefreshAsync();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            Logger.Instance.Warning("QuickDevicePicker", "device-picker-refresh-tick-failed", nameof(OnRefreshTick), ex);
        }
    }

    private bool CanRefreshAutomatically => _ready && !_closed && !_systemSuspended && IsVisible && WindowState != WindowState.Minimized;

    internal void SetSystemActivitySuspended(bool suspended)
    {
        if (_closed || _systemSuspended == suspended) return;
        _systemSuspended = suspended;
        OnPresentationChanged(this, EventArgs.Empty);
    }

    private void OnHelpExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        _ = AppHelp.TryOpen(Logger.Instance, nameof(QuickDevicePickerWindow), AppHelpTopic.AudioDevices);
    }

    private void OnPresentationChanged(object? sender, EventArgs e)
    {
        bool visible = CanRefreshAutomatically;
        Volatile.Write(ref _acceptDeviceNotifications, visible);
        if (!visible)
        {
            _refreshTimer.Stop();
            Interlocked.Exchange(ref _refreshRequested, 0);
        }
        else if (!_refreshTimer.IsEnabled)
        {
            _refreshTimer.Start();
            _ = RefreshAsync();
        }
    }

    private void OnDefaultRoleChanged(DataFlow flow, Role role, string? endpointId) => RequestDeviceRefresh();

    internal void SyncShowAllDevices(bool showAllDevices)
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_closed || _model.ShowAllDevices == showAllDevices) return;
            _syncingShowAllDevices = true;
            try
            {
                ++_viewPreferenceRevision;
                _model.ShowAllDevices = showAllDevices;
                UpdatePickerHeight();
            }
            finally
            {
                _syncingShowAllDevices = false;
            }
        }, DispatcherPriority.Background);
    }

    internal void RequestDeviceRefresh()
    {
        if (!Volatile.Read(ref _acceptDeviceNotifications) || Dispatcher.HasShutdownStarted
            || Interlocked.Exchange(ref _refreshRequested, 1) != 0) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (CanRefreshAutomatically) _ = DrainRefreshRequestsAsync();
            else Interlocked.Exchange(ref _refreshRequested, 0);
        }, DispatcherPriority.Background);
    }

    private Task RefreshAsync()
    {
        Interlocked.Exchange(ref _refreshRequested, 1);
        return DrainRefreshRequestsAsync();
    }

    private async Task DrainRefreshRequestsAsync()
    {
        if (_closed || _refreshing || _model.Busy) return;
        _refreshing = true;
        try
        {
            while (!_closed && !_model.Busy && Interlocked.Exchange(ref _refreshRequested, 0) != 0)
                await ReadSnapshotAsync();
        }
        finally { _refreshing = false; }
    }

    private async Task ReadSnapshotAsync()
    {
        int revision = ++_snapshotRevision;
        try
        {
            CancellationToken token = _readLifetime.Token;
            var snapshot = await ReadDevicesAsync(token);
            if (!_closed && !_model.Busy && revision == _snapshotRevision)
            {
                bool changed = _model.Update(snapshot.Items, force: _refreshFailed, outputFailed: snapshot.OutputError != null, inputFailed: snapshot.InputError != null,
                    outputIncomplete: snapshot.OutputIncomplete, inputIncomplete: snapshot.InputIncomplete);
                if (snapshot.OutputError is { } outputError && !_outputReadFailed)
                    Logger.Instance.Warning("QuickDevicePicker", "device-picker-refresh-failed | kind=output", nameof(RefreshAsync), outputError);
                if (snapshot.InputError is { } inputError && !_inputReadFailed)
                    Logger.Instance.Warning("QuickDevicePicker", "device-picker-refresh-failed | kind=input", nameof(RefreshAsync), inputError);
                _outputReadFailed = snapshot.OutputError != null;
                _inputReadFailed = snapshot.InputError != null;
                _refreshFailed = false;
                _refreshTimer.Interval = _outputReadFailed || _inputReadFailed || snapshot.OutputIncomplete || snapshot.InputIncomplete
                    ? RefreshRecoveryInterval : RefreshFallbackInterval;
                if (!DeviceList.HasItems && DeviceList.IsKeyboardFocusWithin) SearchBox.Focus();
                if (changed && !IsPinned) UpdatePickerHeight();
            }
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (_closed || revision != _snapshotRevision) return;
            _model.SetMessage("Picker_RefreshFailed");
            if (!_refreshFailed)
                Logger.Instance.Warning("QuickDevicePicker", "device-picker-refresh-failed", nameof(RefreshAsync), ex);
            _refreshFailed = true;
            _refreshTimer.Interval = RefreshRecoveryInterval;
        }
    }

    private void UpdatePickerHeight(bool reposition = true)
    {
        if (IsLoaded) UpdateLayout();
        for (int index = 0; index < DeviceList.Items.Count; index++)
        {
            if (DeviceList.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem { DesiredSize.Height: > 0 } row)
            {
                _deviceRowHeight = row.DesiredSize.Height;
                break;
            }
        }
        double chromeHeight = IsLoaded ? ActualHeight - DeviceList.ActualHeight : 238;
        double height = Math.Ceiling(chromeHeight + Math.Min(4, _model.DeviceCount) * _deviceRowHeight
            + DeviceList.Padding.Top + DeviceList.Padding.Bottom
            + DeviceList.BorderThickness.Top + DeviceList.BorderThickness.Bottom);
        if (height != _desiredHeight) { _desiredHeight = height; if (reposition) PositionOnTargetMonitor(); }
    }

    private async void OnShowAllDevicesChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _syncingShowAllDevices) return;
        bool showAll = ShowAllDevicesCheckBox.IsChecked == true;
        int revision = ++_viewPreferenceRevision;
        _model.ShowAllDevices = showAll;
        UpdatePickerHeight();
        if (_saveViewPreference != null)
        {
            try
            {
                bool saved = await _saveViewPreference(showAll).WaitAsync(_readLifetime.Token);
                if (!saved && !_closed && revision == _viewPreferenceRevision)
                    _model.SetMessage("Picker_PreferenceFailed");
            }
            catch (OperationCanceledException) when (_closed) { }
            catch (Exception ex)
            {
                if (!_closed && revision == _viewPreferenceRevision) _model.SetMessage("Picker_PreferenceFailed");
                Logger.Instance.Warning("QuickDevicePicker", "device-picker-preference-save-failed", nameof(OnShowAllDevicesChanged), ex);
            }
        }
    }

    private async Task<QuickDevicePickerSnapshot> ReadDevicesAsync(CancellationToken token)
    {
        Task<QuickDevicePickerSnapshot> read;
        if (_initialRead is { } prefetched)
        {
            _initialRead = null;
            read = prefetched;
        }
        else
        {
            read = _readDevices(token);
        }
        try { return await read.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private async Task<QuickDevicePickerSnapshot> ReadDirectionAsync(bool output, CancellationToken token)
    {
        if (_readDirection == null)
        {
            return await ReadDevicesAsync(token);
        }

        Task<QuickDevicePickerSnapshot> read = _readDirection(output, token);
        try { return await read.WaitAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private async Task SwitchAsync()
    {
        if (_closed || !_model.CanSwitch || _model.Selected is not { } selected) return;
        ++_snapshotRevision;
        _model.Busy = true;
        bool refreshAfterSwitch = false;
        _model.SetSwitchMessage(selected.Available ? "Picker_Switching" : "Picker_Connecting");
        try
        {
            CancellationToken token = _readLifetime.Token;
            QuickDevicePickerSnapshot snapshot = await ReadDirectionAsync(selected.Output, token);
            if (_closed) return;
            if ((selected.Output ? snapshot.OutputError : snapshot.InputError) != null)
            {
                _model.SetSwitchMessage(selected.Output ? "Picker_VerifyOutputFailed" : "Picker_VerifyInputFailed");
                return;
            }
            bool directionIncomplete = selected.Output ? snapshot.OutputIncomplete : snapshot.InputIncomplete;
            var current = snapshot.Items.FirstOrDefault(item => item.Output == selected.Output && string.Equals(item.Id, selected.Id, StringComparison.OrdinalIgnoreCase))
                ?? (!directionIncomplete ? FindUniqueStableIdMatch(snapshot.Items, selected) : null);
            if (current == null || !current.CanSelect || (_model.ShowAllDevices ? !current.Available : !current.Configured))
            {
                refreshAfterSwitch = true;
                _model.SetSwitchMessage("Picker_Unavailable");
                return;
            }
            if (current.Current)
            {
                refreshAfterSwitch = KeepOpenToggle.IsChecked == true;
                _model.SetSwitchMessage(null);
                if (!refreshAfterSwitch) Dismiss();
                return;
            }
            bool success = await _switchDevice(current);
            if (success) DeviceSwitched?.Invoke(current.Output);
            if (_closed) return;
            if (success && KeepOpenToggle.IsChecked == true)
            {
                refreshAfterSwitch = true;
                _model.SetMessage("Common_Empty");
                _model.SetSwitchMessage(null);
            }
            else if (success) Dismiss();
            else
            {
                refreshAfterSwitch = true;
                _model.SetSwitchMessage("Picker_SwitchFailed");
            }
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex)
        {
            if (!_closed) _model.SetSwitchMessage("Picker_SwitchError");
            Logger.Instance.Warning("QuickDevicePicker", "device-picker-switch-failed", nameof(SwitchAsync), ex);
        }
        finally
        {
            _model.Busy = false;
            if (refreshAfterSwitch && !_closed) await RefreshAsync();
            else if (CanRefreshAutomatically) await DrainRefreshRequestsAsync();
        }
    }

    private static QuickDevicePickerItem? FindUniqueStableIdMatch(
        IReadOnlyList<QuickDevicePickerItem> items,
        QuickDevicePickerItem selected)
    {
        if (string.IsNullOrEmpty(selected.StableId)) return null;
        QuickDevicePickerItem? match = null;
        foreach (QuickDevicePickerItem item in items)
        {
            if (item.Output != selected.Output
                || !string.Equals(item.StableId, selected.StableId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match != null) return null;
            match = item;
        }

        return match;
    }

    internal void Dismiss(bool restoreFocus = true)
    {
        if (_closed) return;
        bool ownedFocus = !IsPinned && GetForegroundWindow() == new WindowInteropHelper(this).Handle;
        Close();
        if (restoreFocus && ownedFocus && IsWindow(_previousWindow)) _ = SetForegroundWindow(_previousWindow);
    }

    private bool HasOpenMenu() => WindowOptionsButton.ContextMenu?.IsOpen == true;

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _pressedDeviceId = null;
        if (!_ready || _closed || KeepOpenToggle.IsChecked == true || _layout?.IsChangingMode == true) return;
        if (!HasOpenMenu()) { Dismiss(false); return; }
        // A popup can close as a consequence of clicking outside the flyout.
        // Let WPF settle that transition before deciding whether the flyout lost focus.
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_closed && !IsActive && KeepOpenToggle.IsChecked != true && _layout?.IsChangingMode != true && !HasOpenMenu())
                Dismiss(false);
        }));
    }
    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        double beforeLeft = Left, beforeTop = Top;
        _layout.Drag(e);
        if (!IsPinned && (Left != beforeLeft || Top != beforeTop)) _manuallyMoved = true;
    }
    private void OnRefreshDevices(object sender, RoutedEventArgs e)
    {
        if (!_model.Busy) _ = RefreshAsync();
    }

    private void OnWindowOptions(object sender, RoutedEventArgs e) => _layout.OpenOptions((Button)sender);
    private void OnOpenMainWindow(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        if (!IsPinned) Dismiss(restoreFocus: false);
        _openMainWindow?.Invoke();
    }
    private void OnMoveWindow(object sender, RoutedEventArgs e)
    {
        if (!IsPinned) _manuallyMoved = true;
        _layout.BeginMoveOrResize(false);
    }
    private void OnResizeWindow(object sender, RoutedEventArgs e) => _layout.BeginMoveOrResize(true);
    private void OnResetWindowLayout(object sender, RoutedEventArgs e) => _layout.ResetLayout(() =>
    {
        _manuallyMoved = false;
        nint reference = new WindowInteropHelper(this).Handle;
        PositionOnTargetMonitor(force: true, referenceWindow: reference);
        UpdatePickerHeight(reposition: false);
        PositionOnTargetMonitor(force: true, referenceWindow: reference);
    });
    private void OnCloseClick(object sender, RoutedEventArgs e) => Dismiss();
    private void OnFindExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (_closed || _model.Busy) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
        e.Handled = true;
    }
    private async void OnSwitchClick(object sender, RoutedEventArgs e) => await RunGuardedSwitchAsync(nameof(OnSwitchClick));
    private void OnDevicePointerDown(object sender, MouseButtonEventArgs e)
    {
        _pressedDeviceId = ItemsControl.ContainerFromElement(DeviceList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: QuickDevicePickerItem device }
            ? device.Id
            : null;
    }
    private async void OnDeviceClick(object sender, MouseButtonEventArgs e)
    {
        string? pressedId = _pressedDeviceId;
        _pressedDeviceId = null;
        if (pressedId != null
            && ItemsControl.ContainerFromElement(DeviceList, e.OriginalSource as DependencyObject) is ListBoxItem item
            && item.DataContext is QuickDevicePickerItem device
            && string.Equals(pressedId, device.Id, StringComparison.OrdinalIgnoreCase))
        {
            _model.Selected = device;
            await RunGuardedSwitchAsync(nameof(OnDeviceClick));
        }
    }
    private async Task RunGuardedSwitchAsync(string caller)
    {
        try { await SwitchAsync(); }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { Logger.Instance.Warning("QuickDevicePicker", "device-picker-switch-handler-failed", caller, ex); }
    }
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Rebinding a changed selected row is not a user navigation request.
        if (!_model.IsRefreshingRows && DeviceList.SelectedItem != null) DeviceList.ScrollIntoView(DeviceList.SelectedItem);
    }
    private void FocusSelectedListItem()
    {
        if (!DeviceList.HasItems) return;
        object? selected = DeviceList.SelectedItem ?? DeviceList.Items[0];
        if (selected == null)
        {
            DeviceList.Focus();
            return;
        }
        DeviceList.ScrollIntoView(selected);
        ListBoxItem? container = DeviceList.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem;
        if (container == null)
        {
            DeviceList.UpdateLayout();
            container = DeviceList.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem;
        }
        if (container != null) container.Focus();
        else DeviceList.Focus();
    }
    internal void SelectDirection(bool output)
    {
        if (!_closed && !_model.Busy) DeviceTabs.SelectedIndex = output ? 0 : 1;
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != DeviceTabs) return;
        _model.Output = DeviceTabs.SelectedIndex == 0;
        if (_ready)
        {
            UpdatePickerHeight();
            if (DeviceList.HasItems) FocusSelectedListItem();
            else SearchBox.Focus();
            _ = RefreshAsync();
        }
    }
    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (InfoPopupService.Instance.TryDismissKeyboardHelp(this)) return;
            if (!_model.Busy && !string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Clear();
                return;
            }
            Dismiss();
        }
        else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
        { if (!e.IsRepeat) KeepOpenToggle.IsChecked = KeepOpenToggle.IsChecked != true; e.Handled = true; }
        else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control && IsPinned)
        { if (!e.IsRepeat) _layout.ToggleTopmost(); e.Handled = true; }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && !_model.Busy)
        { e.Handled = true; if (!e.IsRepeat) _ = RefreshAsync(); }
        else if (!_model.Busy && SectionNavigation.Target(e.Key, Keyboard.Modifiers, DeviceTabs.SelectedIndex, 2) is int next)
        { e.Handled = true; if (!e.IsRepeat) DeviceTabs.SelectedIndex = next; }
        else if (e.Key is Key.Up or Key.Down && !_model.Busy && Keyboard.Modifiers == ModifierKeys.None
            && IsSelectionSource(e.OriginalSource))
        {
            e.Handled = true;
            bool focusInList = (DeviceList.IsKeyboardFocusWithin && !SearchBox.IsKeyboardFocusWithin)
                || ReferenceEquals(e.OriginalSource, this);
            _model.Move(e.Key == Key.Up ? -1 : 1);
            if (focusInList) FocusSelectedListItem();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && IsSelectionSource(e.OriginalSource))
        {
            e.Handled = true;
            if (!e.IsRepeat) await RunGuardedSwitchAsync(nameof(OnPreviewKeyDown));
        }
    }

    private bool IsSelectionSource(object origin) => origin is UIElement source
        && (ReferenceEquals(source, this) || ReferenceEquals(source, SearchBox) || ReferenceEquals(source, DeviceList)
            || SearchBox.IsAncestorOf(source) || DeviceList.IsAncestorOf(source));

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_model.Busy || SearchBox.IsKeyboardFocusWithin
            || (e.Text == " " && e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase or ListBoxItem)
            || string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl)) return;
        SearchBox.Focus();
        SearchBox.SelectedText = e.Text;
        SearchBox.CaretIndex = SearchBox.SelectionStart + SearchBox.SelectionLength;
        SearchBox.SelectionLength = 0;
        e.Handled = true;
    }
}
