namespace AudioPilot.Services.Hotkeys
{
    internal sealed class AppRuntimeHotkeyBindings(
        HotkeyService hotkeyService,
        Action onToggleAppVisibility,
        Action onShowAudioStatus,
        Action onMediaShowCurrentTrack,
        Action onMediaPlayPause,
        Action onMediaNextTrack,
        Action onMediaPreviousTrack,
        Action onMediaSeekForward,
        Action onMediaSeekBackward,
        Action onMuteInput,
        Action onMuteOutput,
        Action onDeafen,
        Action onListenToInput,
        Action onOutputVolumeUp,
        Action onOutputVolumeDown,
        Action onInputVolumeUp,
        Action onInputVolumeDown,
        Action onInputSwitch,
        Action onOutputSwitch,
        Action onInputReverseSwitch,
        Action onOutputReverseSwitch,
        Action? onForegroundVolumeUp = null,
        Action? onForegroundVolumeDown = null,
        Action? onForegroundMute = null,
        Action<bool, Func<bool>>? onMicrophoneHold = null,
        Action? onMicrophoneHoldReleased = null,
        Action? onMicrophoneHoldCancelled = null,
        Action? onQuickDevicePicker = null,
        Action? onVolumeMixer = null,
        Action? onMediaCyclePlayer = null,
        Action? onMediaNowPlaying = null,
        Action? onMediaCycleSeekStep = null)
    {
        private readonly HotkeyService _hotkeyService = hotkeyService;
        private readonly Action _onToggleAppVisibility = onToggleAppVisibility;
        private readonly Action _onShowAudioStatus = onShowAudioStatus;
        private readonly Action _onMediaShowCurrentTrack = onMediaShowCurrentTrack;
        private readonly Action _onMediaPlayPause = onMediaPlayPause;
        private readonly Action _onMediaNextTrack = onMediaNextTrack;
        private readonly Action _onMediaPreviousTrack = onMediaPreviousTrack;
        private readonly Action _onMediaSeekForward = onMediaSeekForward;
        private readonly Action _onMediaSeekBackward = onMediaSeekBackward;
        private readonly Action _onMuteInput = onMuteInput;
        private readonly Action _onMuteOutput = onMuteOutput;
        private readonly Action _onDeafen = onDeafen;
        private readonly Action _onListenToInput = onListenToInput;
        private readonly Action _onOutputVolumeUp = onOutputVolumeUp;
        private readonly Action _onOutputVolumeDown = onOutputVolumeDown;
        private readonly Action _onInputVolumeUp = onInputVolumeUp;
        private readonly Action _onInputVolumeDown = onInputVolumeDown;
        private readonly Action _onInputSwitch = onInputSwitch;
        private readonly Action _onOutputSwitch = onOutputSwitch;
        private readonly Action _onInputReverseSwitch = onInputReverseSwitch;
        private readonly Action _onOutputReverseSwitch = onOutputReverseSwitch;
        private bool _wired;

        public void Wire()
        {
            if (_wired)
            {
                return;
            }

            _hotkeyService.OnToggleAppVisibilityHotkeyPressed += _onToggleAppVisibility;
            _hotkeyService.OnShowAudioStatusPressed += _onShowAudioStatus;
            _hotkeyService.OnQuickDevicePickerPressed += onQuickDevicePicker;
            _hotkeyService.OnVolumeMixerPressed += onVolumeMixer;
            _hotkeyService.OnMediaShowCurrentTrackPressed += _onMediaShowCurrentTrack;
            _hotkeyService.OnMediaCyclePlayerPressed += onMediaCyclePlayer;
            _hotkeyService.OnMediaNowPlayingPressed += onMediaNowPlaying;
            _hotkeyService.OnMediaCycleSeekStepPressed += onMediaCycleSeekStep;
            _hotkeyService.OnMediaPlayPausePressed += _onMediaPlayPause;
            _hotkeyService.OnMediaNextTrackPressed += _onMediaNextTrack;
            _hotkeyService.OnMediaPrevTrackPressed += _onMediaPreviousTrack;
            _hotkeyService.OnMediaSeekForwardPressed += _onMediaSeekForward;
            _hotkeyService.OnMediaSeekBackwardPressed += _onMediaSeekBackward;
            _hotkeyService.OnMuteInputPressed += _onMuteInput;
            _hotkeyService.OnMuteOutputPressed += _onMuteOutput;
            _hotkeyService.OnDeafenPressed += _onDeafen;
            _hotkeyService.OnListenToInputPressed += _onListenToInput;
            _hotkeyService.OnOutputVolumeUpPressed += _onOutputVolumeUp;
            _hotkeyService.OnOutputVolumeDownPressed += _onOutputVolumeDown;
            _hotkeyService.OnInputVolumeUpPressed += _onInputVolumeUp;
            _hotkeyService.OnInputVolumeDownPressed += _onInputVolumeDown;
            _hotkeyService.OnInputSwitchHotkeyPressed += _onInputSwitch;
            _hotkeyService.OnOutputSwitchHotkeyPressed += _onOutputSwitch;
            _hotkeyService.OnInputReverseSwitchHotkeyPressed += _onInputReverseSwitch;
            _hotkeyService.OnOutputReverseSwitchHotkeyPressed += _onOutputReverseSwitch;
            _hotkeyService.OnForegroundVolumeUpPressed += onForegroundVolumeUp;
            _hotkeyService.OnForegroundVolumeDownPressed += onForegroundVolumeDown;
            _hotkeyService.OnForegroundMutePressed += onForegroundMute;
            _hotkeyService.OnMicrophoneHoldPressed += onMicrophoneHold;
            _hotkeyService.OnMicrophoneHoldReleased += onMicrophoneHoldReleased;
            _hotkeyService.OnMicrophoneHoldCancelled += onMicrophoneHoldCancelled;

            _wired = true;
        }

        public void Unwire()
        {
            if (!_wired)
            {
                return;
            }

            _hotkeyService.OnToggleAppVisibilityHotkeyPressed -= _onToggleAppVisibility;
            _hotkeyService.OnShowAudioStatusPressed -= _onShowAudioStatus;
            _hotkeyService.OnQuickDevicePickerPressed -= onQuickDevicePicker;
            _hotkeyService.OnVolumeMixerPressed -= onVolumeMixer;
            _hotkeyService.OnMediaShowCurrentTrackPressed -= _onMediaShowCurrentTrack;
            _hotkeyService.OnMediaCyclePlayerPressed -= onMediaCyclePlayer;
            _hotkeyService.OnMediaNowPlayingPressed -= onMediaNowPlaying;
            _hotkeyService.OnMediaCycleSeekStepPressed -= onMediaCycleSeekStep;
            _hotkeyService.OnMediaPlayPausePressed -= _onMediaPlayPause;
            _hotkeyService.OnMediaNextTrackPressed -= _onMediaNextTrack;
            _hotkeyService.OnMediaPrevTrackPressed -= _onMediaPreviousTrack;
            _hotkeyService.OnMediaSeekForwardPressed -= _onMediaSeekForward;
            _hotkeyService.OnMediaSeekBackwardPressed -= _onMediaSeekBackward;
            _hotkeyService.OnMuteInputPressed -= _onMuteInput;
            _hotkeyService.OnMuteOutputPressed -= _onMuteOutput;
            _hotkeyService.OnDeafenPressed -= _onDeafen;
            _hotkeyService.OnListenToInputPressed -= _onListenToInput;
            _hotkeyService.OnOutputVolumeUpPressed -= _onOutputVolumeUp;
            _hotkeyService.OnOutputVolumeDownPressed -= _onOutputVolumeDown;
            _hotkeyService.OnInputVolumeUpPressed -= _onInputVolumeUp;
            _hotkeyService.OnInputVolumeDownPressed -= _onInputVolumeDown;
            _hotkeyService.OnInputSwitchHotkeyPressed -= _onInputSwitch;
            _hotkeyService.OnOutputSwitchHotkeyPressed -= _onOutputSwitch;
            _hotkeyService.OnInputReverseSwitchHotkeyPressed -= _onInputReverseSwitch;
            _hotkeyService.OnOutputReverseSwitchHotkeyPressed -= _onOutputReverseSwitch;
            _hotkeyService.OnForegroundVolumeUpPressed -= onForegroundVolumeUp;
            _hotkeyService.OnForegroundVolumeDownPressed -= onForegroundVolumeDown;
            _hotkeyService.OnForegroundMutePressed -= onForegroundMute;
            _hotkeyService.OnMicrophoneHoldPressed -= onMicrophoneHold;
            _hotkeyService.OnMicrophoneHoldReleased -= onMicrophoneHoldReleased;
            _hotkeyService.OnMicrophoneHoldCancelled -= onMicrophoneHoldCancelled;

            _wired = false;
        }
    }
}
