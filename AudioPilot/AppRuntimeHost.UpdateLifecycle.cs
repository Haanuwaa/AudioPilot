using System.Windows;
using AudioPilot.Localization;

namespace AudioPilot;

internal sealed partial class AppRuntimeHost
{
    private IDisposable? _updateMicrophoneSuspension;
    private readonly List<Window> _updateDisabledWindows = [];
    private bool _updatePrepared;
    private volatile bool _updatePreparationActive;
    private bool _lastShutdownDrained;
    internal bool IsUpdateAdmissionBlocked => _updatePreparationActive || Services.Updates.AppUpdateLifecycleSession.Current?.StartupBlocked == true;
    private bool IsUserWorkBlocked() => IsShutdownRequested() || IsUpdateAdmissionBlocked;
    internal UpdateProtocol.UpdateRuntimeInfo GetUpdateRuntimeInfo() => new(AppContext.BaseDirectory,
        _runtimeServices.SettingsService.GetSettingsPath(), Platform.AppDataPaths.GetLocalStateRoot());

    internal Task<bool> NotifyUpdateRollbackAsync(CancellationToken token, bool verifyInSandbox = false)
    {
        Task<bool> Show() => _trayService.ShowBalloonAsync(LocalizationService.Default["Update_AudioPilotWasRestored"],
            LocalizationService.Default["Update_TheUpdateWasNotAppliedYourPrevious"], warning: true, canShow: () => !token.IsCancellationRequested);

        return verifyInSandbox ? _trayService.VerifyBalloonShownInSandboxAsync(Show, token) : Show();
    }

    internal static bool IsUpdateBlockingWindow(Window window, Window? mainWindow) =>
        window.IsVisible
        && !ReferenceEquals(window, mainWindow)
        && window is not OverlayWindow
        && window is not NowPlayingWindow
        && window is not QuickMixerWindow
        && window is not QuickDevicePickerWindow;

    internal async Task<string?> PrepareForUpdateAsync(CancellationToken token)
    {
        if (_updatePrepared) return null;
        if (System.Windows.Input.Mouse.Captured != null) return "interaction-active";
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal || _application.Windows.Cast<Window>().Any(window => IsUpdateBlockingWindow(window, _windowManager.CurrentWindow)))
            return "dialog-active";
        if (!_startupResumeCoordinator.DrainResumeAsync().IsCompleted) return "resume-in-progress";
        string? busy = _appVm.GetUpdateBusyReason();
        if (busy != null) return busy;
        if (_microphoneHold.IsControlling || _appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled == true) return "microphone-owned";
        _updateMicrophoneSuspension = _microphoneHold.TrySuspendIdleForUpdate();
        if (_updateMicrophoneSuspension == null) return "microphone-owned";
        _updatePreparationActive = true;
        try
        {
            _appVm.SetUpdatePreparationBlocked(true);
            _trayService.SetUpdateActionsSuspended(true);
            foreach (Window window in _application.Windows)
            {
                if (!window.IsEnabled) continue;
                _updateDisabledWindows.Add(window);
                window.IsEnabled = false;
            }
            if (!await _appVm.FlushForUpdateAsync(token)) return "unsaved-changes";
            if (_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled == true) return "microphone-owned";
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal || _application.Windows.Cast<Window>().Any(window => IsUpdateBlockingWindow(window, _windowManager.CurrentWindow)))
                return "dialog-active";
            foreach (Window window in _application.Windows)
            {
                if (!window.IsEnabled) continue;
                _updateDisabledWindows.Add(window);
                window.IsEnabled = false;
            }
            _updatePrepared = true;
            return null;
        }
        finally
        {
            if (!_updatePrepared) CancelUpdatePreparation();
        }
    }

    internal void CancelUpdatePreparation()
    {
        _updatePrepared = false;
        _updateMicrophoneSuspension?.Dispose();
        _updateMicrophoneSuspension = null;
        _appVm.SetUpdatePreparationBlocked(false);
        _updatePreparationActive = false;
        if (IsShutdownRequested()) { _updateDisabledWindows.Clear(); return; }
        _trayService.SetUpdateActionsSuspended(false);
        foreach (Window window in _updateDisabledWindows) window.IsEnabled = true;
        _updateDisabledWindows.Clear();
        OnPushToTalkModeChanged(_appVm.CurrentSettings?.Hotkeys.Mute.PushToTalkEnabled ?? false);
    }

    internal async Task<bool> ConfirmUpdateShutdownAsync(CancellationToken token)
    {
        if (_updatePrepared && await _appVm.FlushForUpdateAsync(token)) return true;
        CancelUpdatePreparation();
        return false;
    }

    internal async Task<bool> ShutdownForUpdateAsync()
    {
        await RequestShutdownAsync("update-restart", exitApplication: false, disposeDialogs: true);
        return _lastShutdownDrained;
    }
}
