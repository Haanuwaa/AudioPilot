using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

/// <summary>Shared endpoint volume reads, writes, and step policy; callers retain device ownership.</summary>
internal static class EndpointVolumeOperations
{
    internal static float ComputeSteppedVolumePercent(float currentPercent, decimal stepPercent, bool increase, decimal? maxVolumePercent = null)
    {
        float max = maxVolumePercent.HasValue ? (float)OutputVolumeCapPolicy.NormalizeCap(maxVolumePercent.Value)!.Value : 100f;
        float normalizedCurrent = Math.Clamp(currentPercent, 0f, 100f);
        float normalizedStep = (float)VolumePercent.NormalizeStep(stepPercent);
        float delta = increase ? normalizedStep : -normalizedStep;
        return Math.Clamp(normalizedCurrent + delta, 0f, max);
    }

    internal static (float PreviousPercent, float Percent, bool Muted) StepEndpointVolume(AudioEndpointVolume endpointVolume, decimal stepPercent, bool increase, decimal? maxVolumePercent = null, int? stereoBalancePercent = null, uint? physicalSpeakerMask = null)
    {
        float previousPercent = Math.Clamp(endpointVolume.MasterVolumeLevelScalar * 100f, 0f, 100f);
        float targetPercent = ComputeSteppedVolumePercent(previousPercent, stepPercent, increase, maxVolumePercent);
        bool wasMuted = endpointVolume.Mute;
        OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(endpointVolume, targetPercent / 100f, stereoBalancePercent, physicalSpeakerMask);
        bool muted = endpointVolume.Mute;
        if (wasMuted && !muted)
        {
            endpointVolume.Mute = true;
            muted = true;
        }
        return (previousPercent, Math.Clamp(endpointVolume.MasterVolumeLevelScalar * 100f, 0f, 100f), muted);
    }

    internal static bool TryGetEndpointVolumeState(Logger logger, MMDevice? device, string reason, out float currentPercent, out bool muted)
    {
        currentPercent = 0f;
        muted = false;

        if (device == null)
        {
            return false;
        }

        if (!AudioDeviceHelper.TryGetEndpointVolume(logger, device, out var endpointVolume, reason))
        {
            return false;
        }

        currentPercent = Math.Clamp(endpointVolume.MasterVolumeLevelScalar * 100f, 0f, 100f);
        muted = endpointVolume.Mute;
        return true;
    }

    internal static bool TryApplyEndpointVolume(Logger logger, MMDevice? device, float targetPercent, string reason, bool muteAtZero, bool unmuteAboveZero, out float appliedPercent, decimal? maxVolumePercent = null, int? stereoBalancePercent = null)
    {
        appliedPercent = 0f;
        if (device == null)
        {
            return false;
        }

        if (!AudioDeviceHelper.TryGetEndpointVolume(logger, device, out var endpointVolume, reason))
        {
            return false;
        }

        uint? speakerMask = stereoBalancePercent is int bal && bal != 0 ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device) : null;
        bool applied = TryApplyEndpointVolume(endpointVolume, targetPercent, muteAtZero, unmuteAboveZero, out appliedPercent, maxVolumePercent, stereoBalancePercent, speakerMask);

        return applied;
    }

    internal static bool TryApplyEndpointVolume(AudioEndpointVolume endpointVolume, float targetPercent, bool muteAtZero, bool unmuteAboveZero, out float appliedPercent, decimal? maxVolumePercent = null, int? stereoBalancePercent = null, uint? physicalSpeakerMask = null)
    {
        bool? previousMute = !muteAtZero && !unmuteAboveZero ? endpointVolume.Mute : null;
        appliedPercent = OutputVolumeCapPolicy.ClampPercent(targetPercent, maxVolumePercent);
        OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(endpointVolume, appliedPercent / 100f, stereoBalancePercent, physicalSpeakerMask);
        if (previousMute.HasValue && endpointVolume.Mute != previousMute.Value)
            endpointVolume.Mute = previousMute.Value;

        if (muteAtZero && appliedPercent <= 0f)
        {
            endpointVolume.Mute = true;
        }
        else if (unmuteAboveZero && appliedPercent > 0f)
        {
            endpointVolume.Mute = false;
        }

        return true;
    }
}
