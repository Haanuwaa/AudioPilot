using System.Windows.Input;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private NowPlayingWindow? _nowPlaying;
    private long _lastPlayerClose;
    internal bool IsTransientPlayerOpenOrJustClosed() => _nowPlaying is { IsPinned: false }
        || (_nowPlaying == null && _lastPlayerClose != 0 && Environment.TickCount64 - _lastPlayerClose < 250);

    internal void DismissTransientPlayer()
    {
        if (_nowPlaying is { IsPinned: false }) _nowPlaying.Close();
    }

    internal void ToggleNowPlaying(Func<bool>? canPresent = null)
    {
        if (_nowPlaying is { IsPinned: false }) _nowPlaying.Close();
        else if (canPresent != null || !IsTransientPlayerOpenOrJustClosed()) ShowNowPlaying(canPresent);
    }

    internal void ShowNowPlaying(Func<bool>? canPresent = null)
    {
        _dispatcher.VerifyAccess();
        if (_isCleaningUp || IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked ||
            Volatile.Read(ref _quickPanelsSystemSuspended) != 0 || canPresent?.Invoke() == false) return;
        if (_nowPlaying != null) { _nowPlaying.Activate(); return; }
        var app = System.Windows.Application.Current;
        var previous = app?.MainWindow;
        var window = new NowPlayingWindow(Localization, () => new(CurrentSettings?.Hotkeys.Media.PreferredPlayer,
            CurrentSettings?.Hotkeys.Media.AllowPlayerFallback == true), () => GetSeekStepFromCli(SeekStepOperation.Current) ?? 5);
        if (app != null && ReferenceEquals(app.MainWindow, window)) app.MainWindow = previous;
        _nowPlaying = window;
        window.Closed += (_, _) => { _lastPlayerClose = Environment.TickCount64; _nowPlaying = null; };
        try { window.Show(); }
        catch { window.Close(); _nowPlaying = null; throw; }
    }

    private bool CanExecuteTaskbarMediaCommand(object? command) =>
        !IsRuntimeShutdownRequested && !IsUpdateAdmissionBlocked && !_isCleaningUp && !ShutdownToken.IsCancellationRequested &&
        (ReferenceEquals(command, MediaCommands.PreviousTrack) ||
         ReferenceEquals(command, MediaCommands.TogglePlayPause) ||
         ReferenceEquals(command, MediaCommands.NextTrack));

    private void ExecuteTaskbarMediaCommand(object? command)
    {
        if (!CanExecuteTaskbarMediaCommand(command)) return;
        try
        {
            if (ReferenceEquals(command, MediaCommands.PreviousTrack)) _audioCommandCoordinator.MediaPreviousTrack("taskbar");
            else if (ReferenceEquals(command, MediaCommands.TogglePlayPause)) _audioCommandCoordinator.MediaPlayPause("taskbar");
            else if (ReferenceEquals(command, MediaCommands.NextTrack)) _audioCommandCoordinator.MediaNextTrack("taskbar");
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "Taskbar media command failed", nameof(ExecuteTaskbarMediaCommand), ex);
        }
    }

    public void MediaPlayPauseFromHotkey() => _audioCommandCoordinator.MediaPlayPause("hotkey");

    public void MediaNextTrackFromHotkey() => _audioCommandCoordinator.MediaNextTrack("hotkey");

    public void MediaPreviousTrackFromHotkey() => _audioCommandCoordinator.MediaPreviousTrack("hotkey");

    internal void CycleSeekStepFromHotkey() => _audioCommandCoordinator.GetSeekStep(SeekStepOperation.Cycle, showOverlay: true);

    internal decimal? GetSeekStepFromCli(SeekStepOperation operation) => _audioCommandCoordinator.GetSeekStep(operation);

    public void MediaSeekForwardFromHotkey() => _ = _audioCommandCoordinator.MediaSeekAsync(false, source: "hotkey");

    public void MediaSeekBackwardFromHotkey() => _ = _audioCommandCoordinator.MediaSeekAsync(true, source: "hotkey");

    public void ShowAudioStatusFromHotkey() => _audioCommandCoordinator.ShowAudioStatus();

    internal void StepEndpointVolumeFromHotkey(bool playback, bool increase)
    {
        long generation = _hotkeys.CaptureGeneration;
        if (CanApplyAudioHotkey(generation))
            _audioCommandCoordinator.StepEndpointVolume(playback, increase, () => CanApplyAudioHotkey(generation), _hotkeys.VolumeDispatchSteps);
    }
}
