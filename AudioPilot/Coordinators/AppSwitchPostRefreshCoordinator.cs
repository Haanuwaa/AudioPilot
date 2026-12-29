using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Coordinators
{
    internal readonly record struct SwitchPostRefreshInput(
        string OperationId,
        bool IsWindowVisible,
        bool IsCleaningUp);

    internal readonly record struct MuteFlagUpdateResult(
        bool NewDeafen,
        bool NewMuteOutput,
        bool NewMuteInput,
        bool AnyChanged);

    internal static class AppSwitchPostRefreshCoordinator
    {
        /// <summary>
        /// Runs the output-switch post-refresh sequence, skipping mixer work when the window is hidden but still
        /// refreshing device cache and mute state while the app remains active.
        /// </summary>
        public static async Task ExecuteOutputPostSwitchRefreshAsync(
            SwitchPostRefreshInput input,
            Action refreshDeviceCache,
            Func<Task> updateMuteFlagsAsync,
            Func<Task> refreshMixerAsync,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested || input.IsCleaningUp)
            {
                return;
            }

            refreshDeviceCache();
            await updateMuteFlagsAsync();

            if (input.IsWindowVisible)
            {
                await refreshMixerAsync();
                return;
            }

            logger.Debug("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.OutputSwitchPost} | opId={input.OperationId} action=skip-mixer-refresh reason=window-hidden");
        }

        /// <summary>
        /// Recomputes the deafen, mute-output, and mute-input flags from the underlying playback and microphone mute
        /// state after a switch refresh.
        /// </summary>
        public static MuteFlagUpdateResult ResolveMuteFlagUpdate(
            bool? isPlaybackMuted,
            bool? isMicMuted,
            bool currentDeafen,
            bool currentMuteOutput,
            bool currentMuteInput)
        {
            // Missing endpoints have no new observation. Deafen represents both effective mutes,
            // even if only one endpoint is still readable when the other is unmuted.
            bool playback = isPlaybackMuted ?? (currentDeafen || currentMuteOutput);
            bool microphone = isMicMuted ?? (currentDeafen || currentMuteInput);
            bool newDeafen = currentDeafen && playback && microphone;
            bool newMuteOutput = !newDeafen && playback;
            bool newMuteInput = !newDeafen && microphone;
            bool anyChanged =
                currentDeafen != newDeafen ||
                currentMuteOutput != newMuteOutput ||
                currentMuteInput != newMuteInput;

            return new MuteFlagUpdateResult(newDeafen, newMuteOutput, newMuteInput, anyChanged);
        }
    }
}
