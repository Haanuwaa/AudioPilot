using AudioPilot.Localization;

namespace AudioPilot.Tests.Localization;

public sealed class OverlayLabelsTests
{
    public static TheoryData<string, string> AllMappedOverlayLabels => new()
    {
        { "Audio status", "Overlay_AudioStatus" },
        { "Output: ", "Overlay_Output" },
        { "Input: ", "Overlay_Input" },
        { "To: ", "Overlay_To" },
        { "Output failed: ", "Overlay_OutputFailed" },
        { "Input failed: ", "Overlay_InputFailed" },
        { "No default device", "Overlay_NoDefaultDevice" },
        { "Status unavailable", "Manage_StatusUnavailable" },
        { "Unknown device", "Overlay_UnknownDevice" },
        { "Volume unavailable", "Overlay_VolumeUnavailable" },
        { "Muted", "Overlay_Muted" },
        { "Unmuted", "Overlay_Unmuted" },
        { "Mute state unavailable", "Overlay_MuteStateUnavailable" },
        { "Current track", "Overlay_CurrentTrack" },
        { "Next track", "Overlay_NextTrack" },
        { "Previous track", "Overlay_PreviousTrack" },
        { "Next track unchanged", "Overlay_NextTrackUnchanged" },
        { "Previous track unchanged", "Overlay_PreviousTrackUnchanged" },
        { "Next track loading", "Overlay_NextTrackLoading" },
        { "Previous track loading", "Overlay_PreviousTrackLoading" },
        { "Next track metadata loading", "Overlay_NextTrackMetadataLoading" },
        { "Previous track metadata loading", "Overlay_PreviousTrackMetadataLoading" },
        { "Track information unavailable", "Overlay_TrackInformationUnavailable" },
        { "Next track unknown", "Overlay_NextTrackUnknown" },
        { "Previous track unknown", "Overlay_PreviousTrackUnknown" },
        { "Media information unavailable", "Overlay_MediaInformationUnavailable" },
        { "No media session detected", "Overlay_NoMediaSessionDetected" },
        { "Currently paused", "Overlay_CurrentlyPaused" },
        { "Currently playing", "Overlay_CurrentlyPlaying" },
        { "Play/pause command sent", "Overlay_PlayPauseCommandSent" },
        { "Media command sent", "Overlay_MediaCommandSent" },
        { "Playback resumed", "Overlay_PlaybackResumed" },
        { "Playback paused", "Overlay_PlaybackPaused" },
        { "Seek forward", "Overlay_SeekForward" },
        { "Seek backward", "Overlay_SeekBackward" },
        { "Player timeline unavailable", "Overlay_PlayerTimelineUnavailable" },
        { "Switched output device", "Overlay_SwitchedOutputDevice" },
        { "Switched input device", "Overlay_SwitchedInputDevice" },
        { "Failed to switch output device", "Overlay_FailedToSwitchOutputDevice" },
        { "Failed to switch input device", "Overlay_FailedToSwitchInputDevice" },
        { "Output device unavailable", "Overlay_OutputDeviceUnavailable" },
        { "Input device unavailable", "Overlay_InputDeviceUnavailable" },
        { "Connected output device", "Overlay_ConnectedOutputDevice" },
        { "Connected output devices", "Overlay_ConnectedOutputDevices" },
        { "Disconnected output device", "Overlay_DisconnectedOutputDevice" },
        { "Disconnected output devices", "Overlay_DisconnectedOutputDevices" },
        { "Connected input device", "Overlay_ConnectedInputDevice" },
        { "Connected input devices", "Overlay_ConnectedInputDevices" },
        { "Disconnected input device", "Overlay_DisconnectedInputDevice" },
        { "Disconnected input devices", "Overlay_DisconnectedInputDevices" },
        { "Failed to apply output and input volume levels.", "Overlay_FailedToApplyOutputAndInputVolume" },
        { "Failed to apply the output volume level.", "Overlay_FailedToApplyOutputVolume" },
        { "Failed to apply the input volume level.", "Overlay_FailedToApplyInputVolume" },
        { "Reconnecting output device", "Overlay_ReconnectingOutputDevice" },
        { "Reconnecting input device", "Overlay_ReconnectingInputDevice" },
        { "Failed to reconnect output device", "Overlay_FailedToReconnectOutputDevice" },
        { "Failed to reconnect input device", "Overlay_FailedToReconnectInputDevice" },
        { "No connected output devices", "Overlay_NoConnectedOutputDevices" },
        { "No connected input devices", "Overlay_NoConnectedInputDevices" },
        { "Monitor output unavailable", "Overlay_MonitorOutputUnavailable" },
        { "Input listen unavailable", "Overlay_InputListenUnavailable" },
        { "Could not change input listen", "Overlay_CouldNotChangeInputListen" },
        { "Listen to input enabled", "Overlay_ListenToInputEnabled" },
        { "Listen to input disabled", "Overlay_ListenToInputDisabled" },
        { "Restored audio", "Overlay_RestoredAudio" },
        { "Restored output device", "Overlay_RestoredOutput" },
        { "Restored input device", "Overlay_RestoredInput" },
        { "Routine output/input failed", "Overlay_RoutineDevicesFailed" },
        { "Routine output failed", "Overlay_RoutineOutputFailed" },
        { "Routine input failed", "Overlay_RoutineInputFailed" },
        { "Routine skipped", "Overlay_RoutineSkipped" },
        { "Routine action unavailable", "Overlay_RoutineActionUnavailable" },
        { "Routine failed", "Overlay_RoutineFailed" },
        { "No eligible routines", "Overlay_NoEligibleRoutines" },
        { "Application state unavailable", "Overlay_ApplicationStateUnavailable" },
        { "Application not running", "Overlay_ApplicationNotRunning" },
        { "Shortcut unavailable", "Overlay_ShortcutUnavailable" },
        { "Another app may be using it. Check your hotkey settings.", "Overlay_AnotherAppMayBeUsingItCheck" },
        { "Push-to-talk unavailable - check its hotkey", "Overlay_PushToTalkUnavailableCheckItsHotkey" },
        { "Mute change partially applied", "Overlay_MuteChangePartiallyApplied" },
        { "Could not change mute state", "Overlay_CouldNotChangeMuteState" },
        { "Check the device states and try again.", "Overlay_CheckTheDeviceStatesAndTryAgain" },
        { "Microphone muted", "Overlay_MicrophoneMuted" },
        { "Input muted", "Routine_MicrophoneMuted" },
        { "Input unmuted", "Routine_MicrophoneUnmuted" },
        { "Output muted", "Routine_OutputMuted" },
        { "Output unmuted", "Routine_OutputUnmuted" },
        { "Output muted", "Routine_OutputMuted" },
        { "Output unmuted", "Routine_OutputUnmuted" },
        { "Deafened", "Overlay_Deafened" },
        { "Undeafened", "Overlay_Undeafened" },
        { "Undeafen to toggle microphone mute.", "Overlay_UndeafenToToggleMicMute" },
        { "Push-to-talk", "Overlay_PushToTalk" },
        { "Push-to-talk off", "Overlay_PushToTalkOff" },
        { "Hold-to-mute", "Overlay_HoldToMute" },
        { "Hold-to-mute released", "Overlay_HoldToMuteReleased" },
        { "Microphone live", "Overlay_MicrophoneLive" },
        { "Previous microphone state restored", "Overlay_PreviousMicrophoneStateRestored" },
        { "Push-to-talk active", "Overlay_PushToTalkActive" },
        { "Disable push-to-talk to toggle microphone mute.", "Overlay_DisablePushToTalkToToggleMicMute" },
        { "Undeafen to toggle sound mute.", "Overlay_UndeafenToToggleSoundMute" },
        { "Check your configured input cycle", "Overlay_CheckYourConfiguredInputCycle" },
        { "Check your configured output cycle", "Overlay_CheckYourConfiguredOutputCycle" },
        { "Select an available monitor output or choose Default output.", "Overlay_SelectAnAvailableMonitorOutputOrChoose" },
        { "Connect a microphone and try again.", "Overlay_ConnectMicrophoneAndTryAgain" },
        { "Connect an output device and try again.", "Overlay_ConnectOutputDeviceAndTryAgain" },
        { "Windows denied access to this input device.", "Overlay_WindowsDeniedAccessToThisInputDevice" },
        { "Check the audio devices and try again.", "Overlay_CheckAudioDevicesAndTryAgain" },
    };

    [Theory]
    [MemberData(nameof(AllMappedOverlayLabels))]
    public void FindKey_MapsKnownOverlayLabelToExistingEnglishAndSpanishResource(string label, string expectedKey)
    {
        Assert.Equal(expectedKey, OverlayLabels.FindKey(label));
        string english = LocalizationService.English[expectedKey];
        string spanish = new LocalizationService("es")[expectedKey];
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.False(string.IsNullOrWhiteSpace(spanish));
        Assert.NotEqual("Text unavailable.", english);
        Assert.NotEqual(english, spanish);
    }

    [Fact]
    public void FindKey_ReturnsNullForUnknownOrUserSuppliedNames()
    {
        Assert.Null(OverlayLabels.FindKey(string.Empty));
        Assert.Null(OverlayLabels.FindKey("Speakers (Realtek High Definition Audio)"));
    }
}
