using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Testing;
using AudioPilot.ViewModels;
using Microsoft.Win32;

namespace AudioPilot
{
    internal sealed class AppRuntimeStartupAbortedException(
        AppRuntimeStartupInitializationOutcome outcome)
        : Exception($"Application runtime startup ended with outcome '{outcome}'.")
    {
        internal AppRuntimeStartupInitializationOutcome Outcome { get; } = outcome;
    }

    internal enum AppShutdownStepOutcome
    {
        Completed = 0,
        Faulted = 1,
        TimedOut = 2,
    }

    internal readonly record struct AppShutdownStepResult(
        AppShutdownStepOutcome Outcome,
        Exception? Exception = null);

    // Only these owners can still use the view model. Microphone restoration
    // independently gates disposal of platform resources.
    internal readonly record struct AppViewModelCleanupPrerequisites(
        bool WindowsClosed, bool WindowManagerDisposed, bool WatchDrained, bool HotplugDrained,
        bool StartupDrained, bool ResumeDrained, bool AutoSaveDrained)
    {
        internal string? BlockingStep => !WindowsClosed ? "close-windows"
            : !WindowManagerDisposed ? "dispose-window-manager"
            : !WatchDrained ? "drain-watch"
            : !HotplugDrained ? "drain-hotplug"
            : !StartupDrained ? "drain-startup"
            : !ResumeDrained ? "drain-resume"
            : !AutoSaveDrained ? "flush-final-autosave"
            : null;
    }

    /// <summary>
    /// Application-scoped composition and lifetime root. Runtime services remain available without a main WPF
    /// window; the visual tree is materialized only by <see cref="AppMainWindowManager"/>.
    /// </summary>
    internal sealed partial class AppRuntimeHost : IAsyncDisposable
    {
        private readonly Application _application;
        private readonly SingleInstanceHelper _singleInstance;
        private readonly IAppDialogService _dialogs;
        private readonly Logger _logger;
        private readonly AppRuntimeServiceBundle _runtimeServices;
        private readonly AudioDeviceService _audioService;
        private readonly HotkeyService _hotkeyService;
        private readonly AppMainWindowManager _windowManager;
        private readonly AppTrayIconService _trayService;
        private readonly OverlayService _overlayService;
        private readonly AppHotplugRefreshCoordinator _hotplugRefresh;
        private readonly AppRuntimeStartupResumeCoordinator _startupResumeCoordinator;
        private readonly AppRuntimeHotkeyBindings _hotkeyBindings;
        private readonly AppViewModel _appVm;
        private readonly MicrophoneHoldService _microphoneHold;
        private readonly TrayMicrophoneMonitor _trayMicrophone;
        private readonly Lock _shutdownSync = new();
        private Task? _shutdownTask;
        private Task _watchListeners = Task.CompletedTask;
        private FatalErrorCoordinator? _fatalErrors;
        private RuntimeEventSubscriptions? _exceptionHandlers;
        private RuntimeEventSubscriptions? _eventProducers;
        private int _shutdownExitCode;
        private bool _shutdownExitApplication;
        private Task? _sessionEndingPreparationTask;
        private bool _startupShellReady;
        private Task<AppRuntimeStartupInitializationOutcome>? _startupWork;
        private int _shutdownStarted;
        private int _disposeStarted;
        private int _hotplugIgnoredDuringShutdownLogged;

        private AppRuntimeHost(
            Application application,
            SingleInstanceHelper singleInstance,
            IAppDialogService dialogs,
            Logger logger,
            AppRuntimeServiceBundle runtimeServices,
            HotkeyService hotkeyService,
            AppMainWindowManager windowManager,
            AppTrayIconService trayService,
            OverlayService overlayService,
            AppHotplugOverlayCoordinator hotplugOverlayCoordinator,
            AppRuntimeStartupResumeCoordinator startupResumeCoordinator,
            AppViewModel appViewModel)
        {
            _application = application;
            _singleInstance = singleInstance;
            _dialogs = dialogs;
            _logger = logger;
            _runtimeServices = runtimeServices;
            _audioService = _runtimeServices.AudioService;
            _hotkeyService = hotkeyService;
            _windowManager = windowManager;
            _trayService = trayService;
            _overlayService = overlayService;
            _hotplugRefresh = new(application.Dispatcher, logger, IsShutdownRequested,
                appViewModel.RefreshDevicesForHotplugAsync, appViewModel.WaitForMixerRefreshSettlementAsync,
                hotplugOverlayCoordinator.ProcessPostRefresh, appViewModel.ExecuteDeviceChangeTriggeredRoutinesAsync,
                TimeProvider.System, appViewModel.ShutdownToken, () => appViewModel.HasDeviceInventoryFilters);
            _startupResumeCoordinator = startupResumeCoordinator;
            _appVm = appViewModel;
            _microphoneHold = new MicrophoneHoldService(logger, ShowMicrophoneHoldFeedback,
                recoveryStore: MicrophoneHoldRecoveryStore.Default, isDeafened: () => _appVm.Deafen);
            _trayMicrophone = new(application.Dispatcher, logger, trayService.SetMicrophoneIndicator, () => _audioService.HasDeviceNotifications);
            _hotkeyBindings = CreateHotkeyBindings();
            _appVm.IsMicrophoneHoldControlling = () => _microphoneHold.IsControlling;
            _appVm.MicrophoneMuteChangeRequested += OnMicrophonePreferenceChanged;
            _appVm.DeafenChangeRequested += _microphoneHold.OnDeafenChanged;
            _appVm.PushToTalkModeChanged += OnPushToTalkModeChanged;
            _hotkeyService.CaptureRegistrationFailed += OnCaptureRegistrationFailed;
            _hotkeyService.CaptureRegistrationCompleted += OnCaptureRegistrationCompleted;
        }

        private void ShowMicrophoneHoldFeedback(MicrophoneHoldFeedback feedback)
        {
            if (IsShutdownRequested()) return;
            if (feedback.MuteUnverified)
            {
                var localization = _appVm.Localization;
                string title = localization["Tray_MicrophoneControlUnavailable"];
                string message = localization["Tray_MicrophoneMuteUnverified"];
                if (!_overlayService.IsOverlayEnabled())
                {
                    _ = _trayService.ShowBalloonAsync(title, message, warning: true,
                        canShow: () => !IsShutdownRequested() && !_overlayService.IsOverlayEnabled() && _microphoneHold.IsMuteUnverified);
                    return;
                }
                feedback = feedback with { Title = title, Message = message };
            }
            _overlayService.Show(feedback.Muted switch
            {
                true => OverlayActionStateKind.Disabled,
                false => OverlayActionStateKind.Enabled,
                _ => OverlayActionStateKind.Neutral,
            }, feedback.Title, feedback.Message, icon: feedback.Muted switch { true => OverlayIcon.MicrophoneMuted, false => OverlayIcon.Microphone, _ => OverlayIcon.Information });
        }

        internal AppViewModel AppViewModel => _appVm;
        internal IAppMainWindowManager WindowManager => _windowManager;
        internal bool HasActiveExceptionHandlers => Volatile.Read(ref _exceptionHandlers) != null;

        internal static async Task<AppRuntimeHost> CreateAndInitializeAsync(
            Application application,
            SingleInstanceHelper singleInstance,
            IAppDialogService dialogs,
            Logger logger,
            Action<AppRuntimeHost> publishHost,
            CancellationToken cancellationToken,
            bool isLogonLaunch = false)
        {
            ArgumentNullException.ThrowIfNull(application);
            ArgumentNullException.ThrowIfNull(singleInstance);
            ArgumentNullException.ThrowIfNull(dialogs);

            AppRuntimeHost? host = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                host = await ComposeAsync(application, singleInstance, dialogs, logger, isLogonLaunch);
                publishHost(host);
                cancellationToken.ThrowIfCancellationRequested();
                await host.InitializeAsync();
                cancellationToken.ThrowIfCancellationRequested();
                return host;
            }
            catch
            {
                if (host != null)
                {
                    await host.DisposeAsync();
                }

                throw;
            }
        }

        private static async Task<AppRuntimeHost> ComposeAsync(
            Application application,
            SingleInstanceHelper singleInstance,
            IAppDialogService dialogs,
            Logger logger,
            bool isLogonLaunch)
        {
            AppRuntimeServiceBundle? runtimeServices = null;
            HotkeyService? hotkeyService = null;
            AppMainWindowManager? windowManager = null;
            AppTrayIconService? trayService = null;
            OverlayService? overlayService = null;
            MediaOverlayCommandService? mediaOverlayCommands = null;
            AppRuntimeStartupResumeCoordinator? startupResumeCoordinator = null;
            AppViewModel? appViewModel = null;

            try
            {
                runtimeServices = AppRuntimeServiceBundle.CreateDefault();
                AudioDeviceService audioService = runtimeServices.AudioService;
                SettingsService settingsService = runtimeServices.SettingsService;
                hotkeyService = new HotkeyService();
                DeviceCacheHelper deviceCache = runtimeServices.InitializeDeviceCache();

                windowManager = new AppMainWindowManager(application, dialogs, logger,
                    new MainWindowPlacementService(AppDataPaths.GetWindowPlacementPath(), logger));
                trayService = new AppTrayIconService(application, dialogs, logger);
                AppShellService shell = new(windowManager, trayService);
                overlayService = new OverlayService(initiallyEnabled: false);
                mediaOverlayCommands = new MediaOverlayCommandService();
                MainWindowVisibilityCoordinator visibilityCoordinator = new(logger);

                AppViewModel? appViewModelReference = null;
                AppAudioCommandCoordinator audioCommandCoordinator = new(
                    audioService,
                    overlayService,
                    mediaOverlayCommands,
                    logger,
                    () => appViewModelReference?.CurrentSettings,
                    mediaHistoryRecorder: entry => appViewModelReference?.RecordCoordinatorExecutionHistory(entry),
                    endpointVolumeApplied: (mode, endpointId, volumePercent, isMuted) =>
                        appViewModelReference?.ProjectEndpointVolumeStateFromCommand(mode, endpointId, volumePercent, isMuted));
                BluetoothReconnectCoordinator GetBluetoothReconnectCoordinator() => runtimeServices.BluetoothReconnectCoordinator.Value;
                AppSwitchCommandCoordinator switchCoordinator = new(
                    audioService,
                    overlayService,
                    logger,
                    GetBluetoothReconnectCoordinator,
                    (output, suppressMs) => appViewModelReference?.SuppressConnectedHotplugOverlay(output, suppressMs));

                appViewModel = appViewModelReference = new AppViewModel(
                    settings: settingsService,
                    startup: runtimeServices.StartupService,
                    audio: audioService,
                    hotkeys: hotkeyService,
                    audioCommandCoordinator: audioCommandCoordinator,
                    switchCoordinator: switchCoordinator,
                    shell: shell,
                    mixerFactory: () => new MixerViewModel(audioService, application.Dispatcher, AudioMixerMode.Output, logger, deviceCache),
                    inputMixerFactory: () => new MixerViewModel(audioService, application.Dispatcher, AudioMixerMode.Input, logger, deviceCache),
                    deviceCache: deviceCache,
                    overlay: overlayService,
                    dispatcher: application.Dispatcher,
                    routineBluetoothReconnectCoordinatorFactory: GetBluetoothReconnectCoordinator,
                    dialogService: dialogs);

                appViewModel.QuickPanelLayouts = new QuickPanelLayoutStore(
                    System.IO.Path.Combine(AppDataPaths.GetLocalStateRoot(), QuickPanelLayoutStore.FileName), logger);
                hotkeyService.AttachMidiVolumeTargetApplier(new CoreAudioMidiVolumeApplier(
                    audioService,
                    logger,
                    isDeafened: () => appViewModelReference?.Deafen == true,
                    resolveGroup: appViewModel.ResolveMidiGroup,
                    applyMixBalance: appViewModel.ApplyMidiMixBalance,
                    onEndpointVolumeApplied: (mode, endpointId, volumePercent, isMuted) =>
                        appViewModelReference?.ProjectEndpointVolumeStateFromCommand(mode, endpointId, volumePercent, isMuted)), appViewModel.ReadMidiIndicator);
                AppStartupCoordinator startupCoordinator = new(
                    appViewModel,
                    hotkeyService,
                    dialogs,
                    onStartHiddenToTray: visibilityCoordinator.MarkPendingAutoScrollOnNextShow,
                    updateGate: Services.Updates.AppUpdateLifecycleSession.Current,
                    isLogonLaunch: isLogonLaunch);
                AppHotplugOverlayCoordinator hotplugOverlayCoordinator = new(
                    settingsService,
                    appViewModel,
                    overlayService);
                AppRuntimeHost? hostReference = null;
                startupResumeCoordinator = new AppRuntimeStartupResumeCoordinator(
                    logger,
                    audioService,
                    settingsService,
                    startupCoordinator,
                    appViewModel,
                    hotplugOverlayCoordinator,
                    message => Services.Updates.AppUpdateLifecycleSession.Current != null ? Task.CompletedTask
                        : dialogs.ShowErrorAsync(message, DialogText.Captions.StartupError, cancellationToken: appViewModel.ShutdownToken),
                    () => hostReference!.PublishStartupShellAsync(),
                    appViewModel.ShutdownToken);

                AppRuntimeHost host = hostReference = new AppRuntimeHost(
                    application,
                    singleInstance,
                    dialogs,
                    logger,
                    runtimeServices,
                    hotkeyService,
                    windowManager,
                    trayService,
                    overlayService,
                    hotplugOverlayCoordinator,
                    startupResumeCoordinator,
                    appViewModel);
                windowManager.SetWindowFactory(() => new MainWindow(
                    new MainWindowDependencies(
                        appViewModel,
                        visibilityCoordinator,
                        () => host.RequestShutdownAsync("main-window-close")))
                { IsEnabled = !host.IsUpdateAdmissionBlocked });
                trayService.AttachRuntime(
                    new AppViewModelTrayRuntimeActions(
                        appViewModel,
                        toggleMuteOutputAsync: host.ToggleMuteOutputFromTrayAsync,
                        toggleMuteInputAsync: host.ToggleMuteInputFromTrayAsync,
                        toggleDeafenAsync: host.ToggleDeafenFromTrayAsync),
                    windowManager,
                    () => host.RequestShutdownAsync("tray-exit"));
                return host;
            }
            catch
            {
                startupResumeCoordinator?.Dispose();
                if (appViewModel != null)
                {
                    await TryCleanupFailedCompositionStepAsync(appViewModel.CleanupAsync, logger, "cleanup-viewmodel");
                }

                if (hotkeyService != null)
                {
                    TryCleanupFailedCompositionStep(hotkeyService.Dispose, logger, "dispose-hotkeys");
                }
                if (windowManager != null)
                {
                    await TryCleanupFailedCompositionStepAsync(() => windowManager.DisposeAsync().AsTask(), logger, "dispose-window-manager");
                }

                if (trayService != null)
                {
                    TryCleanupFailedCompositionStep(trayService.Dispose, logger, "dispose-tray");
                }
                if (runtimeServices != null)
                {
                    await TryCleanupFailedCompositionStepAsync(() => runtimeServices.DisposeAsync().AsTask(), logger, "dispose-runtime-services");
                }

                if (overlayService != null)
                {
                    TryCleanupFailedCompositionStep(overlayService.Dispose, logger, "dispose-overlay");
                }

                throw;
            }
        }

        private static async Task TryCleanupFailedCompositionStepAsync(
            Func<Task> cleanup,
            Logger logger,
            string step)
        {
            try
            {
                await cleanup();
            }
            catch (Exception ex)
            {
                logger.Warning("AppRuntimeHost", () => $"runtime-composition-cleanup-failed | step={step} error={ex.GetType().Name}", nameof(ComposeAsync), ex);
            }
        }

        private static void TryCleanupFailedCompositionStep(Action? cleanup, Logger logger, string step)
        {
            if (cleanup == null)
            {
                return;
            }

            try
            {
                cleanup();
            }
            catch (Exception ex)
            {
                logger.Warning("AppRuntimeHost", () => $"runtime-composition-cleanup-failed | step={step} error={ex.GetType().Name}", nameof(ComposeAsync), ex);
            }
        }

        /// <summary>
        /// Initializes hotkeys and themed tray resources before publishing the tray icon.
        /// Theme resources are reapplied after settings load because a tray-only launch has no main window to initialize them.
        /// </summary>
        private async Task InitializeAsync()
        {
            long started = Stopwatch.GetTimestamp();
            _hotkeyService.InitializeInfrastructure();
            _hotkeyBindings.Wire();
            RegisterEventHandlers();
            await MicrophoneHoldRecoveryStore.Default.RecoverPendingAsync(_logger, _appVm.ShutdownToken);

            WindowThemeResolver.SetApplicationThemeProvider(() => _appVm.Theme);

            _startupWork = _startupResumeCoordinator.InitializeAsync(nameof(InitializeAsync));
            AppRuntimeStartupInitializationOutcome startupOutcome = await _startupWork;
            _appVm.ShutdownToken.ThrowIfCancellationRequested();
            EnsureStartupSucceeded(startupOutcome);
            _watchListeners = new WatchPublisher(_audioService, _logger, _appVm).RunAsync();
            if (Services.Updates.AppUpdateLifecycleSession.Current?.Restart == true)
                OnPushToTalkModeChanged(_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled ?? false);
            _trayService.SetUpdateActionsSuspended(false);
            _appVm.NotifyRuntimeShutdownStateChanged();
            if (_windowManager.CurrentWindow is { } initializedWindow) initializedWindow.IsEnabled = true;
            if (MicrophoneHoldRecoveryStore.Default.NeedsAttention)
                ShowMicrophoneWarning("Tray_MicrophoneRecovery");
            _appVm.Updates.Start();
            _logger.Info(
                "AppRuntimeHost",
                () => $"runtime-host-ready | trayReady={_trayService.IsReady} mainWindowCreated={_windowManager.IsCreated} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
        }

        private int _cyclingPlayer;

        private async Task CycleMediaPlayerAsync()
        {
            if (Interlocked.Exchange(ref _cyclingPlayer, 1) != 0) return;
            try
            {
                if (await BrowserMedia.CycleAsync(_appVm.CurrentSettings?.Hotkeys.Media.PreferredPlayer, _appVm.ShutdownToken))
                    _appVm.ShowCurrentTrackFromCli();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _logger.Debug("Media", $"cycle-failed | error={ex.GetType().Name}"); }
            finally { Volatile.Write(ref _cyclingPlayer, 0); }
        }

        internal void QueueMediaWarmup()
        {
            Services.Browser.BrowserHub.Start();
            _ = Services.Obs.ObsIntegration.InitializeAsync();
            if (!HasConfiguredMediaHotkeys(_appVm.CurrentSettings))
            {
                return;
            }

            CancellationToken shutdown = _appVm.ShutdownToken;
            _ = Task.Run(() => MediaKeyHelper.PrewarmSystemMediaCommandsAsync(shutdown), shutdown);
        }

        internal static bool HasConfiguredMediaHotkeys(Settings? settings)
        {
            if (settings?.Hotkeys?.Media == null)
            {
                return false;
            }

            foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
            {
                if (descriptor.Category == HotkeyCategory.Media
                    && descriptor.Id != AppConstants.Hotkeys.MediaCycleSeekStepId // Only changes a local duration.
                    && !string.IsNullOrWhiteSpace(descriptor.GetRawValue(settings)))
                {
                    return true;
                }
            }

            return false;
        }

        private async Task PublishStartupShellAsync()
        {
            CancellationToken token = _appVm.ShutdownToken;
            token.ThrowIfCancellationRequested();
            WindowThemeResolver.ApplyApplicationTheme(_appVm.Theme);
            _trayMicrophone.SetEnabled(_appVm.CurrentSettings?.App.ShowTrayInputStatus == true);
            bool trayReady = await AppTrayStartupCoordinator.EnsureVisibleAsync(
                () => _trayService.EnsureVisible(logFailure: false), _logger, token);
            _trayService.SetUpdateActionsSuspended(_appVm.IsUpdateAdmissionBlocked);
            await AppTrayStartupCoordinator.EnsureWindowFallbackAsync(trayReady, _windowManager, _logger, token);
            token.ThrowIfCancellationRequested();

            _startupShellReady = true;
            if (Services.Updates.AppUpdateLifecycleSession.Current?.StartupBlocked == true && _runtimeServices.SettingsService.LastLoadUserWarning != null)
                throw new InvalidOperationException("A restart candidate requires settings recovery; validation cannot be committed.");
            if (Services.Updates.AppUpdateLifecycleSession.Current?.StartupBlocked == true && _appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled == true)
                throw new InvalidOperationException("A restart candidate cannot acquire push-to-talk ownership before commit.");
            _appVm.ReportHotkeyAvailability();
            OnPushToTalkModeChanged(_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled ?? false);
            if (trayReady) _trayService.SchedulePresentationPrewarm();
            if (_windowManager.IsCreated) ScheduleOverlayPrewarm();
        }

        private void ScheduleOverlayPrewarm()
        {
            if (_appVm.IsRuntimeShutdownRequested || _appVm.ShutdownToken.IsCancellationRequested || AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return;
            }

            try
            {
                _ = _application.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    if (!_appVm.IsRuntimeShutdownRequested && !_appVm.ShutdownToken.IsCancellationRequested)
                    {
                        _overlayService.PrepareForFirstUse();
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.Debug("AppRuntimeHost", () => $"overlay-prewarm-schedule-failed | error={ex.GetType().Name}", nameof(ScheduleOverlayPrewarm));
            }
        }

        internal static void EnsureStartupSucceeded(AppRuntimeStartupInitializationOutcome startupOutcome)
        {
            if (startupOutcome != AppRuntimeStartupInitializationOutcome.Succeeded)
            {
                throw new AppRuntimeStartupAbortedException(startupOutcome);
            }
        }

        private AppRuntimeHotkeyBindings CreateHotkeyBindings()
        {
            return new AppRuntimeHotkeyBindings(
                _hotkeyService,
                onToggleAppVisibility: () => DispatchWindowHotkeyActionAsync(
                    ToggleMainWindowFromHotkeyAsync,
                    "Toggle window visibility hotkey action error"),
                onShowAudioStatus: () => RunBackgroundHotkeyAction(_appVm.ShowAudioStatusFromHotkey, "Show audio status hotkey action error"),
                onMediaNowPlaying: () => DispatchWindowFlyout(_appVm.ToggleNowPlaying),
                onMediaCyclePlayer: () => _ = CycleMediaPlayerAsync(),
                onMediaCycleSeekStep: _appVm.CycleSeekStepFromHotkey,
                onMediaShowCurrentTrack: () => RunBackgroundHotkeyAction(_appVm.ShowCurrentTrackFromCli, "Show current track hotkey action error"),
                onMediaPlayPause: () => RunBackgroundHotkeyAction(_appVm.MediaPlayPauseFromHotkey, "Play/pause hotkey action error"),
                onMediaNextTrack: () => RunBackgroundHotkeyAction(_appVm.MediaNextTrackFromHotkey, "Next track hotkey action error"),
                onMediaPreviousTrack: () => RunBackgroundHotkeyAction(_appVm.MediaPreviousTrackFromHotkey, "Previous track hotkey action error"),
                onMediaSeekForward: () => RunBackgroundHotkeyAction(_appVm.MediaSeekForwardFromHotkey, "Seek forward hotkey action error"),
                onMediaSeekBackward: () => RunBackgroundHotkeyAction(_appVm.MediaSeekBackwardFromHotkey, "Seek backward hotkey action error"),
                onMuteInput: () => ToggleFlagWithOverlay(
                    () => _appVm.MuteInput = !_appVm.MuteInput,
                    () => _appVm.Deafen || _appVm.MuteInput,
                    "Input muted",
                    "Input unmuted",
                    OverlayIcon.MicrophoneMuted,
                    OverlayIcon.Microphone,
                    checkBlocked: () =>
                    {
                        if (_appVm.Deafen)
                        {
                            _overlayService.Show(OverlayActionStateKind.Disabled, "Deafened", "Undeafen to toggle microphone mute.", icon: OverlayIcon.SpeakerMuted);
                            return true;
                        }
                        if (_microphoneHold.IsPushToTalkEnabled)
                        {
                            _overlayService.Show(OverlayActionStateKind.Neutral, "Push-to-talk active", "Disable push-to-talk to toggle microphone mute.", icon: OverlayIcon.MicrophoneMuted);
                            return true;
                        }
                        return false;
                    }),
                onMuteOutput: () => ToggleFlagWithOverlay(
                    () => _appVm.MuteOutput = !_appVm.MuteOutput,
                    () => _appVm.Deafen || _appVm.MuteOutput,
                    "Output muted",
                    "Output unmuted",
                    OverlayIcon.SpeakerMuted,
                    OverlayIcon.Speaker,
                    checkBlocked: () =>
                    {
                        if (_appVm.Deafen)
                        {
                            _overlayService.Show(OverlayActionStateKind.Disabled, "Deafened", "Undeafen to toggle sound mute.", icon: OverlayIcon.SpeakerMuted);
                            return true;
                        }
                        return false;
                    }),
                onDeafen: () => ToggleFlagWithOverlay(
                    () => _appVm.Deafen = !_appVm.Deafen,
                    () => _appVm.Deafen,
                    "Deafened",
                    "Undeafened",
                    OverlayIcon.SpeakerMuted,
                    OverlayIcon.Speaker),
                onListenToInput: () => RunBackgroundHotkeyAction(() => _ = _appVm.ToggleListenToInputFromCli(), "Listen hotkey action error"),
                onOutputVolumeUp: () => RunBackgroundHotkeyAction(() => _appVm.StepEndpointVolumeFromHotkey(playback: true, increase: true), "Output volume up hotkey action error"),
                onOutputVolumeDown: () => RunBackgroundHotkeyAction(() => _appVm.StepEndpointVolumeFromHotkey(playback: true, increase: false), "Output volume down hotkey action error"),
                onInputVolumeUp: () => RunBackgroundHotkeyAction(() => _appVm.StepEndpointVolumeFromHotkey(playback: false, increase: true), "Input volume up hotkey action error"),
                onInputVolumeDown: () => RunBackgroundHotkeyAction(() => _appVm.StepEndpointVolumeFromHotkey(playback: false, increase: false), "Input volume down hotkey action error"),
                onInputSwitch: () => RunCycleHotkey(output: false, reverse: false),
                onOutputSwitch: () => RunCycleHotkey(output: true, reverse: false),
                onInputReverseSwitch: () => RunCycleHotkey(output: false, reverse: true),
                onOutputReverseSwitch: () => RunCycleHotkey(output: true, reverse: true),
                onForegroundVolumeUp: () => { if (!IsUserWorkBlocked()) _appVm.ChangeForegroundAudioFromHotkey(1); },
                onForegroundVolumeDown: () => { if (!IsUserWorkBlocked()) _appVm.ChangeForegroundAudioFromHotkey(-1); },
                onForegroundMute: () => { if (!IsUserWorkBlocked()) _appVm.ChangeForegroundAudioFromHotkey(0); },
                onMicrophoneHold: (muted, held) =>
                {
                    if (!IsUserWorkBlocked() && (muted || !_appVm.Deafen))
                        _microphoneHold.Begin(muted, () => held() && !IsUserWorkBlocked() && (muted || !_appVm.Deafen));
                },
                onMicrophoneHoldReleased: () => _microphoneHold.NotifyInputReleased(),
                onMicrophoneHoldCancelled: () => _microphoneHold.Cancel(),
                onQuickDevicePicker: () => DispatchWindowFlyout(_appVm.ToggleQuickDevicePicker),
                onVolumeMixer: () => DispatchWindowFlyout(_appVm.ToggleQuickMixer));
        }

        private void OnMicrophonePreferenceChanged(bool muted)
        {
            _microphoneHold.Cancel(abandonRestoration: true, mutePreference: muted);
        }

        private void OnCaptureRegistrationCompleted()
        {
            _appVm.ReportHotkeyAvailability();
            if (_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled == true &&
                _hotkeyService.GetLastRegistrationOutcome(AppConstants.Hotkeys.PushToTalkHotkeyId).Kind
                    is HotkeyRegistrationOutcomeKind.Registered or HotkeyRegistrationOutcomeKind.Fallback)
                OnPushToTalkModeChanged(true);
        }

        private void OnCaptureRegistrationFailed()
        {
            DispatchUiHotkeyAction(() =>
            {
                if (_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled == true &&
                    _hotkeyService.GetLastRegistrationOutcome(AppConstants.Hotkeys.PushToTalkHotkeyId).Kind
                        is not (HotkeyRegistrationOutcomeKind.Registered or HotkeyRegistrationOutcomeKind.Fallback))
                {
                    OnPushToTalkModeChanged(true);
                    return;
                }
                _overlayService.Show(OverlayDeviceKind.Error, "Shortcut unavailable", "Another app may be using it. Check your hotkey settings.");
            }, guardCapture: false);
        }

        private void ShowMicrophoneWarning(string key)
        {
            string title = _appVm.Localization["Tray_MicrophoneControlUnavailable"];
            string message = _appVm.Localization[key];
            if (_overlayService.IsOverlayEnabled()) _overlayService.Show(OverlayDeviceKind.Error, title, message);
            else _ = _trayService.ShowBalloonAsync(title, message, warning: true, canShow: () => !IsShutdownRequested());
        }

        private void OnPushToTalkModeChanged(bool enabled)
        {
            if (!_startupShellReady || IsUserWorkBlocked()) return;
            bool registered = _hotkeyService.GetLastRegistrationOutcome(AppConstants.Hotkeys.PushToTalkHotkeyId).Kind
                is HotkeyRegistrationOutcomeKind.Registered or HotkeyRegistrationOutcomeKind.Fallback;
            _microphoneHold.SetPushToTalkEnabled(enabled && registered);
            _appVm.PushToTalkOwnsInput = _microphoneHold.IsPushToTalkEnabled;
            _trayService.SetPushToTalkStatus(enabled ? registered : null);
            if (enabled && !registered)
            {
                _logger.Warning("MicrophoneHold", "push-to-talk-unavailable | reason=hotkey-not-registered");
                ShowMicrophoneWarning("Tray_PushToTalkUnavailable");
            }
        }

        private void DispatchUiHotkeyAction(Action action, bool guardCapture = true)
        {
            if (IsUserWorkBlocked())
            {
                return;
            }

            long generation = _hotkeyService.CaptureGeneration;
            nint fallbackForeground = _hotkeyService.WindowShortcutFallbackForeground;
            AppDispatcherHelper.Dispatch(
                _application.Dispatcher,
                _logger,
                () =>
                {
                    if (!IsUserWorkBlocked() && (!guardCapture || _hotkeyService.CanDispatchWindowShortcut(generation, fallbackForeground))) action();
                },
                "Hotkey action error",
                nameof(DispatchUiHotkeyAction));
        }

        private Task<bool> ToggleMainWindowFromHotkeyAsync(Func<bool>? canPresent)
        {
            long generation = _hotkeyService.CaptureGeneration;
            nint foreground = WindowFirstPresentationHelper.GetForegroundWindow();
            nint GetRaiseForeground() => foreground != 0 && !IsUserWorkBlocked() && _hotkeyService.CanDispatchWindowShortcut(generation, foreground)
                ? foreground : 0;
            return _appVm.ToggleWindowVisibilityAsync(new MainWindowHotkeyPresentation(canPresent, GetRaiseForeground));
        }

        private void DispatchWindowFlyout(Action<Func<bool>?> action) => DispatchWindowHotkeyActionAsync(canPresent =>
        {
            action(canPresent);
            return Task.CompletedTask;
        }, "Window hotkey action error");

        private void DispatchUiHotkeyActionAsync(Func<Task> action, string errorMessage) =>
            DispatchWindowHotkeyActionAsync(_ => action(), errorMessage);

        private void DispatchWindowHotkeyActionAsync(Func<Func<bool>?, Task> action, string errorMessage)
        {
            if (IsUserWorkBlocked())
            {
                return;
            }

            long generation = _hotkeyService.CaptureGeneration;
            nint fallbackForeground = _hotkeyService.WindowShortcutFallbackForeground;
            bool CanPresent() => !IsUserWorkBlocked() && _hotkeyService.CanDispatchWindowShortcut(generation, fallbackForeground);
            AppDispatcherHelper.DispatchAsync(
                _application.Dispatcher,
                _logger,
                async () =>
                {
                    if (CanPresent())
                    {
                        await action(fallbackForeground == 0 ? null : CanPresent);
                    }
                },
                errorMessage,
                nameof(DispatchWindowHotkeyActionAsync));
        }

        private void RunBackgroundHotkeyAction(Action action, string errorMessage)
        {
            if (IsUserWorkBlocked())
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.Error("AppRuntimeHost", errorMessage, nameof(RunBackgroundHotkeyAction), ex);
            }
        }

        private async Task<bool> RunTrayMuteOnDispatcherAsync(Func<Task<bool>> action)
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return false;
            }

            try
            {
                return await _application.Dispatcher.InvokeAsync(action, DispatcherPriority.Input, CancellationToken.None).Task.Unwrap();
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

        private Task<bool> ToggleMuteInputFromTrayAsync() =>
            RunTrayMuteOnDispatcherAsync(() => ExecuteToggleMuteWithOverlayAsync(
                () => _appVm.MuteInput = !_appVm.MuteInput,
                () => _appVm.Deafen || _appVm.MuteInput,
                "Input muted",
                "Input unmuted",
                OverlayIcon.MicrophoneMuted,
                OverlayIcon.Microphone,
                checkBlocked: () =>
                {
                    if (_appVm.Deafen)
                    {
                        _overlayService.Show(OverlayActionStateKind.Disabled, "Deafened", "Undeafen to toggle microphone mute.", icon: OverlayIcon.SpeakerMuted);
                        return true;
                    }
                    if (_microphoneHold.IsPushToTalkEnabled)
                    {
                        _overlayService.Show(OverlayActionStateKind.Neutral, "Push-to-talk active", "Disable push-to-talk to toggle microphone mute.", icon: OverlayIcon.MicrophoneMuted);
                        return true;
                    }
                    return false;
                },
                source: "tray"));

        private Task<bool> ToggleMuteOutputFromTrayAsync() =>
            RunTrayMuteOnDispatcherAsync(() => ExecuteToggleMuteWithOverlayAsync(
                () => _appVm.MuteOutput = !_appVm.MuteOutput,
                () => _appVm.Deafen || _appVm.MuteOutput,
                "Output muted",
                "Output unmuted",
                OverlayIcon.SpeakerMuted,
                OverlayIcon.Speaker,
                checkBlocked: () =>
                {
                    if (_appVm.Deafen)
                    {
                        _overlayService.Show(OverlayActionStateKind.Disabled, "Deafened", "Undeafen to toggle sound mute.", icon: OverlayIcon.SpeakerMuted);
                        return true;
                    }
                    return false;
                },
                source: "tray"));

        private Task<bool> ToggleDeafenFromTrayAsync() =>
            RunTrayMuteOnDispatcherAsync(() => ExecuteToggleMuteWithOverlayAsync(
                () => _appVm.Deafen = !_appVm.Deafen,
                () => _appVm.Deafen,
                "Deafened",
                "Undeafened",
                OverlayIcon.SpeakerMuted,
                OverlayIcon.Speaker,
                source: "tray"));

        private async Task<bool> ExecuteToggleMuteWithOverlayAsync(
            Action toggle,
            Func<bool> readState,
            string enabledMessage,
            string disabledMessage,
            OverlayIcon enabledIcon,
            OverlayIcon disabledIcon,
            Func<bool>? checkBlocked = null,
            Func<bool>? canShowResult = null,
            string source = "hotkey")
        {
            if (IsUserWorkBlocked())
            {
                return false;
            }

            if (checkBlocked?.Invoke() == true)
            {
                return false;
            }

            var result = await _appVm.ChangeMuteStateAsync(toggle, source);
            if (IsUserWorkBlocked() || (canShowResult != null && !canShowResult()) || !result.IsCurrent
                || result.Revision != _appVm.MuteIntentRevision)
            {
                return false;
            }

            if (!result.Succeeded)
            {
                _overlayService.Show(result.PartiallySucceeded ? "Mute change partially applied" : "Could not change mute state",
                    "Check the device states and try again.");
                return false;
            }

            bool enabled = readState();
            _overlayService.Show(
                enabled ? OverlayActionStateKind.Disabled : OverlayActionStateKind.Enabled,
                enabled ? enabledMessage : disabledMessage,
                icon: enabled ? enabledIcon : disabledIcon);
            return true;
        }

        private void ToggleFlagWithOverlay(
            Action toggle,
            Func<bool> readState,
            string enabledMessage,
            string disabledMessage,
            OverlayIcon enabledIcon,
            OverlayIcon disabledIcon,
            Func<bool>? checkBlocked = null)
        {
            if (IsUserWorkBlocked())
            {
                return;
            }

            long generation = _hotkeyService.CaptureGeneration;
            DispatchUiHotkeyActionAsync(
                () => ExecuteToggleMuteWithOverlayAsync(
                    toggle,
                    readState,
                    enabledMessage,
                    disabledMessage,
                    enabledIcon,
                    disabledIcon,
                    checkBlocked,
                    () => _hotkeyService.CanDispatch(generation)),
                "Mute hotkey action error");
        }

        private void RunCycleHotkey(bool output, bool reverse)
        {
            if (IsUserWorkBlocked())
            {
                return;
            }

            long generation = _hotkeyService.CaptureGeneration;
            _ = AppDispatcherHelper.ExecuteAsync(
                () => _appVm.SwitchCycleFromHotkeyAsync(output, reverse,
                    () => !IsUserWorkBlocked() && _hotkeyService.CanDispatch(generation)),
                _logger,
                _application.Dispatcher,
                _dialogs,
                "Device cycle hotkey handler error",
                output ? "Error switching output devices." : "Error switching input devices.",
                nameof(RunCycleHotkey));
        }

        private void RegisterEventHandlers()
        {
            // Exception handling stays active until the rest of shutdown drains.
            _exceptionHandlers ??= RuntimeEventSubscriptions.Register(events =>
            {
                events.Subscribe(() => _application.DispatcherUnhandledException += OnDispatcherUnhandledException,
                    () => _application.DispatcherUnhandledException -= OnDispatcherUnhandledException);
                events.Subscribe(() => AppDomain.CurrentDomain.UnhandledException += OnUnhandledException,
                    () => AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException);
            }, ReportDetachFailure);
            try
            {
                _eventProducers ??= RuntimeEventSubscriptions.Register(RegisterEventProducers, ReportDetachFailure);
            }
            catch
            {
                DetachExceptionHandlers();
                throw;
            }
        }

        private void ReportDetachFailure(Exception error) =>
            _logger.Warning("AppRuntimeHost", () => $"event-detach-failed | error={error.GetType().Name}", nameof(ReportDetachFailure), error);

        private void RegisterEventProducers(RuntimeEventSubscriptions events)
        {
            events.Subscribe(() => _audioService.DeviceStateChanged += OnAudioDeviceStateChanged,
                () => _audioService.DeviceStateChanged -= OnAudioDeviceStateChanged);
            events.Subscribe(() => _audioService.DefaultMicrophoneRolesChanged += _microphoneHold.RefreshEndpoints,
                () => _audioService.DefaultMicrophoneRolesChanged -= _microphoneHold.RefreshEndpoints);
            events.Subscribe(() => _appVm.TrayMicrophoneStatusChanged += _trayMicrophone.SetEnabled,
                () => _appVm.TrayMicrophoneStatusChanged -= _trayMicrophone.SetEnabled);
            events.Subscribe(() => _audioService.DefaultMicrophoneRolesChanged += _trayMicrophone.Refresh,
                () => _audioService.DefaultMicrophoneRolesChanged -= _trayMicrophone.Refresh);
            events.Subscribe(() => _audioService.DeviceNotificationRegistrationChanged += _trayMicrophone.Refresh,
                () => _audioService.DeviceNotificationRegistrationChanged -= _trayMicrophone.Refresh);
            events.Subscribe(() => SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged,
                () => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged);
            events.Subscribe(() => SystemEvents.TimeChanged += OnSystemTimeChanged,
                () => SystemEvents.TimeChanged -= OnSystemTimeChanged);
            RegisterPowerNotifications(events);
            events.Subscribe(() => SystemEvents.SessionSwitch += OnSessionSwitch,
                () => SystemEvents.SessionSwitch -= OnSessionSwitch);
            if (InputLanguageManagerHelper.TryGetCurrent() is { } manager)
                events.Subscribe(() => manager.InputLanguageChanged += OnInputLanguageChanged,
                    () => manager.InputLanguageChanged -= OnInputLanguageChanged);
        }

        private void RegisterPowerNotifications(RuntimeEventSubscriptions events)
        {
            try { events.Own(SystemPowerNotifications.RegisterCallback(QueuePowerNotification)); }
            catch (Exception ex)
            {
                _logger.Warning("AppRuntimeHost", "native-power-callback-unavailable | fallback=window", nameof(RegisterPowerNotifications), ex);
                try { events.Own(new SystemPowerNotifications(OnPowerNotification)); }
                catch (Exception windowError)
                {
                    _logger.Warning("AppRuntimeHost", "native-power-notifications-unavailable | fallback=managed", nameof(RegisterPowerNotifications), windowError);
                    events.Subscribe(() => SystemEvents.PowerModeChanged += OnManagedPowerModeChanged,
                        () => SystemEvents.PowerModeChanged -= OnManagedPowerModeChanged);
                }
            }
        }

        private void OnAudioDeviceStateChanged()
        {
            if (IsShutdownRequested())
            {
                if (Interlocked.Exchange(ref _hotplugIgnoredDuringShutdownLogged, 1) == 0)
                {
                    _logger.Warning("AppRuntimeHost", "Ignoring hotplug signal during shutdown", nameof(OnAudioDeviceStateChanged));
                }
                return;
            }

            _ = RunAudioTestLifecycleActionAsync(
                () => _appVm.ReconcileAudioEndpointTestDevicesAsync(CancellationToken.None),
                "audio-test-hotplug-reconcile");

            _microphoneHold.RefreshEndpointsIfChanged();
            _trayMicrophone.Refresh();
            _ = _hotplugRefresh.RequestAsync(_windowManager.IsVisible);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (IsShutdownRequested())
            {
                return;
            }

            bool appearanceChanged = e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle;
            bool localeChanged = e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Locale;
            if (!appearanceChanged && !localeChanged)
            {
                return;
            }

            if (!_application.Dispatcher.CheckAccess())
            {
                AppDispatcherHelper.Dispatch(
                    _application.Dispatcher,
                    _logger,
                    () => OnUserPreferenceChanged(sender, e),
                    "Failed to apply a Windows preference change",
                    nameof(OnUserPreferenceChanged));
                return;
            }

            if (appearanceChanged)
            {
                WindowThemeHelper.InvalidateSystemThemeCache();
                WindowThemeResolver.ApplyApplicationTheme(_appVm.Theme);
            }

            if (localeChanged)
            {
                _appVm.RefreshHotkeyDisplayLabels();
            }
        }

        private void OnInputLanguageChanged(object sender, InputLanguageEventArgs e)
        {
            if (!IsShutdownRequested())
            {
                _appVm.RefreshHotkeyDisplayLabels();
            }
        }

        private void OnSystemTimeChanged(object? sender, EventArgs e) => QueueClockRefresh(afterWake: false);

        private void QueueClockRefresh(bool afterWake)
        {
            if (IsShutdownRequested()) return;
            // Windows can change zones while the process is asleep. Keep the IDs in
            // saved routines and open drafts, but refresh the default for new ones.
            TimeZoneInfo.ClearCachedData();
            // Notify bindings outside the power coordinator's wake lock.
            AppDispatcherHelper.Dispatch(_application.Dispatcher, _logger, () =>
            {
                if (!IsShutdownRequested()) _appVm.RefreshScheduleClock(TimeZoneInfo.Local.DisplayName, afterWake);
            }, "Failed to refresh the system clock", nameof(QueueClockRefresh));
        }

        private void OnManagedPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => QueuePowerModeChanged(e.Mode);

        private void QueuePowerModeChanged(PowerModes mode) =>
            SystemPowerNotifications.QueueOnDispatcher(_application.Dispatcher, _logger, mode, OnPowerModeChanged);

        private void QueuePowerNotification(SystemPowerNotificationKind kind) =>
            SystemPowerNotifications.QueueOnDispatcher(_application.Dispatcher, _logger, kind, OnPowerNotification);

        private void OnPowerModeChanged(PowerModes mode)
        {
            if (IsShutdownRequested()) return;
            if (_application is App app) app.NotifyUiResponsivenessPowerMode(mode);
            _startupResumeCoordinator.HandlePowerModeChanged(mode, nameof(OnPowerModeChanged),
                onSuspend: CancelInteractiveAudioForSuspend, onResume: ResumeInteractiveAudioAfterWake);
        }

        private void OnPowerNotification(SystemPowerNotificationKind kind)
        {
            if (IsShutdownRequested()) return;
            if (_application is App app) app.NotifyUiResponsivenessPowerMode(SystemPowerNotifications.ToPowerMode(kind));
            _startupResumeCoordinator.HandlePowerNotification(kind, nameof(OnPowerNotification),
                onSuspend: CancelInteractiveAudioForSuspend, onResume: ResumeInteractiveAudioAfterWake);
        }

        private void CancelInteractiveAudioForSuspend()
        {
            _hotplugRefresh.Suspend();
            Services.Speech.SpeechAnalysis.StopAll();
            _appVm.SetQuickPanelSuspendReason(AppViewModel.QuickPanelSuspendReasons.PowerSuspended, active: true);
            _microphoneHold.Cancel();
            _ = RunAudioTestLifecycleActionAsync(
                () => _appVm.StopAudioEndpointTestAsync(AudioEndpointTestStopReason.Suspend),
                "audio-test-suspend-stop");
        }

        private void ResumeInteractiveAudioAfterWake()
        {
            _ = Services.Obs.ObsIntegration.ResumeAsync();
            bool pendingConfirmation = _appVm.BeginRoutineDeviceRecovery();
            _ = _hotplugRefresh.ResumeAsync(_windowManager.IsVisible, pendingConfirmation);
            _microphoneHold.RefreshEndpoints();
            _trayMicrophone.Refresh();
            _appVm.SetQuickPanelSuspendReason(AppViewModel.QuickPanelSuspendReasons.PowerSuspended, active: false);
            QueueClockRefresh(afterWake: true);
        }

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (IsShutdownRequested()) return;
            HotkeyDesktopSwitchMonitor.InvalidateInputDesktopCache();
            if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _appVm.RoutineSystemEvents.Unlock();
                _appVm.SetQuickPanelSuspendReason(AppViewModel.QuickPanelSuspendReasons.SessionInactive, active: false);
            }
            else if (e.Reason is SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            {
                _appVm.SetQuickPanelSuspendReason(AppViewModel.QuickPanelSuspendReasons.SessionInactive, active: false);
            }
            if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
                or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect))
            {
                return;
            }

            Services.Speech.SpeechAnalysis.StopAll();
            _appVm.SetQuickPanelSuspendReason(AppViewModel.QuickPanelSuspendReasons.SessionInactive, active: true);
            _appVm.RoutineSystemEvents.LockSession(triggerRoutines: e.Reason == SessionSwitchReason.SessionLock);
            _microphoneHold.Cancel();
            _ = RunAudioTestLifecycleActionAsync(
                () => _appVm.StopAudioEndpointTestAsync(AudioEndpointTestStopReason.SessionLocked),
                "audio-test-session-lock-stop");
        }

        private async Task RunAudioTestLifecycleActionAsync(Func<Task> action, string operation)
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException) when (IsShutdownRequested())
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("AppRuntimeHost", () => $"{operation}-failed | error={ex.GetType().Name}", nameof(RunAudioTestLifecycleActionAsync), ex);
            }
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (!e.IsTerminating)
            {
                try { _logger.Fatal("AppRuntimeHost", "Unhandled exception occurred", nameof(OnUnhandledException), e.ExceptionObject as Exception); }
                catch (Exception) { }
                return;
            }
            Interlocked.Exchange(ref _shutdownStarted, 1);
            // A terminating thread may hold service or dispatcher locks; only the reporting worker may wait for I/O.
            try
            {
                Task<FatalLogWriteResult> reporting = _logger.ReportFatalAsync("AppRuntimeHost", "fatal-process-exception",
                    e.ExceptionObject as Exception ?? new InvalidOperationException("Unhandled non-exception failure."));
                _ = reporting.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch (Exception) { }
        }

        private async void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (e.Exception is OperationCanceledException or TaskCanceledException)
            {
                e.Handled = true;
                try { _logger.Warning("AppRuntimeHost", "Ignoring recoverable dispatcher cancellation exception", nameof(OnDispatcherUnhandledException), e.Exception); }
                catch (Exception) { }
                return;
            }

            e.Handled = true;
            _fatalErrors ??= new FatalErrorCoordinator(
                async () =>
                {
                    string opId = $"fatal-error:{Guid.NewGuid():N}";
                    _ = TryBeginShutdownAdmissionBarrier(opId);
                    await AwaitShutdownStepAsync(_microphoneHold.DisposeAsync().AsTask(), "microphone-hold-restore", opId);
                },
                error => _logger.ReportFatalAsync("AppRuntimeHost", "fatal-dispatcher-exception", error),
                message => _dialogs.ShowAsync(AppDialogRequest.Acknowledge(message, DialogText.Captions.FatalError, AppDialogKind.Error)),
                () => RequestShutdownAsync("dispatcher-fatal-error", exitCode: 1),
                ReportFatalHandlingFailure);
            try
            {
                await _fatalErrors.HandleAsync(e.Exception);
            }
            catch (Exception ex)
            {
                ReportFatalHandlingFailure("cleanup", ex);
                Environment.ExitCode = 1;
                if (!AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
                {
                    try { _application.Shutdown(1); }
                    catch (Exception shutdownError) { ReportFatalHandlingFailure("exit", shutdownError); }
                }
            }
        }

        private void ReportFatalHandlingFailure(string stage, Exception exception)
        {
            try { _logger.Warning("AppRuntimeHost", $"fatal-error-handling-failed | stage={stage}", exception: exception); }
            catch (Exception) { }
        }

        internal Task RequestShutdownAsync(string reason, bool exitApplication = true, bool disposeDialogs = false, int exitCode = 0)
        {
            TaskCompletionSource completion;
            lock (_shutdownSync)
            {
                if (exitApplication)
                {
                    _shutdownExitApplication = true;
                }

                if (exitCode != 0 && _shutdownExitCode == 0)
                {
                    _shutdownExitCode = exitCode;
                    Environment.ExitCode = exitCode;
                }

                if (_shutdownTask != null) return _shutdownTask;
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _shutdownTask = completion.Task;
            }
            _ = CompleteShutdownAsync(reason, exitApplication, disposeDialogs, completion);
            return completion.Task;
        }

        private async Task CompleteShutdownAsync(string reason, bool exitApplication, bool disposeDialogs, TaskCompletionSource completion)
        {
            try { await ShutdownCoreAsync(reason, exitApplication, disposeDialogs); completion.TrySetResult(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }

        internal void BeginEmergencyShutdown()
        {
            string opId = $"emergency-shutdown:{Guid.NewGuid():N}";
            _ = TryBeginShutdownAdmissionBarrier(opId);
        }

        internal Task PrepareForSessionEndingAsync()
        {
            lock (_shutdownSync) return _sessionEndingPreparationTask ??= PrepareForSessionEndingCoreAsync();
        }

        private async Task PrepareForSessionEndingCoreAsync()
        {
            string opId = $"session-ending:{Guid.NewGuid():N}";
            _ = TryBeginShutdownAdmissionBarrier(opId);
            AllowWindowsToCloseForSessionEnding();
            // Independent priorities share the session-ending budget so a slow
            // settings write cannot delay microphone/routine restoration or quick cleanup.
            Task microphone = _microphoneHold.DisposeAsync().AsTask();
            Task settings = _appVm.FlushPendingAutoSaveForShutdownAsync(opId);
            Task secondary = _appVm.PrepareSecondaryStateForSessionEndingAsync(opId, finalShutdown: true);
            Task placement = _windowManager.FlushPlacementForSessionEndingAsync(stop: true);
            Task dialogs = _dialogs.DisposeAsync().AsTask();
            await Task.WhenAll(microphone, settings, secondary, placement, dialogs);
        }

        private void AllowWindowsToCloseForSessionEnding()
        {
            _windowManager.AllowCloseForSessionEnding();
            if (AppDispatcherHelper.IsDispatcherUnavailable(_application.Dispatcher))
            {
                return;
            }

            Action allowSecondaryClose = () =>
            {
                foreach (Window window in _application.Windows.Cast<Window>().ToArray())
                {
                    if (window is RoutineEditorWindow routineEditor)
                    {
                        routineEditor.AllowCloseWithoutPrompt();
                    }
                }
            };

            if (_application.Dispatcher.CheckAccess())
            {
                allowSecondaryClose();
            }
            else
            {
                _ = _application.Dispatcher.BeginInvoke(allowSecondaryClose, DispatcherPriority.Send);
            }
        }

        /// <summary>
        /// Drains runtime work before releasing its dependencies. During failed startup, the caller retains ownership
        /// of dispatcher shutdown and the final exit code so error presentation can complete.
        /// </summary>
        private async Task ShutdownCoreAsync(string reason, bool exitApplication, bool disposeDialogs)
        {
            string opId = $"shutdown:{Guid.NewGuid():N}";
            _ = TryBeginShutdownAdmissionBarrier(opId);

            _logger.Info("AppRuntimeHost", () => $"runtime-shutdown-start | opId={opId} reason={reason}");

            _appVm.MicrophoneMuteChangeRequested -= OnMicrophonePreferenceChanged;
            _appVm.DeafenChangeRequested -= _microphoneHold.OnDeafenChanged;
            _appVm.PushToTalkModeChanged -= OnPushToTalkModeChanged;
            _hotkeyService.CaptureRegistrationFailed -= OnCaptureRegistrationFailed;
            _hotkeyService.CaptureRegistrationCompleted -= OnCaptureRegistrationCompleted;

            // Overlap CoreAudio microphone restoration, background responsiveness monitor stop,
            // and UI window teardown while preserving all downstream dependency gates.
            Task<AppShutdownStepResult> microphoneHoldTask = AwaitShutdownStepAsync(_microphoneHold.DisposeAsync().AsTask(), "microphone-hold-restore", opId);
            Task<AppShutdownStepResult> trayMicrophoneTask = AwaitShutdownStepAsync(_trayMicrophone.DisposeAsync().AsTask(), "tray-microphone-stop", opId);
            Task<AppShutdownStepResult>? uiResponsivenessTask = _application is App app
                ? AwaitShutdownStepAsync(app.StopUiResponsivenessMonitorAsync(), "stop-ui-responsiveness", opId)
                : null;
            Task<AppShutdownStepResult> hotplugTask = AwaitShutdownStepAsync(_hotplugRefresh.DrainAsync(), "drain-hotplug", opId);
            Task<AppShutdownStepResult> watchTask = AwaitShutdownStepAsync(_watchListeners, "drain-watch", opId);
            Task<AppShutdownStepResult> closeWindowsTask = AwaitShutdownStepAsync(CloseApplicationWindowsAsync(), "close-windows", opId);

            bool obsDrained = CanDisposeDependentResources(
                await AwaitShutdownStepAsync(Services.Obs.ObsIntegration.ShutdownAsync(), "stop-obs", opId));
            bool microphoneHoldDrained = CanDisposeDependentResources(await microphoneHoldTask);
            if (microphoneHoldDrained) _appVm.IsMicrophoneHoldControlling = null;
            bool watchDrained = CanDisposeDependentResources(await watchTask);
            bool hotplugDrained = CanDisposeDependentResources(await hotplugTask);
            bool allTrackedStepsDrained = CanDisposeDependentResources(await trayMicrophoneTask) && microphoneHoldDrained && obsDrained;
            if (uiResponsivenessTask != null)
                allTrackedStepsDrained &= CanDisposeDependentResources(await uiResponsivenessTask);

            bool windowsClosed = CanDisposeDependentResources(await closeWindowsTask);
            bool windowManagerDisposed = windowsClosed && CanDisposeDependentResources(
                await AwaitShutdownStepAsync(_windowManager.DisposeAsync().AsTask(), "dispose-window-manager", opId));

            Task<AppShutdownStepResult> finalAutoSave = AwaitShutdownStepAsync(
                _appVm.FlushPendingAutoSaveForShutdownAsync(opId), "flush-final-autosave", opId);
            bool startupDrained = _startupWork == null || CanDisposeDependentResources(
                await AwaitShutdownStepAsync(_startupWork, "drain-startup", opId));
            bool resumeDrained = CanDisposeDependentResources(
                await AwaitShutdownStepAsync(_startupResumeCoordinator.DrainResumeAsync(), "drain-resume", opId));
            bool autoSaveDrained = CanDisposeDependentResources(await finalAutoSave)
                && (!_updatePrepared || !_appVm.HasPendingUpdateEdits);

            var owners = new AppViewModelCleanupPrerequisites(
                WindowsClosed: windowsClosed, WindowManagerDisposed: windowManagerDisposed,
                WatchDrained: watchDrained, HotplugDrained: hotplugDrained,
                StartupDrained: startupDrained, ResumeDrained: resumeDrained, AutoSaveDrained: autoSaveDrained);
            if (owners.BlockingStep is { } blocker)
            {
                allTrackedStepsDrained = false;
                LogSkippedShutdownDependencies(blocker, windowsClosed
                    ? "app-viewmodel-and-runtime" : "dispose-window-manager,app-viewmodel-and-runtime", opId);
            }
            else if (!CanDisposeDependentResources(await AwaitShutdownStepAsync(
                _appVm.CleanupAsync(), "app-viewmodel-cleanup", opId)))
            {
                allTrackedStepsDrained = false;
                LogSkippedShutdownDependencies("app-viewmodel-cleanup", "dispose-hotkeys-and-runtime", opId);
            }
            else
            {
                TryShutdownAction(_hotkeyService.Dispose, "dispose-hotkeys", opId);
                bool runtimeServicesDrained = CanDisposeDependentResources(await AwaitShutdownStepAsync(
                    _runtimeServices.DisposeAsync(releasePlatformResources: microphoneHoldDrained).AsTask(), "dispose-runtime-services", opId));
                allTrackedStepsDrained &= runtimeServicesDrained;
                TryShutdownAction(_overlayService.Dispose, "dispose-overlay", opId);

                if (!runtimeServicesDrained || !microphoneHoldDrained)
                {
                    LogSkippedShutdownDependencies(runtimeServicesDrained ? "microphone-hold-restore" : "dispose-runtime-services",
                        "dispose-device-cache,dispose-core-audio", opId);
                }
            }

            TryShutdownAction(_trayService.Dispose, "dispose-tray", opId);
            AppShutdownStepResult singleInstance = await AwaitShutdownStepAsync(_singleInstance.DisposeAsync().AsTask(), "dispose-single-instance", opId);
            allTrackedStepsDrained &= CanDisposeDependentResources(singleInstance);

            WindowThemeResolver.SetApplicationThemeProvider(null);

            if (exitApplication || disposeDialogs)
            {
                if (allTrackedStepsDrained)
                {
                    AppShutdownStepResult dialogs = await AwaitShutdownStepAsync(_dialogs.DisposeAsync().AsTask(), "dispose-dialogs", opId);
                    allTrackedStepsDrained &= CanDisposeDependentResources(dialogs);
                    if (CanDisposeDependentResources(dialogs))
                    {
                        AppShutdownStepResult fallbackDialogs = await AwaitShutdownStepAsync(AppDialogServiceProvider.DisposeFallbackAsync().AsTask(), "dispose-fallback-dialogs", opId);
                        allTrackedStepsDrained &= CanDisposeDependentResources(fallbackDialogs);
                    }
                    else
                    {
                        LogSkippedShutdownDependencies("dispose-dialogs", "dispose-fallback-dialogs,dispose-logger", opId);
                    }
                }

                if (!allTrackedStepsDrained)
                {
                    _logger.Warning("AppRuntimeHost", () => $"runtime-shutdown-resources-retained | opId={opId} reason=unfinished-owner");
                }
            }

            _logger.Info("AppRuntimeHost", () => $"runtime-shutdown-complete | opId={opId} allStepsDrained={allTrackedStepsDrained}");
            if (exitApplication && allTrackedStepsDrained)
            {
                allTrackedStepsDrained = await _logger.TryDrainAsync();
            }
            if (allTrackedStepsDrained) DetachExceptionHandlers();
            _lastShutdownDrained = allTrackedStepsDrained;

            int effectiveExitCode;
            bool shouldExitApplication;
            lock (_shutdownSync)
            {
                effectiveExitCode = _shutdownExitCode;
                shouldExitApplication = exitApplication || _shutdownExitApplication;
            }

            if (effectiveExitCode != 0)
            {
                Environment.ExitCode = effectiveExitCode;
            }

            if (shouldExitApplication
                && !_application.Dispatcher.HasShutdownStarted
                && !_application.Dispatcher.HasShutdownFinished)
            {
                if (_application.Dispatcher.CheckAccess())
                {
                    _application.Shutdown(effectiveExitCode);
                }
                else
                {
                    await _application.Dispatcher.InvokeAsync(() => _application.Shutdown(effectiveExitCode), DispatcherPriority.Send);
                }
            }
        }

        private bool TryBeginShutdownAdmissionBarrier(string opId)
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            {
                return false;
            }

            TryShutdownAction(_startupResumeCoordinator.Dispose, "dispose-startup-resume-coordinator", opId);
            TryShutdownAction(_appVm.BeginRuntimeShutdown, "begin-shell-command-shutdown", opId);
            TryShutdownAction(_windowManager.BeginShutdown, "begin-window-shutdown", opId);
            TryShutdownAction(_trayService.BeginShutdown, "begin-tray-shutdown", opId);
            TryShutdownAction(() => Services.Browser.BrowserHub.Stop(), "stop-browser", opId);
            TryShutdownAction(_hotkeyBindings.Unwire, "unwire-hotkeys", opId);
            TryShutdownAction(_singleInstance.BeginShutdown, "begin-single-instance-shutdown", opId);
            TryShutdownAction(DetachEventProducers, "detach-event-producers", opId);
            TryShutdownAction(
                _hotplugRefresh.Stop,
                "cancel-hotplug-refresh",
                opId);
            return true;
        }

        private async Task CloseApplicationWindowsAsync()
        {
            if (!_application.Dispatcher.CheckAccess())
            {
                await _application.Dispatcher.InvokeAsync(CloseApplicationWindowsOnDispatcher, DispatcherPriority.Send);
            }
            else
            {
                CloseApplicationWindowsOnDispatcher();
            }

            await _windowManager.CloseForShutdownAsync();
        }

        private void CloseApplicationWindowsOnDispatcher()
        {
            MainWindow? mainWindow = _windowManager.CurrentWindow;
            Window[] windows = [.. _application.Windows.Cast<Window>()];
            foreach (Window window in windows)
            {
                if (ReferenceEquals(window, mainWindow))
                {
                    continue;
                }

                try
                {
                    if (window is RoutineEditorWindow routineEditor)
                    {
                        routineEditor.AllowCloseWithoutPrompt();
                    }

                    window.Close();
                }
                catch (Exception ex)
                {
                    _logger.Warning("AppRuntimeHost", () => $"secondary-window-close-failed | type={window.GetType().Name}", nameof(CloseApplicationWindowsOnDispatcher), ex);
                }
            }
        }

        private async Task<AppShutdownStepResult> AwaitShutdownStepAsync(Task task, string step, string opId)
        {
            AppShutdownStepResult result = await EvaluateShutdownStepAsync(
                task,
                Task.Delay(AppConstants.Timing.ShutdownStepTimeoutMs));
            if (result.Outcome == AppShutdownStepOutcome.TimedOut)
            {
                _logger.Warning("AppRuntimeHost", () => $"runtime-shutdown-step-timeout | step={step} opId={opId}");
                _ = task.ContinueWith(
                    lateTask => _logger.Warning("AppRuntimeHost", () => $"runtime-shutdown-step-late-fault | step={step} opId={opId}", nameof(AwaitShutdownStepAsync), lateTask.Exception),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,
                    TaskScheduler.Default);
            }
            else if (result.Outcome == AppShutdownStepOutcome.Faulted)
            {
                _logger.Warning("AppRuntimeHost", () => $"runtime-shutdown-step-failed | step={step} opId={opId}", nameof(AwaitShutdownStepAsync), result.Exception);
            }

            return result;
        }

        internal static async Task<AppShutdownStepResult> EvaluateShutdownStepAsync(Task task, Task timeoutTask)
        {
            ArgumentNullException.ThrowIfNull(task);
            ArgumentNullException.ThrowIfNull(timeoutTask);

            Task completed = await Task.WhenAny(task, timeoutTask);
            if (!ReferenceEquals(completed, task))
            {
                return new AppShutdownStepResult(AppShutdownStepOutcome.TimedOut);
            }

            try
            {
                await task;
                return new AppShutdownStepResult(AppShutdownStepOutcome.Completed);
            }
            catch (Exception ex)
            {
                return new AppShutdownStepResult(AppShutdownStepOutcome.Faulted, ex);
            }
        }

        internal static bool CanDisposeDependentResources(AppShutdownStepResult ownerResult)
        {
            return ownerResult.Outcome == AppShutdownStepOutcome.Completed;
        }

        private void LogSkippedShutdownDependencies(string ownerStep, string skippedSteps, string opId)
        {
            _logger.Warning(
                "AppRuntimeHost",
                () => $"runtime-shutdown-dependent-steps-skipped | ownerStep={ownerStep} skippedSteps={skippedSteps} opId={opId}");
        }

        private void TryShutdownAction(Action action, string step, string opId)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.Warning("AppRuntimeHost", () => $"runtime-shutdown-step-failed | step={step} opId={opId}", nameof(TryShutdownAction), ex);
            }
        }

        private void DetachEventProducers() => Interlocked.Exchange(ref _eventProducers, null)?.Dispose();

        private void DetachExceptionHandlers() => Interlocked.Exchange(ref _exceptionHandlers, null)?.Dispose();

        private bool IsShutdownRequested() => Volatile.Read(ref _shutdownStarted) != 0;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            {
                return;
            }

            if (_shutdownTask is { } shutdown)
                await shutdown;
            else if (!IsShutdownRequested())
                await RequestShutdownAsync("runtime-dispose", exitApplication: false);
        }
    }
}
