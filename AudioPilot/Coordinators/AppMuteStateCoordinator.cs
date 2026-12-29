using AudioPilot.Logging;

namespace AudioPilot.Coordinators
{
    internal readonly record struct MuteStateChangePlan(
        bool DeviceMuteMicrophone,
        bool DeviceMutePlayback,
        bool NewDeafen,
        bool NewMuteInput,
        bool NewMuteOutput,
        LogLevel LogLevel,
        string LogMessage,
        IReadOnlyList<string> PropertyNamesToNotify);

    internal static class AppMuteStateCoordinator
    {
        public static MuteStateChangePlan ResolveDeafenChange(bool value)
        {
            return new MuteStateChangePlan(
                DeviceMuteMicrophone: value,
                DeviceMutePlayback: value,
                NewDeafen: value,
                NewMuteInput: false,
                NewMuteOutput: false,
                LogLevel: LogLevel.Info,
                LogMessage: value
                    ? "Deafen requested for all default inputs and outputs"
                    : "Releasing mute changes owned by Deafen",
                PropertyNamesToNotify: [nameof(ViewModels.AppViewModel.MuteInput), nameof(ViewModels.AppViewModel.MuteOutput), nameof(ViewModels.AppViewModel.Deafen)]);
        }

        public static MuteStateChangePlan ResolveMuteInputChange(bool value, bool deafenValue, bool currentMuteOutput)
        {
            return new MuteStateChangePlan(
                DeviceMuteMicrophone: value || deafenValue,
                DeviceMutePlayback: currentMuteOutput || deafenValue,
                NewDeafen: deafenValue,
                NewMuteInput: value,
                NewMuteOutput: currentMuteOutput,
                LogLevel: LogLevel.Trace,
                LogMessage: $"Microphone mute changed to {value}",
                PropertyNamesToNotify: [nameof(ViewModels.AppViewModel.MuteInput)]);
        }

        public static MuteStateChangePlan ResolveMuteOutputChange(bool value, bool deafenValue, bool currentMuteInput)
        {
            return new MuteStateChangePlan(
                DeviceMuteMicrophone: currentMuteInput || deafenValue,
                DeviceMutePlayback: value || deafenValue,
                NewDeafen: deafenValue,
                NewMuteInput: currentMuteInput,
                NewMuteOutput: value,
                LogLevel: LogLevel.Trace,
                LogMessage: $"Playback mute changed to {value}",
                PropertyNamesToNotify: [nameof(ViewModels.AppViewModel.MuteOutput)]);
        }
    }
}
