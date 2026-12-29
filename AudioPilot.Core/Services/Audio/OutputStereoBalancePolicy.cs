using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

/// <summary>Classifies an endpoint audio channel for L/R balance attenuation.</summary>
public enum BalanceChannelSide
{
    Center = 0,
    Left = 1,
    Right = 2,
}

/// <summary>Describes whether an active playback endpoint supports L/R balance adjustment.</summary>
public enum OutputBalanceSupport
{
    Unknown = 0,
    Supported = 1,
    Mono = 2,
    UnsupportedChannelLayout = 3,
}

/// <summary>Resolves and applies optional per-device L/R balance (-100 left to +100 right) for stereo and multi-channel (4.0/5.1/7.1) playback endpoints.</summary>
public static class OutputStereoBalancePolicy
{
    public const int MinBalancePercent = -100;
    public const int MaxBalancePercent = 100;
    private const float ChannelEpsilon = 0.0005f;

    // Standard WAVEFORMATEXTENSIBLE speaker position masks (KsMedia.h).
    private const uint LeftSpeakerMask =
        0x00000001u // SPEAKER_FRONT_LEFT
        | 0x00000010u // SPEAKER_BACK_LEFT
        | 0x00000040u // SPEAKER_FRONT_LEFT_OF_CENTER
        | 0x00000200u // SPEAKER_SIDE_LEFT
        | 0x00001000u // SPEAKER_TOP_FRONT_LEFT
        | 0x00008000u; // SPEAKER_TOP_BACK_LEFT

    private const uint RightSpeakerMask =
        0x00000002u // SPEAKER_FRONT_RIGHT
        | 0x00000020u // SPEAKER_BACK_RIGHT
        | 0x00000080u // SPEAKER_FRONT_RIGHT_OF_CENTER
        | 0x00000400u // SPEAKER_SIDE_RIGHT
        | 0x00004000u // SPEAKER_TOP_FRONT_RIGHT
        | 0x00020000u; // SPEAKER_TOP_BACK_RIGHT

    private static readonly ImmutableArray<BalanceChannelSide> StereoLayout = [BalanceChannelSide.Left, BalanceChannelSide.Right];
    private static readonly ImmutableArray<BalanceChannelSide> QuadLayout = [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Left, BalanceChannelSide.Right];
    private static readonly ImmutableArray<BalanceChannelSide> Surround51Layout = [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center, BalanceChannelSide.Center, BalanceChannelSide.Left, BalanceChannelSide.Right];
    private static readonly ImmutableArray<BalanceChannelSide> Surround71Layout = [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center, BalanceChannelSide.Center, BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Left, BalanceChannelSide.Right];

    public static bool IsValidBalance(int value) =>
        value >= MinBalancePercent && value <= MaxBalancePercent;

    public static int? NormalizeBalance(int? value)
    {
        if (!value.HasValue || value.Value == 0)
        {
            return null;
        }

        return Math.Clamp(value.Value, MinBalancePercent, MaxBalancePercent);
    }

    public static bool TryParseBalance(string? raw, out int? parsed)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            parsed = null;
            return true;
        }

        string trimmed = raw.Trim();
        if (trimmed.EndsWith('%'))
        {
            trimmed = trimmed[..^1].Trim();
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && IsValidBalance(value))
        {
            parsed = value == 0 ? null : value;
            return true;
        }

        parsed = null;
        return false;
    }

    /// <summary>
    /// Computes stereo Left/Right scalar levels from a master scalar (0..1) and balance (-100..+100).
    /// The stronger channel always equals <paramref name="masterScalar"/> so master volume caps remain exact.
    /// </summary>
    public static (float Left, float Right) ComputeChannelScalars(float masterScalar, int balancePercent)
    {
        float master = Math.Clamp(masterScalar, 0f, 1f);
        int balance = Math.Clamp(balancePercent, MinBalancePercent, MaxBalancePercent);
        if (balance < 0)
        {
            float right = master * (1f + (balance / 100f));
            return (master, Math.Clamp(right, 0f, 1f));
        }

        if (balance > 0)
        {
            float left = master * (1f - (balance / 100f));
            return (Math.Clamp(left, 0f, 1f), master);
        }

        return (master, master);
    }

    /// <summary>
    /// Resolves Left/Right/Center side classification for each endpoint channel index.
    /// Supports 2-channel stereo, explicit Windows <c>PKEY_AudioEndpoint_PhysicalSpeakers</c> bitmasks,
    /// and standard 4.0 / 5.1 / 7.1 speaker layouts. Returns empty for mono (1-channel) or unmapped layouts.
    /// </summary>
    public static ImmutableArray<BalanceChannelSide> ResolveChannelLayout(int channelCount, uint? physicalSpeakerMask = null)
    {
        if (channelCount <= 1)
        {
            return [];
        }

        if (physicalSpeakerMask is uint mask && mask != 0 && BitOperations.PopCount(mask) == channelCount)
        {
            // A two-channel mask may describe center + LFE, or even a right channel first.
            if (mask == 0x3u) return StereoLayout;
            if (mask == 0x33u) return QuadLayout;
            if (mask is 0x3Fu or 0x60Fu) return Surround51Layout;
            if (mask is 0x63Fu or 0xFFu) return Surround71Layout;

            var layout = new BalanceChannelSide[channelCount];
            int index = 0;
            bool hasLeft = false;
            bool hasRight = false;
            for (int bit = 0; bit < 32 && index < channelCount; bit++)
            {
                uint speakerBit = 1u << bit;
                if ((mask & speakerBit) == 0)
                {
                    continue;
                }

                if ((speakerBit & LeftSpeakerMask) != 0)
                {
                    layout[index] = BalanceChannelSide.Left;
                    hasLeft = true;
                }
                else if ((speakerBit & RightSpeakerMask) != 0)
                {
                    layout[index] = BalanceChannelSide.Right;
                    hasRight = true;
                }
                else
                {
                    layout[index] = BalanceChannelSide.Center;
                }

                index++;
            }

            return hasLeft && hasRight ? ImmutableCollectionsMarshal.AsImmutableArray(layout) : [];
        }

        return channelCount switch
        {
            2 => StereoLayout,
            4 => QuadLayout,
            6 => Surround51Layout,
            8 => Surround71Layout,
            _ => [],
        };
    }

    public static OutputBalanceSupport EvaluateBalanceSupport(int channelCount, uint? physicalSpeakerMask = null)
    {
        if (channelCount <= 0)
        {
            return OutputBalanceSupport.Unknown;
        }

        if (channelCount == 1)
        {
            return OutputBalanceSupport.Mono;
        }

        return ResolveChannelLayout(channelCount, physicalSpeakerMask).IsEmpty
            ? OutputBalanceSupport.UnsupportedChannelLayout
            : OutputBalanceSupport.Supported;
    }

    /// <summary>
    /// Computes target per-channel scalar levels for a resolved stereo or multi-channel layout.
    /// Center/LFE channels stay at <paramref name="masterScalar"/> while Left/Right channel groups attenuate cleanly.
    /// </summary>
    public static float[] ComputeChannelScalarsForLayout(float masterScalar, int balancePercent, ReadOnlySpan<BalanceChannelSide> layout)
    {
        if (layout.IsEmpty)
        {
            return [];
        }

        float master = Math.Clamp(masterScalar, 0f, 1f);
        (float left, float right) = ComputeChannelScalars(master, balancePercent);
        float[] targets = new float[layout.Length];
        for (int i = 0; i < layout.Length; i++)
        {
            targets[i] = layout[i] switch
            {
                BalanceChannelSide.Left => left,
                BalanceChannelSide.Right => right,
                _ => master,
            };
        }

        return targets;
    }

    /// <summary>
    /// Applies a master volume scalar together with optional L/R balance without first writing an
    /// unbalanced master scalar on supported stereo/surround endpoints (avoiding transient blasts on the attenuated ear).
    /// Propagates <see cref="AudioEndpointVolume.NotificationGuid"/> to channel writes so caller event
    /// contexts remain intact.
    /// </summary>
    internal static void ApplyMasterVolumeWithBalance(
        AudioEndpointVolume endpointVolume,
        float targetMasterScalar,
        int? stereoBalancePercent,
        uint? physicalSpeakerMask = null, bool? wasMuted = null)
    {
        ArgumentNullException.ThrowIfNull(endpointVolume);

        float master = Math.Clamp(targetMasterScalar, 0f, 1f);
        if (stereoBalancePercent is int balance && balance != 0
            && TryGetChannelLayout(endpointVolume, physicalSpeakerMask, out ImmutableArray<BalanceChannelSide> layout))
        {
            float[] targets = ComputeChannelScalarsForLayout(master, balance, layout.AsSpan());
            WriteChannelsSafely(endpointVolume, targets, wasMuted: wasMuted);
            return;
        }

        // Some drivers clear mute on a level write, even when the setter throws.
        bool protectMute = wasMuted ?? endpointVolume.Mute;
        try { endpointVolume.MasterVolumeLevelScalar = master; }
        finally { if (protectMute) EnsureMuted(endpointVolume); }
    }

    private static void EnsureMuted(AudioEndpointVolume volume)
    {
        if (volume.Mute) return;
        volume.Mute = true;
        if (!volume.Mute) throw new InvalidOperationException("Endpoint did not retain mute after a level change.");
    }

    internal static bool TryApplyStereoBalance(
        AudioEndpointVolume endpointVolume,
        int balancePercent,
        float? targetMasterScalar = null,
        uint? physicalSpeakerMask = null)
    {
        ArgumentNullException.ThrowIfNull(endpointVolume);

        if (!TryGetChannelLayout(endpointVolume, physicalSpeakerMask, out ImmutableArray<BalanceChannelSide> layout))
        {
            return false;
        }

        float master = Math.Clamp(targetMasterScalar ?? endpointVolume.MasterVolumeLevelScalar, 0f, 1f);
        float[] targets = ComputeChannelScalarsForLayout(master, balancePercent, layout.AsSpan());

        var currentScalars = new float[targets.Length];
        bool anyDiff = false;
        for (int i = 0; i < targets.Length; i++)
        {
            float current = endpointVolume.Channels[i].VolumeLevelScalar;
            currentScalars[i] = current;
            if (NeedsChannelWrite(current, targets[i]))
            {
                anyDiff = true;
            }
        }

        if (!anyDiff)
        {
            return false;
        }

        WriteChannelsSafely(endpointVolume, targets, currentScalars);
        return true;
    }

    private static bool NeedsChannelWrite(float current, float target) =>
        Math.Abs(current - target) > ChannelEpsilon || (target == 0f && current > 0f);

    private static bool TryGetChannelLayout(
        AudioEndpointVolume endpointVolume,
        uint? physicalSpeakerMask,
        out ImmutableArray<BalanceChannelSide> layout)
    {
        layout = [];
        int channelCount;
        try
        {
            channelCount = endpointVolume.Channels.Count;
            if (channelCount >= 2)
            {
                // NAudio caches the AudioEndpointVolumeChannel[] array at construction time;
                // probe the highest index to avoid IndexOutOfRangeException if format channels grew.
                _ = endpointVolume.Channels[channelCount - 1];
            }
        }
        catch
        {
            return false;
        }

        layout = ResolveChannelLayout(channelCount, physicalSpeakerMask);
        return layout.Length == channelCount && layout.Length >= 2;
    }

    private static void WriteChannelsSafely(
        AudioEndpointVolume endpointVolume,
        ReadOnlySpan<float> targets,
        float[]? existingScalars = null, bool? wasMuted = null)
    {
        bool protectMute = wasMuted ?? endpointVolume.Mute;
        Guid notificationGuid = endpointVolume.NotificationGuid;
        var channels = new AudioEndpointVolumeChannel[targets.Length];
        var previousGuids = new Guid[targets.Length];
        float[] currentScalars = existingScalars != null && existingScalars.Length == targets.Length
            ? existingScalars
            : new float[targets.Length];

        for (int i = 0; i < targets.Length; i++)
        {
            AudioEndpointVolumeChannel ch = endpointVolume.Channels[i];
            channels[i] = ch;
            previousGuids[i] = ch.NotificationGuid;
            if (existingScalars == null)
            {
                currentScalars[i] = ch.VolumeLevelScalar;
            }
        }

        try
        {
            if (notificationGuid != Guid.Empty)
            {
                for (int i = 0; i < channels.Length; i++)
                {
                    channels[i].NotificationGuid = notificationGuid;
                }
            }

            // Write increasing channels before decreasing channels so max(channels) never dips below
            // the target master mid-update while no channel ever exceeds its target scalar.
            for (int i = 0; i < channels.Length; i++)
            {
                if (targets[i] > currentScalars[i] + ChannelEpsilon)
                {
                    channels[i].VolumeLevelScalar = targets[i];
                }
            }

            for (int i = 0; i < channels.Length; i++)
            {
                if (targets[i] < currentScalars[i] - ChannelEpsilon
                    || (targets[i] == 0f && currentScalars[i] > 0f))
                {
                    channels[i].VolumeLevelScalar = targets[i];
                }
            }
        }
        finally
        {
            if (notificationGuid != Guid.Empty)
            {
                for (int i = 0; i < channels.Length; i++)
                {
                    channels[i].NotificationGuid = previousGuids[i];
                }
            }

            if (protectMute) EnsureMuted(endpointVolume);
        }
    }

    public static int? ResolveBalance(
        IReadOnlyList<CycleDevice>? outputCycleDevices,
        string? deviceId,
        string? stableId = null,
        string? deviceName = null)
    {
        if (outputCycleDevices == null || outputCycleDevices.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            for (int i = 0; i < outputCycleDevices.Count; i++)
            {
                CycleDevice candidate = outputCycleDevices[i];
                if (candidate != null
                    && string.Equals(candidate.Id, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    return NormalizeBalance(candidate.StereoBalancePercent);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(stableId))
        {
            CycleDevice? stableMatch = null;
            for (int i = 0; i < outputCycleDevices.Count; i++)
            {
                CycleDevice candidate = outputCycleDevices[i];
                if (candidate != null
                    && !string.IsNullOrWhiteSpace(candidate.StableId)
                    && string.Equals(candidate.StableId, stableId, StringComparison.Ordinal))
                {
                    if (stableMatch != null)
                    {
                        stableMatch = null;
                        break;
                    }

                    stableMatch = candidate;
                }
            }

            if (stableMatch != null)
            {
                return NormalizeBalance(stableMatch.StereoBalancePercent);
            }
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            string trimmedName = deviceName.Trim();
            CycleDevice? nameMatch = null;
            for (int i = 0; i < outputCycleDevices.Count; i++)
            {
                CycleDevice candidate = outputCycleDevices[i];
                if (candidate != null
                    && !string.IsNullOrWhiteSpace(candidate.Name)
                    && string.Equals(candidate.Name.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(stableId)
                        || string.IsNullOrWhiteSpace(candidate.StableId)
                        || string.Equals(candidate.StableId, stableId, StringComparison.Ordinal)))
                {
                    if (nameMatch != null)
                    {
                        nameMatch = null;
                        break;
                    }

                    nameMatch = candidate;
                }
            }

            if (nameMatch != null)
            {
                return NormalizeBalance(nameMatch.StereoBalancePercent);
            }
        }

        return null;
    }

    public static int? ResolveBalance(IReadOnlyList<CycleDevice>? outputCycleDevices, MMDevice? device)
    {
        if (device == null || outputCycleDevices == null || outputCycleDevices.Count == 0)
        {
            return null;
        }

        string? deviceId = null;
        string? stableId = null;
        string? friendlyName = null;
        try { deviceId = device.ID; } catch { }
        try { stableId = AudioEndpointIdentity.TryGetStableId(device); } catch { }
        try { friendlyName = device.FriendlyName; } catch { }
        return ResolveBalance(outputCycleDevices, deviceId, stableId, friendlyName);
    }
}
