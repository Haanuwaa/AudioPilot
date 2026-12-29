using AudioPilot.Models;

namespace AudioPilot.Services.Obs;

internal enum ObsStatus
{
    Disabled, Closed, Connecting, Connected, Unavailable,
    AuthenticationFailed, MultipleInstances, Incompatible, Error, SessionInvalidated,
}

internal sealed record ObsSnapshot(ObsStatus Status, bool Streaming = false, bool Recording = false,
    bool Paused = false, bool Reconnecting = false)
{
    internal bool ProcessExitConfirmed { get; init; }
    internal bool CanRetryOnWake => Status is not (ObsStatus.SessionInvalidated or ObsStatus.AuthenticationFailed or ObsStatus.Incompatible);

    internal string? StatusKey => Status switch
    {
        ObsStatus.Disabled => null,
        ObsStatus.Closed => "Obs_Closed",
        ObsStatus.Connecting => "Picker_Connecting",
        ObsStatus.Connected => "Obs_Connected",
        ObsStatus.Unavailable => "Obs_Unavailable",
        ObsStatus.AuthenticationFailed => "Obs_AuthenticationFailed",
        ObsStatus.MultipleInstances => "Obs_MultipleInstances",
        ObsStatus.Incompatible => "Obs_Incompatible",
        ObsStatus.SessionInvalidated => "Obs_SessionInvalidated",
        _ => "Obs_Error",
    };

    // Loss of the observer is not evidence that an output stopped. Only a
    // known process exit or an explicit disconnect ends the claim offline.
    internal bool? IsActive(ObsActivity? activity) => Status switch
    {
        ObsStatus.Closed or ObsStatus.Disabled => false,
        ObsStatus.SessionInvalidated when ProcessExitConfirmed => false,
        ObsStatus.Connected => activity switch
        {
            ObsActivity.Streaming => Streaming,
            ObsActivity.Recording => Recording,
            ObsActivity.Either => Streaming || Recording,
            _ => null,
        },
        _ => null,
    };

    internal bool? Meets(ObsRequirement requirement) => Status != ObsStatus.Connected ? null : requirement switch
    {
        ObsRequirement.Streaming => Streaming,
        ObsRequirement.Recording => Recording,
        ObsRequirement.Either => Streaming || Recording,
        ObsRequirement.Idle => !Streaming && !Recording,
        ObsRequirement.NotStreaming => !Streaming,
        ObsRequirement.NotRecording => !Recording,
        _ => null,
    };
}
