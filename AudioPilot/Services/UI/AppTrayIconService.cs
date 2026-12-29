using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.ViewModels;
using H.NotifyIcon;
using H.NotifyIcon.Core;

namespace AudioPilot.Services.UI
{
    internal interface IAppTrayRuntimeActions
    {
        int OutputCycleDeviceCount { get; }
        int InputCycleDeviceCount { get; }
        bool OutputHotkeysEnabled { get; }
        bool InputHotkeysEnabled { get; }
        string? ToggleVisibilityHotkey { get; }
        (string? Output, string? Input) SwitchHotkeys { get; }
        (string? QuickMixer, string? QuickDevicePicker) QuickPanelHotkeys => (null, null);
        IReadOnlyList<AppTrayMenuBuilder.TrayRoutine> Routines { get; }
        Task<bool> RequestShowAsync(MainWindowOpenTarget target = MainWindowOpenTarget.Default);
        void RequestHide();
        void SelectSettings();
        Task SwitchOutputAsync();
        Task SwitchInputAsync();
        Task RunRoutineAsync(string routineId);
        bool AutomaticRoutinesPaused { get; }
        DateTimeOffset? AutomaticRoutinesResumeUtc => null;
        bool HasAutomaticRoutines { get; }
        void PauseAutomaticRoutines(TimeSpan? duration);
        void ResumeAutomaticRoutines();
        TrayLeftClickAction TrayLeftClickAction => TrayLeftClickAction.ToggleWindow;
        TrayLeftClickAction TrayDoubleClickAction => TrayLeftClickAction.None;
        TrayLeftClickAction TrayMiddleClickAction => TrayLeftClickAction.None;
        Task<bool> ToggleWindowVisibilityAsync() => RequestShowAsync();
        Task<bool> ToggleMuteOutputAsync() => Task.FromResult(false);
        Task<bool> ToggleMuteInputAsync() => Task.FromResult(false);
        Task<bool> ToggleDeafenAsync() => Task.FromResult(false);
        string? NowPlayingHotkey => null;
        void ShowNowPlaying(bool toggle) { }
        void ShowQuickMixer() { }
        void ShowQuickDevicePicker() { }
        void ToggleQuickMixerFromTray() { }
        void ToggleQuickDevicePickerFromTray() { }
        bool IsUnpinnedQuickFlyoutOpenOrJustClosed(TrayLeftClickAction action) => false;
        void DismissUnpinnedQuickFlyout(TrayLeftClickAction action) { }
    }

    internal sealed class AppViewModelTrayRuntimeActions(
        AppViewModel appVm,
        Func<Task<bool>>? toggleMuteOutputAsync = null,
        Func<Task<bool>>? toggleMuteInputAsync = null,
        Func<Task<bool>>? toggleDeafenAsync = null) : IAppTrayRuntimeActions
    {
        private readonly AppViewModel _appVm = appVm ?? throw new ArgumentNullException(nameof(appVm));
        private readonly Func<Task<bool>>? _toggleMuteOutputAsync = toggleMuteOutputAsync;
        private readonly Func<Task<bool>>? _toggleMuteInputAsync = toggleMuteInputAsync;
        private readonly Func<Task<bool>>? _toggleDeafenAsync = toggleDeafenAsync;

        public int OutputCycleDeviceCount => _appVm.OutputCycleDevices.Count;
        public int InputCycleDeviceCount => _appVm.InputCycleDevices.Count;
        public bool OutputHotkeysEnabled => _appVm.OutputHotkeysEnabled;
        public bool InputHotkeysEnabled => _appVm.InputHotkeysEnabled;
        public string? ToggleVisibilityHotkey => _appVm.GetTrayMenuToggleAppVisibilityHotkey();
        public (string? Output, string? Input) SwitchHotkeys => _appVm.GetTrayMenuSwitchHotkeys();
        public (string? QuickMixer, string? QuickDevicePicker) QuickPanelHotkeys => _appVm.GetTrayMenuQuickPanelHotkeys();
        public IReadOnlyList<AppTrayMenuBuilder.TrayRoutine> Routines => _appVm.GetTrayMenuRoutines();
        public Task<bool> RequestShowAsync(MainWindowOpenTarget target = MainWindowOpenTarget.Default) =>
            _appVm.ShowWindowAsync(target);
        public void RequestHide() => _appVm.MinimizeWindow(honorShowCooldown: false);
        public void SelectSettings() => _appVm.SelectedSettingsTabIndex = 3;
        public Task SwitchOutputAsync() => _appVm.SwitchDevicesAsync(false, false, _appVm.Deafen).AsTask();
        public Task SwitchInputAsync() => _appVm.SwitchInputDevicesAsync().AsTask();
        public Task RunRoutineAsync(string routineId) => _appVm.RunRoutineFromTrayAsync(routineId);
        public bool AutomaticRoutinesPaused => _appVm.AutomaticRoutinesPaused;
        public DateTimeOffset? AutomaticRoutinesResumeUtc => _appVm.AutomaticRoutinesResumeUtc;
        public bool HasAutomaticRoutines => _appVm.HasAutomaticRoutines;
        public void PauseAutomaticRoutines(TimeSpan? duration) => _appVm.PauseAutomaticRoutines(duration);
        public void ResumeAutomaticRoutines() => _appVm.ResumeAutomaticRoutines();
        public TrayLeftClickAction TrayLeftClickAction => _appVm.CurrentSettings?.App.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow;
        public TrayLeftClickAction TrayDoubleClickAction => _appVm.CurrentSettings?.App.TrayDoubleClickAction ?? TrayLeftClickAction.None;
        public TrayLeftClickAction TrayMiddleClickAction => _appVm.CurrentSettings?.App.TrayMiddleClickAction ?? TrayLeftClickAction.None;
        public Task<bool> ToggleWindowVisibilityAsync() => _appVm.ToggleWindowVisibilityAsync();
        public async Task<bool> ToggleMuteOutputAsync() =>
            _toggleMuteOutputAsync != null
                ? await _toggleMuteOutputAsync()
                : (await _appVm.ChangeMuteStateAsync(() => _appVm.MuteOutput = !_appVm.MuteOutput, source: "tray")).Succeeded;
        public async Task<bool> ToggleMuteInputAsync() =>
            _toggleMuteInputAsync != null
                ? await _toggleMuteInputAsync()
                : (await _appVm.ChangeMuteStateAsync(() => _appVm.MuteInput = !_appVm.MuteInput, source: "tray")).Succeeded;
        public async Task<bool> ToggleDeafenAsync() =>
            _toggleDeafenAsync != null
                ? await _toggleDeafenAsync()
                : (await _appVm.ChangeMuteStateAsync(() => _appVm.Deafen = !_appVm.Deafen, source: "tray")).Succeeded;
        public string? NowPlayingHotkey => _appVm.CurrentSettings?.Hotkeys.Media.NowPlaying;
        public void ShowNowPlaying(bool toggle)
        {
            if (toggle) _appVm.ToggleNowPlaying(); else _appVm.ShowNowPlaying();
        }
        public void ShowQuickMixer() => _appVm.ShowQuickMixer();
        public void ShowQuickDevicePicker() => _appVm.ShowQuickDevicePicker();
        public void ToggleQuickMixerFromTray() => _appVm.ToggleQuickMixerFromTray();
        public void ToggleQuickDevicePickerFromTray() => _appVm.ToggleQuickDevicePickerFromTray();
        public bool IsUnpinnedQuickFlyoutOpenOrJustClosed(TrayLeftClickAction action) => action switch
        {
            TrayLeftClickAction.NowPlaying => _appVm.IsTransientPlayerOpenOrJustClosed(),
            TrayLeftClickAction.QuickMixer => _appVm.IsUnpinnedQuickMixerOpenOrJustClosed(),
            TrayLeftClickAction.QuickDevicePicker => _appVm.IsUnpinnedQuickDevicePickerOpenOrJustClosed(),
            _ => false,
        };
        public void DismissUnpinnedQuickFlyout(TrayLeftClickAction action)
        {
            if (action == TrayLeftClickAction.NowPlaying) _appVm.DismissTransientPlayer();
            else if (action == TrayLeftClickAction.QuickMixer)
            {
                _appVm.DismissUnpinnedQuickMixer();
            }
            else if (action == TrayLeftClickAction.QuickDevicePicker)
            {
                _appVm.DismissUnpinnedQuickDevicePicker();
            }
        }
    }

    internal sealed partial class AppTrayIconService : IAppTrayIconService
    {
        private bool? _pushToTalkRegistered;
        private TrayMicrophoneState _microphoneState;
        private TrayMicrophoneState _renderedMicrophoneState;
        private string IconDescription => TrayMicrophoneIcon.Describe(LocalizationService.Default, _microphoneState,
            _pushToTalkRegistered, Speech.SpeechAnalysis.IsAnalyzing);

        internal void SetPushToTalkStatus(bool? registered)
        {
            _pushToTalkRegistered = registered;
            _taskbarIcon?.ToolTipText = IconDescription;
        }

        internal void SetMicrophoneIndicator(TrayMicrophoneState state)
        {
            if (_microphoneState == state || Volatile.Read(ref _shutdownStarted) != 0) return;
            _microphoneState = state;
            if (CanRefreshIcon && !EnsureVisible(logFailure: false)) OnTrayIconMetricsChanged(null, EventArgs.Empty);
        }

        private const int MaxIconRefreshRetries = 40;
        private readonly Application _application;
        private readonly Logger _logger;
        private readonly IAppDialogService _dialogs;
        private readonly Func<int> _getIconPixelSize;
        private readonly Func<TimeSpan?> _requestPauseDuration;
        private readonly Func<TimeSpan> _getLeftClickDeferralDelay;
        private PauseDurationWindow? _pauseDurationWindow;
        private TaskbarIcon? _taskbarIcon;
        private bool _hasTraySender;
        private ContextMenu? _contextMenu;
        private volatile bool _updateActionsSuspended;
        private bool _openingWindowsSettings;
        internal void SetUpdateActionsSuspended(bool suspended)
        {
            _updateActionsSuspended = suspended;
            if (suspended) CancelPendingLeftClick();
            if (_contextMenu is { } menu)
            {
                if (suspended) menu.IsOpen = false;
                menu.IsEnabled = !suspended;
            }
        }
        private TaskCompletionSource? _contextMenuClosed;
        private IAppTrayRuntimeActions? _runtimeActions;
        private IAppMainWindowManager? _windowManager;
        private Func<Task>? _requestShutdown;
        private ImageSource? _icon;
        private ImageSource? _customIcon;
        private int _iconPixelSize;
        private int _iconRefreshPending;
        private DispatcherTimer? _iconRefreshRetry;
        private int _iconRefreshRetriesRemaining;
        private DispatcherTimer? _pendingLeftClickTimer;
        private TaskCompletionSource<bool>? _pendingLeftClickCompletion;
        private int _presentationPrewarmState;
        private int _firstMenuOpenLogged;
        private int _shutdownStarted;
        private int _disposeStarted;
        private bool _returnFocusToTray;
        private Point? _menuAnchor;
        private bool _suppressNextLeftMouseUp;
        private bool _suppressNextLeftMouseUpForFlyout;
        private bool _suppressNextMiddleMouseUpForFlyout;
        private long _lastDoubleClickTimestamp;
        private static readonly TimeSpan DoubleClickLeftMouseUpSuppressionWindow = TimeSpan.FromMilliseconds(500);

        [LibraryImport("user32.dll")]
        private static partial uint GetDoubleClickTime();

        internal static TimeSpan ResolveLeftClickDeferralDelay()
        {
            uint doubleClickMs = GetDoubleClickTime();
            int clampedMs = doubleClickMs == 0 ? 500 : Math.Clamp((int)Math.Min(doubleClickMs, int.MaxValue), 150, 500);
            return TimeSpan.FromMilliseconds(clampedMs);
        }

        internal AppTrayIconService(
            Application application,
            IAppDialogService dialogs,
            Logger? logger = null,
            Func<int>? getIconPixelSize = null,
            Func<TimeSpan?>? requestPauseDuration = null,
            Func<TimeSpan>? getLeftClickDeferralDelay = null)
        {
            _application = application ?? throw new ArgumentNullException(nameof(application));
            _balloons = new TrayBalloonQueue(application.Dispatcher, GetBalloonFallbackDelay);
            _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
            _logger = logger ?? Logger.Instance;
            _getIconPixelSize = getIconPixelSize ?? AppTrayIconMetrics.GetPixelSize;
            _requestPauseDuration = requestPauseDuration ?? RequestPauseDuration;
            _getLeftClickDeferralDelay = getLeftClickDeferralDelay ?? ResolveLeftClickDeferralDelay;
            Speech.SpeechAnalysis.StatusChanged += RefreshIconDescription;
            LocalizationService.Default.PropertyChanged += OnLanguageChanged;
        }

        private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(LocalizationService.Revision)) RefreshIconDescription();
        }

        private void RefreshIconDescription()
        {
            if (_application.Dispatcher.HasShutdownStarted) return;
            _ = _application.Dispatcher.InvokeAsync(() =>
            {
                if (Volatile.Read(ref _disposeStarted) == 0) _taskbarIcon?.ToolTipText = IconDescription;
            });
        }

        public bool IsReady => _taskbarIcon is { IsCreated: true, IsDisposed: false, TrayIcon.Visibility: IconVisibility.Visible }
            && Volatile.Read(ref _shutdownStarted) == 0;

        internal bool IsPresentationPrewarmedForTests => Volatile.Read(ref _presentationPrewarmState) == 2;
        internal int PresentationPrewarmAttemptCountForTests { get; private set; }
        internal TaskbarIcon? TaskbarIconForTests => _taskbarIcon;

        internal void AttachRuntime(
            IAppTrayRuntimeActions runtimeActions,
            IAppMainWindowManager windowManager,
            Func<Task> requestShutdown)
        {
            _runtimeActions = runtimeActions ?? throw new ArgumentNullException(nameof(runtimeActions));
            _windowManager = windowManager ?? throw new ArgumentNullException(nameof(windowManager));
            _requestShutdown = requestShutdown ?? throw new ArgumentNullException(nameof(requestShutdown));
        }

        public bool EnsureVisible(ImageSource? icon = null, bool logFailure = true)
        {
            if (!_application.Dispatcher.CheckAccess())
            {
                if (_application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
                {
                    return false;
                }

                try
                {
                    return _application.Dispatcher.Invoke(() => EnsureVisible(icon, logFailure));
                }
                catch (InvalidOperationException) when (
                    _application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
                {
                    return false;
                }
                catch (OperationCanceledException) when (
                    _application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
                {
                    return false;
                }
            }

            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0)
            {
                return false;
            }

            try
            {
                EnsureCreated();
                _customIcon = icon ?? _customIcon;
                int pixelSize = Math.Clamp(_getIconPixelSize(), 16, 256);
                if (!ReferenceEquals(_customIcon, _icon) || _iconPixelSize != pixelSize || _taskbarIcon!.Icon == null
                    || _renderedMicrophoneState != _microphoneState)
                {
                    var previous = _taskbarIcon!.Icon;
                    var next = CreateIcon(pixelSize);
                    try { _taskbarIcon.Icon = next; }
                    catch { next.Dispose(); throw; }
                    previous?.Dispose();
                    _renderedMicrophoneState = _microphoneState;
                    _icon = _customIcon;
                    _iconPixelSize = pixelSize;
                }
                _taskbarIcon.ToolTipText = IconDescription;
                _taskbarIcon.Visibility = Visibility.Visible;
                bool wasCreated = _taskbarIcon.IsCreated;
                _taskbarIcon.ForceCreate(enablesEfficiencyMode: false);
                if (!wasCreated && IsReady)
                {
                    _hasTraySender = AppShellIntegration.SetTraySender(_taskbarIcon.TrayIcon.WindowHandle);
                    _logger.Info("AppTrayIconService", "tray-runtime-ready | registered=true ownerWindow=false");
                }
                return IsReady;
            }
            catch (Exception ex)
            {
                if (logFailure)
                {
                    _logger.Error(
                        "AppTrayIconService",
                        () => $"tray-initialization-failed | error={ex.GetType().Name}",
                        nameof(EnsureVisible),
                        ex);
                }
                else
                {
                    _logger.Debug("AppTrayIconService", () => $"tray-registration-retry | error={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                }
                return false;
            }
        }

        private System.Drawing.Icon CreateIcon(int pixelSize)
        {
            if (_microphoneState != TrayMicrophoneState.Off)
                return TrayMicrophoneIcon.Create(_microphoneState, pixelSize);
            // Keep all ICO frames available to native selection; avoid re-encoding a WPF bitmap.
            using Stream stream = _customIcon is BitmapSource bitmap ? bitmap.ToStream()
                : _customIcon?.ToStream() ?? AppIconImageProvider.OpenIconStream();
            return new System.Drawing.Icon(stream, pixelSize, pixelSize);
        }

        private void EnsureCreated()
        {
            if (_taskbarIcon != null)
            {
                return;
            }

            TaskbarIcon? taskbarIcon = null;
            try
            {
                ContextMenu contextMenu = new()
                {
                    Name = "AudioPilotTrayContextMenu",
                    IsEnabled = !_updateActionsSuspended,
                };
                contextMenu.SetResourceReference(FrameworkElement.StyleProperty, "AppTrayContextMenuStyle");
                LocalizationContext.SetText(contextMenu, System.Windows.Automation.AutomationProperties.NameProperty, new("Tray_MenuName"));
                contextMenu.Opened += OnContextMenuOpened;
                contextMenu.Closed += OnContextMenuClosed;
                contextMenu.PreviewKeyDown += OnContextMenuPreviewKeyDown;
                contextMenu.PreviewMouseDown += OnContextMenuPreviewMouseDown;

                taskbarIcon = new TaskbarIcon
                {
                    ContextMenu = contextMenu,
                    ToolTipText = IconDescription,
                    Visibility = Visibility.Visible,
                    MenuActivation = PopupActivationMode.None,
                };
                taskbarIcon.TrayContextMenuOpen += OnTrayContextMenuOpen;
                taskbarIcon.TrayMouseDoubleClick += OnTrayMouseDoubleClick;
                taskbarIcon.TrayBalloonTipClicked += OnTrayBalloonTipClicked;
                taskbarIcon.TrayBalloonTipClosed += OnTrayBalloonTipClosed;
                taskbarIcon.TrayKeyboardKeySelect += OnTrayKeyboardKeySelect;
                taskbarIcon.TrayIcon.MessageWindow.KeyboardEventReceived += OnTrayKeyboardEvent;
                taskbarIcon.TrayIcon.MessageWindow.MouseEventReceived += OnTrayMouseEvent;
                taskbarIcon.TrayIcon.MessageWindow.DpiChanged += OnTrayIconMetricsChanged;
                taskbarIcon.TrayIcon.MessageWindow.TaskbarCreated += OnTrayIconMetricsChanged;

                _contextMenu = contextMenu;
                _taskbarIcon = taskbarIcon;
            }
            catch
            {
                if (taskbarIcon != null)
                {
                    taskbarIcon.TrayContextMenuOpen -= OnTrayContextMenuOpen;
                    taskbarIcon.TrayMouseDoubleClick -= OnTrayMouseDoubleClick;
                    taskbarIcon.TrayBalloonTipClicked -= OnTrayBalloonTipClicked;
                    taskbarIcon.TrayBalloonTipClosed -= OnTrayBalloonTipClosed;
                    taskbarIcon.TrayKeyboardKeySelect -= OnTrayKeyboardKeySelect;
                    taskbarIcon.TrayIcon.MessageWindow.KeyboardEventReceived -= OnTrayKeyboardEvent;
                    taskbarIcon.TrayIcon.MessageWindow.MouseEventReceived -= OnTrayMouseEvent;
                    taskbarIcon.TrayIcon.MessageWindow.DpiChanged -= OnTrayIconMetricsChanged;
                    taskbarIcon.TrayIcon.MessageWindow.TaskbarCreated -= OnTrayIconMetricsChanged;
                    taskbarIcon.Dispose();
                }

                throw;
            }
        }

        private void OnTrayIconMetricsChanged(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher)
                || Interlocked.Exchange(ref _iconRefreshPending, 1) != 0) return;
            try
            {
                _ = _application.Dispatcher.InvokeAsync(() =>
                {
                    Interlocked.Exchange(ref _iconRefreshPending, 0);
                    if (!CanRefreshIcon || EnsureVisible(logFailure: false))
                    {
                        StopIconRefreshRetry();
                    }
                    else if (_iconRefreshRetry == null)
                    {
                        _iconRefreshRetriesRemaining = MaxIconRefreshRetries;
                        _iconRefreshRetry = new DispatcherTimer(DispatcherPriority.Loaded, _application.Dispatcher)
                        {
                            Interval = TimeSpan.FromMilliseconds(250),
                        };
                        _iconRefreshRetry.Tick += RetryIconRefresh;
                        _iconRefreshRetry.Start();
                    }
                }, DispatcherPriority.Loaded);
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                Interlocked.Exchange(ref _iconRefreshPending, 0);
            }
        }

        private bool CanRefreshIcon => Volatile.Read(ref _shutdownStarted) == 0 && Volatile.Read(ref _disposeStarted) == 0
            && _taskbarIcon is { Visibility: Visibility.Visible, IsDisposed: false };

        private void RetryIconRefresh(object? sender, EventArgs e)
        {
            if (!CanRefreshIcon || EnsureVisible(logFailure: false))
            {
                StopIconRefreshRetry();
            }
            else if (--_iconRefreshRetriesRemaining == 0)
            {
                StopIconRefreshRetry();
                _logger.Warning("AppTrayIconService", "tray-registration-recovery-exhausted");
            }
        }

        private void StopIconRefreshRetry()
        {
            if (_iconRefreshRetry is not { } timer) return;
            _iconRefreshRetry = null;
            timer.Stop();
            timer.Tick -= RetryIconRefresh;
        }

        private void OnTrayContextMenuOpen(object sender, RoutedEventArgs e)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || _updateActionsSuspended)
            {
                _contextMenu?.IsOpen = false;
                return;
            }

            try
            {
                long started = Stopwatch.GetTimestamp();
                RebindContextMenuTheme();
                PopulateContextMenu();
                if (Interlocked.Exchange(ref _firstMenuOpenLogged, 1) == 0)
                {
                    _logger.Info(
                        "AppTrayIconService",
                        () => $"tray-menu-first-open-complete | prewarmed={IsPresentationPrewarmedForTests} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
                }
            }
            catch (Exception ex)
            {
                _logger.Error("AppTrayIconService", "Themed tray menu failed", nameof(OnTrayContextMenuOpen), ex);
                if (_contextMenu != null)
                {
                    _contextMenu.Items.Clear();
                    MenuItem unavailable = AppTrayMenuBuilder.CreateTrayMenuItem(
                        new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.Unavailable, "AudioPilot menu unavailable"));
                    unavailable.IsEnabled = false;
                    _contextMenu.Items.Add(unavailable);
                    foreach (AppTrayMenuBuilder.TrayMenuEntry entry in new[]
                    {
                        new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow, "Show AudioPilot"),
                        new AppTrayMenuBuilder.TrayMenuEntry(AppTrayMenuBuilder.TrayMenuEntryKind.Exit, "Exit"),
                    })
                    {
                        MenuItem item = AppTrayMenuBuilder.CreateTrayMenuItem(entry);
                        AttachAction(item, entry);
                        _contextMenu.Items.Add(item);
                    }
                }
            }
        }

        private void OnTrayKeyboardEvent(object? sender, MessageWindow.KeyboardEventReceivedEventArgs e)
        {
            if (e.KeyboardEvent == KeyboardEvent.ContextMenu)
            {
                ShowContextMenuAt(e.Point);
            }
        }

        private void OnTrayMouseEvent(object? sender, MessageWindow.MouseEventReceivedEventArgs e)
        {
            if (e.MouseEvent == MouseEvent.IconRightMouseUp)
            {
                ShowContextMenuAt(e.Point);
            }
            else if (e.MouseEvent == MouseEvent.IconLeftMouseDown)
            {
                TrayLeftClickAction action = _runtimeActions?.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow;
                _suppressNextLeftMouseUpForFlyout = _runtimeActions?.IsUnpinnedQuickFlyoutOpenOrJustClosed(action) == true;
            }
            else if (e.MouseEvent == MouseEvent.IconLeftMouseUp)
            {
                HandleTrayLeftClick();
            }
            else if (e.MouseEvent is MouseEvent.IconMiddleMouseDown or MouseEvent.IconMiddleDoubleClick)
            {
                TrayLeftClickAction middleAction = _runtimeActions?.TrayMiddleClickAction ?? TrayLeftClickAction.None;
                _suppressNextMiddleMouseUpForFlyout = _runtimeActions?.IsUnpinnedQuickFlyoutOpenOrJustClosed(middleAction) == true;
            }
            else if (e.MouseEvent == MouseEvent.IconMiddleMouseUp)
            {
                HandleTrayMiddleClick();
            }
        }

        private void HandleTrayLeftClick()
        {
            if (!IsReady)
            {
                return;
            }

            _ = HandleTrayLeftClickCoreAsync();
        }

        private void HandleTrayMiddleClick()
        {
            if (!IsReady)
            {
                return;
            }

            _ = HandleTrayMiddleClickCoreAsync();
        }

        internal Task<bool> HandleTrayMiddleClickCoreAsync()
        {
            CancelPendingLeftClick();
            if (_suppressNextMiddleMouseUpForFlyout)
            {
                _suppressNextMiddleMouseUpForFlyout = false;
                return Task.FromResult(false);
            }

            if (_updateActionsSuspended
                || Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || _contextMenu?.IsOpen == true
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return Task.FromResult(false);
            }

            TrayLeftClickAction middleAction = _runtimeActions?.TrayMiddleClickAction ?? TrayLeftClickAction.None;
            if (middleAction == TrayLeftClickAction.None)
            {
                return Task.FromResult(false);
            }

            return ExecuteClickActionSafeAsync(middleAction, "tray-middle-click");
        }

        internal Task<bool> HandleTrayLeftClickCoreAsync()
        {
            if (_suppressNextLeftMouseUpForFlyout)
            {
                _suppressNextLeftMouseUpForFlyout = false;
                _suppressNextLeftMouseUp = false;
                CancelPendingLeftClick();
                return Task.FromResult(false);
            }

            if (_suppressNextLeftMouseUp)
            {
                _suppressNextLeftMouseUp = false;
                if (Stopwatch.GetElapsedTime(_lastDoubleClickTimestamp) < DoubleClickLeftMouseUpSuppressionWindow)
                {
                    CancelPendingLeftClick();
                    return Task.FromResult(false);
                }
            }

            if (_updateActionsSuspended
                || Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || _contextMenu?.IsOpen == true
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return Task.FromResult(false);
            }

            TrayLeftClickAction action = _runtimeActions?.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow;
            if (action == TrayLeftClickAction.None)
            {
                return Task.FromResult(false);
            }

            TrayLeftClickAction doubleAction = _runtimeActions?.TrayDoubleClickAction ?? TrayLeftClickAction.None;
            if (doubleAction != TrayLeftClickAction.None && doubleAction != action)
            {
                return ScheduleDeferredLeftClickAsync(action);
            }

            return ExecuteClickActionSafeAsync(action, "tray-left-click");
        }

        private Task<bool> ScheduleDeferredLeftClickAsync(TrayLeftClickAction action)
        {
            CancelPendingLeftClick();
            TimeSpan delay = _getLeftClickDeferralDelay();
            if (delay <= TimeSpan.Zero)
            {
                return ExecuteClickActionSafeAsync(action, "tray-left-click");
            }

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timer = new DispatcherTimer(DispatcherPriority.Input, _application.Dispatcher)
            {
                Interval = delay,
            };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                if (ReferenceEquals(_pendingLeftClickTimer, timer))
                {
                    _pendingLeftClickTimer = null;
                }

                if (!ReferenceEquals(Interlocked.CompareExchange(ref _pendingLeftClickCompletion, null, completion), completion)
                    || _updateActionsSuspended
                    || Volatile.Read(ref _shutdownStarted) != 0
                    || Volatile.Read(ref _disposeStarted) != 0
                    || _contextMenu?.IsOpen == true)
                {
                    completion.TrySetResult(false);
                    return;
                }

                bool executed = await ExecuteClickActionSafeAsync(action, "tray-left-click");
                completion.TrySetResult(executed);
            };
            _pendingLeftClickTimer = timer;
            Volatile.Write(ref _pendingLeftClickCompletion, completion);
            timer.Start();
            return completion.Task;
        }

        private void CancelPendingLeftClick()
        {
            if (_application.Dispatcher.CheckAccess())
            {
                _pendingLeftClickTimer?.Stop();
                _pendingLeftClickTimer = null;
            }
            Interlocked.Exchange(ref _pendingLeftClickCompletion, null)?.TrySetResult(false);
        }

        private async Task<bool> ExecuteClickActionSafeAsync(TrayLeftClickAction action, string failurePrefix)
        {
            try
            {
                if (_updateActionsSuspended) return false;
                return await ExecuteLeftClickActionAsync(action);
            }
            catch (Exception ex)
            {
                _logger.Error("AppTrayIconService", () => $"{failurePrefix}-{action.ToString().ToLowerInvariant()}-failed | error={ex.GetType().Name}", nameof(ExecuteClickActionSafeAsync), ex);
                return false;
            }
        }

        internal async Task<bool> ExecuteLeftClickActionAsync(TrayLeftClickAction action)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0)
            {
                return false;
            }

            IAppTrayRuntimeActions runtime = _runtimeActions ?? throw new InvalidOperationException("The tray runtime is not attached.");
            switch (action)
            {
                case TrayLeftClickAction.NowPlaying:
                    runtime.ShowNowPlaying(true);
                    return true;
                case TrayLeftClickAction.QuickMixer:
                    runtime.ToggleQuickMixerFromTray();
                    return true;
                case TrayLeftClickAction.QuickDevicePicker:
                    runtime.ToggleQuickDevicePickerFromTray();
                    return true;
                case TrayLeftClickAction.ToggleWindow:
                    return await runtime.ToggleWindowVisibilityAsync();
                case TrayLeftClickAction.SwitchOutput:
                    return await ExecuteSwitchAsync(output: true);
                case TrayLeftClickAction.SwitchInput:
                    return await ExecuteSwitchAsync(output: false);
                case TrayLeftClickAction.MuteOutput:
                    return await runtime.ToggleMuteOutputAsync();
                case TrayLeftClickAction.MuteInput:
                    return await runtime.ToggleMuteInputAsync();
                case TrayLeftClickAction.Deafen:
                    return await runtime.ToggleDeafenAsync();
                default:
                    return false;
            }
        }

        /// <summary>Preserves signed shell coordinates on monitors left of or above the primary display, including keyboard anchors.</summary>
        private void ShowContextMenuAt(System.Drawing.Point point)
        {
            CancelPendingLeftClick();
            if (!IsReady || _updateActionsSuspended || _contextMenu == null || _contextMenu.IsOpen)
            {
                return;
            }

            try
            {
                _menuAnchor = new Point(unchecked((short)point.X), unchecked((short)point.Y));
                DpiScale dpi = VisualTreeHelper.GetDpi(_contextMenu);
                _taskbarIcon!.ShowContextMenu(new System.Drawing.Point(
                    (int)Math.Round(_menuAnchor.Value.X / dpi.DpiScaleX),
                    (int)Math.Round(_menuAnchor.Value.Y / dpi.DpiScaleY)));
                _contextMenu.UpdateLayout();
                _ = _contextMenu.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
            catch (Exception ex)
            {
                _logger.Warning("AppTrayIconService", "tray-menu-open-failed", nameof(ShowContextMenuAt), ex);
            }
            finally
            {
                _menuAnchor = null;
            }
        }

        private void RebindContextMenuTheme()
        {
            ContextMenu? contextMenu = _contextMenu;
            if (contextMenu == null)
            {
                return;
            }

            contextMenu.SetResourceReference(FrameworkElement.StyleProperty, "AppTrayContextMenuStyle");
        }

        internal void SchedulePresentationPrewarm()
        {
            if (Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || Interlocked.CompareExchange(ref _presentationPrewarmState, 1, 0) != 0)
            {
                return;
            }

            if (_application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
            {
                Volatile.Write(ref _presentationPrewarmState, 2);
                return;
            }

            try
            {
                _ = _application.Dispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(PrewarmPresentationOnDispatcher));
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _presentationPrewarmState, 2);
                _logger.Warning(
                    "AppTrayIconService",
                    () => $"tray-menu-prewarm-schedule-failed | error={ex.GetType().Name}",
                    nameof(SchedulePresentationPrewarm),
                    ex);
            }
        }

        private void PrewarmPresentationOnDispatcher()
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0)
            {
                Volatile.Write(ref _presentationPrewarmState, 2);
                return;
            }

            long started = Stopwatch.GetTimestamp();
            PresentationPrewarmAttemptCountForTests++;
            try
            {
                PrewarmPresentationCore(_application);
                _logger.Debug(
                    "AppTrayIconService",
                    () => $"tray-menu-prewarm-complete | elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "AppTrayIconService",
                    () => $"tray-menu-prewarm-failed | error={ex.GetType().Name}",
                    nameof(PrewarmPresentationOnDispatcher),
                    ex);
            }
            finally
            {
                Volatile.Write(ref _presentationPrewarmState, 2);
            }
        }

        private static void PrewarmPresentationCore(Application application)
        {
            Style contextMenuStyle = application.TryFindResource("AppTrayContextMenuStyle") as Style
                ?? throw new InvalidOperationException("The tray context-menu style is unavailable.");
            Style menuItemStyle = application.TryFindResource("AppTrayMenuItemStyle") as Style
                ?? throw new InvalidOperationException("The tray menu-item style is unavailable.");
            Style separatorStyle = application.TryFindResource("AppTrayMenuSeparatorStyle") as Style
                ?? throw new InvalidOperationException("The tray menu-separator style is unavailable.");

            ContextMenu probeMenu = new() { Style = contextMenuStyle };
            MenuItem probeItem = AppTrayMenuBuilder.CreateTrayMenuItem(
                new AppTrayMenuBuilder.TrayMenuEntry(
                    AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow,
                    "AudioPilot",
                    GestureText: "Ctrl+Alt+H"));
            probeItem.Style = menuItemStyle;
            Separator probeSeparator = new() { Style = separatorStyle };
            probeMenu.Items.Add(probeItem);
            probeMenu.Items.Add(probeSeparator);

            _ = probeMenu.ApplyTemplate();
            _ = probeItem.ApplyTemplate();
            _ = probeSeparator.ApplyTemplate();
            probeMenu.Measure(new Size(348d, 256d));
            probeMenu.Arrange(new Rect(probeMenu.DesiredSize));
            probeMenu.UpdateLayout();
            probeMenu.Items.Clear();
        }

        private void PopulateContextMenu()
        {
            IAppTrayRuntimeActions runtime = _runtimeActions ?? throw new InvalidOperationException("The tray runtime is not attached.");
            ContextMenu contextMenu = _contextMenu ?? throw new InvalidOperationException("The tray context menu is unavailable.");
            IAppMainWindowManager windowManager = _windowManager ?? throw new InvalidOperationException("The window manager is unavailable.");

            bool hasOutputCycle = AppTrayMenuBuilder.ShouldShowSwitchMenuItem(runtime.OutputCycleDeviceCount, runtime.OutputHotkeysEnabled);
            bool hasInputCycle = AppTrayMenuBuilder.ShouldShowSwitchMenuItem(runtime.InputCycleDeviceCount, runtime.InputHotkeysEnabled);
            (string? outputSwitchHotkey, string? inputSwitchHotkey) = runtime.SwitchHotkeys;
            (string? quickMixerHotkey, string? quickDevicePickerHotkey) = runtime.QuickPanelHotkeys;

            IReadOnlyList<AppTrayMenuBuilder.TrayMenuEntry> entries = AppTrayMenuBuilder.BuildTrayMenuEntries(
                windowManager.IsVisible,
                runtime.ToggleVisibilityHotkey,
                hasOutputCycle,
                hasOutputCycle ? GetCurrentDefaultPlaybackDeviceName() : null,
                outputSwitchHotkey,
                hasInputCycle,
                hasInputCycle ? GetCurrentDefaultRecordingDeviceName() : null,
                inputSwitchHotkey,
                runtime.Routines, runtime.AutomaticRoutinesPaused, runtime.HasAutomaticRoutines,
                quickMixerHotkey, quickDevicePickerHotkey, runtime.AutomaticRoutinesResumeUtc, runtime.NowPlayingHotkey);

            contextMenu.MaxHeight = AppTrayMenuBuilder.ResolveTrayMenuMaxHeightForRuntime(_menuAnchor);
            AppTrayMenuBuilder.UpdateMenuItems(contextMenu, entries, AttachAction);
        }

        private void AttachAction(MenuItem item, AppTrayMenuBuilder.TrayMenuEntry entry)
        {
            if (entry.Kind is AppTrayMenuBuilder.TrayMenuEntryKind.Separator
                or AppTrayMenuBuilder.TrayMenuEntryKind.Unavailable)
            {
                return;
            }

            item.Click += (_, _) =>
            {
                _returnFocusToTray = false;
                ObserveUiAction(
                    () => entry.Kind is AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow
                        or AppTrayMenuBuilder.TrayMenuEntryKind.NowPlaying
                        or AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer
                        or AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker
                        or AppTrayMenuBuilder.TrayMenuEntryKind.Settings
                        or AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom
                        or AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout
                        or AppTrayMenuBuilder.TrayMenuEntryKind.WindowsSoundSettings
                        or AppTrayMenuBuilder.TrayMenuEntryKind.WindowsVolumeMixer
                        or AppTrayMenuBuilder.TrayMenuEntryKind.MicrophonePrivacy
                        or AppTrayMenuBuilder.TrayMenuEntryKind.WindowsBluetoothSettings
                        ? ShowFromTrayAsync(entry)
                        : ExecuteEntryAsync(entry),
                    $"tray-{entry.Kind.ToString().ToLowerInvariant()}-failed");
            };
        }

        /// <summary>Preserves the system opening animation while disabling the closing fade that delays window activation.</summary>
        private void OnContextMenuOpened(object sender, RoutedEventArgs e)
        {
            CancelPendingLeftClick();
            _returnFocusToTray = false;
            _contextMenuClosed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (sender is ContextMenu menu && LogicalTreeHelper.GetParent(menu) is Popup popup)
            {
                popup.SetCurrentValue(Popup.PopupAnimationProperty, PopupAnimation.None);
            }
        }

        private void OnContextMenuClosed(object sender, RoutedEventArgs e)
        {
            if (sender is ContextMenu menu && LogicalTreeHelper.GetParent(menu) is Popup popup)
            {
                popup.SetResourceReference(Popup.PopupAnimationProperty, SystemParameters.MenuPopupAnimationKey);
            }
            Interlocked.Exchange(ref _contextMenuClosed, null)?.TrySetResult();
            if (_returnFocusToTray && IsReady)
            {
                try
                {
                    _taskbarIcon!.TrayIcon.SetFocus();
                }
                catch (Exception ex)
                {
                    _logger.Debug("AppTrayIconService", () => $"tray-focus-return-failed | error={ex.GetType().Name}");
                }
            }
            _returnFocusToTray = false;
        }

        private void OnContextMenuPreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool submenuOpen = sender is ContextMenu menu && HasOpenSubmenu(menu);
            _returnFocusToTray = e.Key == Key.Escape && !submenuOpen;
        }

        private void OnContextMenuPreviewMouseDown(object sender, MouseButtonEventArgs e) => _returnFocusToTray = false;

        private static bool HasOpenSubmenu(ItemsControl parent)
        {
            foreach (object item in parent.Items)
            {
                if (item is MenuItem { IsSubmenuOpen: true })
                {
                    return true;
                }
            }

            return false;
        }

        private void OnTrayMouseDoubleClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _ = HandleTrayDoubleClickCoreAsync();
        }

        internal async Task<bool> HandleTrayDoubleClickCoreAsync()
        {
            CancelPendingLeftClick();
            if (Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || _updateActionsSuspended
                || _contextMenu?.IsOpen == true
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }

            TrayLeftClickAction leftAction = _runtimeActions?.TrayLeftClickAction ?? TrayLeftClickAction.ToggleWindow;
            TrayLeftClickAction doubleAction = _runtimeActions?.TrayDoubleClickAction ?? TrayLeftClickAction.None;
            if (doubleAction == TrayLeftClickAction.None)
            {
                _suppressNextLeftMouseUpForFlyout = _runtimeActions?.IsUnpinnedQuickFlyoutOpenOrJustClosed(leftAction) == true;
                if (leftAction is TrayLeftClickAction.NowPlaying or TrayLeftClickAction.ToggleWindow or TrayLeftClickAction.QuickMixer or TrayLeftClickAction.QuickDevicePicker
                    or TrayLeftClickAction.MuteOutput or TrayLeftClickAction.MuteInput or TrayLeftClickAction.Deafen)
                {
                    _suppressNextLeftMouseUp = true;
                    _lastDoubleClickTimestamp = Stopwatch.GetTimestamp();
                }

                return false;
            }

            _suppressNextLeftMouseUp = true;
            _lastDoubleClickTimestamp = Stopwatch.GetTimestamp();
            if (doubleAction == leftAction)
            {
                return false;
            }

            try
            {
                return await _application.Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (Volatile.Read(ref _shutdownStarted) != 0
                            || Volatile.Read(ref _disposeStarted) != 0
                            || _updateActionsSuspended
                            || _contextMenu?.IsOpen == true)
                        {
                            return Task.FromResult(false);
                        }

                        _runtimeActions?.DismissUnpinnedQuickFlyout(leftAction);
                        return ExecuteClickActionSafeAsync(doubleAction, "tray-double-click");
                    },
                    DispatcherPriority.Input,
                    CancellationToken.None).Task.Unwrap();
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }
            catch (OperationCanceledException) when (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }
        }

        private void OnTrayKeyboardKeySelect(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _ = HandleTrayKeyboardSelectCoreAsync();
        }

        internal Task<bool> HandleTrayKeyboardSelectCoreAsync()
        {
            CancelPendingLeftClick();
            if (Volatile.Read(ref _shutdownStarted) != 0 || _updateActionsSuspended)
            {
                return Task.FromResult(false);
            }

            return ShowFromTraySafeAsync("tray-keyboard-select-show-failed");
        }

        private async Task<bool> ShowFromTraySafeAsync(string failureOperation)
        {
            try
            {
                if (_updateActionsSuspended) return false;
                return await ShowFromTrayAsync(new AppTrayMenuBuilder.TrayMenuEntry(
                    AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow,
                    "Show AudioPilot"));
            }
            catch (Exception ex)
            {
                _logger.Error("AppTrayIconService", () => $"{failureOperation} | error={ex.GetType().Name}", nameof(ShowFromTraySafeAsync), ex);
                return false;
            }
        }

        /// <summary>Waits for native popup teardown and the input callback to finish before restoring application focus.</summary>
        private async Task<bool> ShowFromTrayAsync(AppTrayMenuBuilder.TrayMenuEntry entry)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || _updateActionsSuspended
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }

            Task menuClosed = _contextMenuClosed?.Task ?? Task.CompletedTask;
            _contextMenu?.IsOpen = false;
            await menuClosed;

            if (Volatile.Read(ref _shutdownStarted) != 0
                || Volatile.Read(ref _disposeStarted) != 0
                || _updateActionsSuspended)
            {
                return false;
            }

            try
            {
                return await _application.Dispatcher.InvokeAsync(
                    () => ExecuteEntryAsync(entry),
                    DispatcherPriority.Input,
                    CancellationToken.None).Task.Unwrap();
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }
            catch (OperationCanceledException) when (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }
        }

        internal async Task<bool> ExecuteEntryAsync(AppTrayMenuBuilder.TrayMenuEntry entry)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0 || _updateActionsSuspended)
            {
                return false;
            }

            IAppTrayRuntimeActions runtime = _runtimeActions ?? throw new InvalidOperationException("The tray runtime is not attached.");
            IAppMainWindowManager windowManager = _windowManager ?? throw new InvalidOperationException("The window manager is unavailable.");

            if ((entry.Kind is AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic15 or AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic30
                or AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic60 or AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic
                or AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom) && !runtime.HasAutomaticRoutines) return false;

            switch (entry.Kind)
            {
                case AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic15:
                    runtime.PauseAutomaticRoutines(TimeSpan.FromMinutes(15));
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic60:
                    runtime.PauseAutomaticRoutines(TimeSpan.FromHours(1));
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic30:
                    runtime.PauseAutomaticRoutines(TimeSpan.FromMinutes(30));
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomatic:
                    runtime.PauseAutomaticRoutines(null);
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.PauseAutomaticCustom:
                    TimeSpan? duration = _requestPauseDuration();
                    if (duration is not { } selected || selected <= TimeSpan.Zero || selected > TimeSpan.FromDays(1)
                        || Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0 || !runtime.HasAutomaticRoutines) return false;
                    runtime.PauseAutomaticRoutines(selected);
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.ResumeAutomatic:
                    runtime.ResumeAutomaticRoutines();
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow:
                    return await runtime.RequestShowAsync();
                case AppTrayMenuBuilder.TrayMenuEntryKind.HideWindow:
                    runtime.RequestHide();
                    return !windowManager.IsVisible;
                case AppTrayMenuBuilder.TrayMenuEntryKind.NowPlaying:
                    runtime.ShowNowPlaying(false);
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.QuickMixer:
                    runtime.ShowQuickMixer();
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.QuickDevicePicker:
                    runtime.ShowQuickDevicePicker();
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.Settings:
                    runtime.SelectSettings();
                    return await runtime.RequestShowAsync(MainWindowOpenTarget.Settings);
                case AppTrayMenuBuilder.TrayMenuEntryKind.ResetWindowLayout:
                    var layout = await windowManager.ChangeLayoutAsync(new(Reset: true));
                    if (Volatile.Read(ref _shutdownStarted) != 0) return false;
                    bool shown = await runtime.RequestShowAsync();
                    if (!layout.Persisted && Volatile.Read(ref _shutdownStarted) == 0)
                        await _dialogs.ShowWarningAsync("Window size and position changed, but could not be saved. Try again.", "Window layout");
                    return shown;
                case AppTrayMenuBuilder.TrayMenuEntryKind.WindowsSoundSettings:
                    return await OpenWindowsSettingsAsync(WindowsAudioSettingsPage.Sound);
                case AppTrayMenuBuilder.TrayMenuEntryKind.WindowsVolumeMixer:
                    return await OpenWindowsSettingsAsync(WindowsAudioSettingsPage.VolumeMixer);
                case AppTrayMenuBuilder.TrayMenuEntryKind.StopSpeech:
                    Speech.SpeechAnalysis.StopAll();
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.MicrophonePrivacy:
                    return await OpenWindowsSettingsAsync(WindowsAudioSettingsPage.MicrophonePrivacy);
                case AppTrayMenuBuilder.TrayMenuEntryKind.WindowsBluetoothSettings:
                    return await OpenWindowsSettingsAsync(WindowsAudioSettingsPage.Bluetooth);
                case AppTrayMenuBuilder.TrayMenuEntryKind.SwitchOutput:
                    return await ExecuteSwitchAsync(output: true);
                case AppTrayMenuBuilder.TrayMenuEntryKind.SwitchInput:
                    return await ExecuteSwitchAsync(output: false);
                case AppTrayMenuBuilder.TrayMenuEntryKind.Routine when !string.IsNullOrWhiteSpace(entry.RoutineId):
                    await runtime.RunRoutineAsync(entry.RoutineId);
                    return true;
                case AppTrayMenuBuilder.TrayMenuEntryKind.Exit:
                    Func<Task> shutdown = _requestShutdown ?? throw new InvalidOperationException("The shutdown action is unavailable.");
                    await shutdown();
                    return true;
                default:
                    return false;
            }
        }

        private TimeSpan? RequestPauseDuration()
        {
            if (_pauseDurationWindow != null)
            {
                WindowFirstPresentationHelper.Activate(_pauseDurationWindow);
                return null;
            }
            Window? previousMainWindow = Application.Current?.MainWindow;
            var dialog = new PauseDurationWindow();
            if (Application.Current is { } application && ReferenceEquals(application.MainWindow, dialog))
                application.MainWindow = previousMainWindow;
            _pauseDurationWindow = dialog;
            try
            {
                return Helpers.DialogWindowHelper.ShowAppOwnedDialog(dialog) == true ? dialog.SelectedDuration : null;
            }
            finally { _pauseDurationWindow = null; }
        }

        private async Task<bool> OpenWindowsSettingsAsync(WindowsAudioSettingsPage page)
        {
            if (_openingWindowsSettings || !CanOpenWindowsSettings()) return false;
            _openingWindowsSettings = true;
            try
            {
                if (await WindowsAudioSettings.OpenAsync(page, CanOpenWindowsSettings)) return true;
                if (CanOpenWindowsSettings())
                    await _dialogs.ShowErrorAsync(page == WindowsAudioSettingsPage.Bluetooth
                        ? "Windows Bluetooth settings could not be opened." : "Windows audio settings could not be opened.");
                return false;
            }
            finally { _openingWindowsSettings = false; }
        }

        private bool CanOpenWindowsSettings() => !_updateActionsSuspended
            && Volatile.Read(ref _shutdownStarted) == 0 && Volatile.Read(ref _disposeStarted) == 0
            && !AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher);

        private async Task<bool> ExecuteSwitchAsync(bool output)
        {
            try
            {
                if (output)
                {
                    await _runtimeActions!.SwitchOutputAsync();
                }
                else
                {
                    await _runtimeActions!.SwitchInputAsync();
                }

                return true;
            }
            catch (Exception ex)
            {
                string operation = output ? "tray-output-switch" : "tray-input-switch";
                _logger.Error("AppTrayIconService", () => $"{operation}-failed | error={ex.GetType().Name}", nameof(ExecuteSwitchAsync), ex);
                await _dialogs.ShowErrorAsync(output ? "Error switching output devices." : "Error switching input devices.");
                return false;
            }
        }

        private void ObserveUiAction(Func<Task<bool>> action, string operation)
        {
            if (!_updateActionsSuspended) _ = ObserveUiActionAsync(action, operation);
        }

        private async Task ObserveUiActionAsync(Func<Task<bool>> action, string operation)
        {
            try
            {
                if (_updateActionsSuspended) return;
                _ = await action();
            }
            catch (Exception ex)
            {
                _logger.Error("AppTrayIconService", () => $"{operation} | error={ex.GetType().Name}", nameof(ObserveUiActionAsync), ex);
            }
        }

        private static string? GetCurrentDefaultPlaybackDeviceName()
        {
            return DeviceCacheHelper.IsInitialized
                ? AppTrayMenuBuilder.ResolveDefaultDeviceName(() => DeviceCacheHelper.Instance.GetPlaybackDeviceNameWithoutRefresh())
                : null;
        }

        private static string? GetCurrentDefaultRecordingDeviceName()
        {
            return DeviceCacheHelper.IsInitialized
                ? AppTrayMenuBuilder.ResolveDefaultDeviceName(() => DeviceCacheHelper.Instance.GetRecordingDeviceNameWithoutRefresh())
                : null;
        }

        public void Hide()
        {
            _balloons.Clear();
            StopIconRefreshRetry();
            _taskbarIcon?.Visibility = Visibility.Collapsed;
        }

        private readonly TrayBalloonQueue _balloons;

        [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        private static partial int GetMessageDuration(uint action, uint parameter, out uint seconds, uint flags);

        private static TimeSpan GetBalloonFallbackDelay()
        {
            const uint spiGetMessageDuration = 0x2016;
            // Respect extended accessibility timeouts, even if the shell loses a callback.
            return GetMessageDuration(spiGetMessageDuration, 0, out uint seconds, 0) != 0
                ? TimeSpan.FromSeconds(Math.Clamp(seconds, 55u, 3600u) + 5)
                : TimeSpan.FromMinutes(1);
        }

        public async Task<bool> ShowBalloonAsync(string title, string message, bool warning = false, Func<bool>? canShow = null, MainWindowOpenTarget clickTarget = MainWindowOpenTarget.Default)
        {
            if (Volatile.Read(ref _shutdownStarted) != 0 || Volatile.Read(ref _disposeStarted) != 0
                || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }

            try
            {
                if (!_application.Dispatcher.CheckAccess())
                {
                    return await _application.Dispatcher.InvokeAsync(() => ShowBalloonAsync(title, message, warning, canShow, clickTarget)).Task.Unwrap();
                }

                return await _balloons.ShowAsync(clickTarget, () =>
                {
                    if (canShow?.Invoke() == false || !EnsureVisible()) return false;
                    // NIIF_USER without a separate balloon handle reuses the registered tray icon.
                    const NotificationIcon trayIcon = (NotificationIcon)0x04;
                    _taskbarIcon!.ShowNotification(
                        title, message, warning ? NotificationIcon.Warning : trayIcon, largeIcon: !warning, sound: _dialogs.SoundsEnabled);
                    return true;
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Warning("AppTrayIconService", "tray-notification-failed", nameof(ShowBalloonAsync), ex);
            }
            return false;
        }

        internal async Task<bool> VerifyBalloonShownInSandboxAsync(Func<Task<bool>> show, CancellationToken token)
        {
            if (Environment.UserName != "WDAGUtilityAccount") throw new InvalidOperationException("Sandbox notification verification requires Windows Sandbox.");
            _application.Dispatcher.VerifyAccess();
            if (!EnsureVisible()) return false;

            var icon = _taskbarIcon!;
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnShown(object sender, RoutedEventArgs args) => shown.TrySetResult();

            icon.TrayBalloonTipShown += OnShown;
            try
            {
                if (!await show()) return false;
                await shown.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                return true;
            }
            catch (TimeoutException) { return false; }
            finally { icon.TrayBalloonTipShown -= OnShown; }
        }

        private void OnTrayBalloonTipClosed(object sender, RoutedEventArgs e) => _balloons.Finish();

        private void OnTrayBalloonTipClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            MainWindowOpenTarget target = _balloons.Finish();
            if (Volatile.Read(ref _shutdownStarted) == 0 && Volatile.Read(ref _disposeStarted) == 0
                && _runtimeActions != null)
            {
                if (target != MainWindowOpenTarget.Default)
                {
                    ObserveUiAction(
                        async () =>
                        {
                            if (target is MainWindowOpenTarget.Settings or MainWindowOpenTarget.SettingsUpdates)
                            {
                                _runtimeActions.SelectSettings();
                            }

                            return await _runtimeActions.RequestShowAsync(target);
                        },
                        "tray-notification-open-failed");
                    return;
                }

                // Native balloon callbacks do not identify individual notifications.
                ObserveUiAction(
                    () => ShowFromTrayAsync(new AppTrayMenuBuilder.TrayMenuEntry(
                        AppTrayMenuBuilder.TrayMenuEntryKind.ShowWindow,
                        "Show AudioPilot")),
                    "tray-notification-open-failed");
            }
        }

        public void BeginShutdown()
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            {
                return;
            }

            Volatile.Read(ref _contextMenuClosed)?.TrySetResult();
            Interlocked.Exchange(ref _pendingLeftClickCompletion, null)?.TrySetResult(false);

            if (_application.Dispatcher.CheckAccess())
            {
                HideForShutdownOnDispatcher();
                return;
            }

            if (_application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
            {
                return;
            }

            try
            {
                _ = _application.Dispatcher.InvokeAsync(
                    HideForShutdownOnDispatcher,
                    System.Windows.Threading.DispatcherPriority.Send);
            }
            catch (InvalidOperationException) when (
                _application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
            {
            }
        }

        private void HideForShutdownOnDispatcher()
        {
            _balloons.Clear();
            CancelPendingLeftClick();
            StopIconRefreshRetry();
            _pauseDurationWindow?.Close();
            _contextMenu?.IsOpen = false;
            try
            {
                _taskbarIcon?.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                _logger.Debug("AppTrayIconService", () => $"tray-shutdown-hide-failed | error={ex.GetType().Name}");
            }
        }

        public void Dispose()
        {
            Speech.SpeechAnalysis.StatusChanged -= RefreshIconDescription;
            LocalizationService.Default.PropertyChanged -= OnLanguageChanged;
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            {
                return;
            }

            BeginShutdown();
            if (!_application.Dispatcher.CheckAccess()
                && !_application.Dispatcher.HasShutdownStarted
                && !_application.Dispatcher.HasShutdownFinished)
            {
                try
                {
                    _application.Dispatcher.Invoke(DisposeCreatedIcon);
                }
                catch (InvalidOperationException) when (
                    _application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
                {
                }
                catch (OperationCanceledException) when (
                    _application.Dispatcher.HasShutdownStarted || _application.Dispatcher.HasShutdownFinished)
                {
                }
                return;
            }

            DisposeCreatedIcon();
        }

        private void DisposeCreatedIcon()
        {
            CancelPendingLeftClick();
            StopIconRefreshRetry();
            TaskbarIcon? taskbarIcon = Interlocked.Exchange(ref _taskbarIcon, null);
            taskbarIcon?.TrayBalloonTipClicked -= OnTrayBalloonTipClicked;
            taskbarIcon?.TrayBalloonTipClosed -= OnTrayBalloonTipClosed;
            if (_contextMenu != null)
            {
                _contextMenu.Opened -= OnContextMenuOpened;
                _contextMenu.Closed -= OnContextMenuClosed;
                _contextMenu.PreviewKeyDown -= OnContextMenuPreviewKeyDown;
                _contextMenu.PreviewMouseDown -= OnContextMenuPreviewMouseDown;
            }
            Interlocked.Exchange(ref _contextMenuClosed, null)?.TrySetResult();
            _contextMenu = null;
            if (taskbarIcon == null)
            {
                return;
            }

            try
            {
                taskbarIcon.TrayContextMenuOpen -= OnTrayContextMenuOpen;
                taskbarIcon.TrayMouseDoubleClick -= OnTrayMouseDoubleClick;
                taskbarIcon.TrayKeyboardKeySelect -= OnTrayKeyboardKeySelect;
                taskbarIcon.TrayIcon.MessageWindow.KeyboardEventReceived -= OnTrayKeyboardEvent;
                taskbarIcon.TrayIcon.MessageWindow.MouseEventReceived -= OnTrayMouseEvent;
                taskbarIcon.TrayIcon.MessageWindow.DpiChanged -= OnTrayIconMetricsChanged;
                taskbarIcon.TrayIcon.MessageWindow.TaskbarCreated -= OnTrayIconMetricsChanged;
                if (_hasTraySender) AppShellIntegration.SetTraySender(taskbarIcon.TrayIcon.WindowHandle, clear: true);
                var icon = taskbarIcon.Icon;
                try { taskbarIcon.Dispose(); }
                finally { icon?.Dispose(); }
                _logger.Info("AppTrayIconService", "tray-runtime-disposed");
            }
            catch (Exception ex)
            {
                _logger.Warning("AppTrayIconService", "tray-disposal-failed", nameof(DisposeCreatedIcon), ex);
            }
        }
    }
}
