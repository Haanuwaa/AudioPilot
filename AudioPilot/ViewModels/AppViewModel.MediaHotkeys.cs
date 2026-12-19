using System.Windows.Input;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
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
