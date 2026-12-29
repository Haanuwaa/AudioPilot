using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

/// <summary>Resolves and enforces optional per-device maximum output volume caps (1% to 100%).</summary>
public static class OutputVolumeCapPolicy
{
    public const decimal MinCapPercent = 1m;
    public const decimal MaxCapPercent = 100m;

    internal static bool IsSafeToUnmute(float level, decimal cap) =>
        level is >= 0 and <= 1 && level * 100f <= (float)cap + 0.001f;

    public static bool IsValidCap(decimal value) =>
        VolumePercent.IsValidLevel(value) && value >= MinCapPercent && value <= MaxCapPercent;

    public static decimal? NormalizeCap(decimal? value)
    {
        if (!value.HasValue)
        {
            return null;
        }

        decimal normalized = Math.Clamp(VolumePercent.NormalizeLevel(value.Value), MinCapPercent, MaxCapPercent);
        return normalized == decimal.Truncate(normalized) ? decimal.Truncate(normalized) : normalized;
    }

    public static bool TryParseCap(string? raw, out decimal? parsed)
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

        if (VolumePercent.TryParseLevel(trimmed, out decimal level) && IsValidCap(level))
        {
            parsed = level;
            return true;
        }

        parsed = null;
        return false;
    }

    public static float ClampPercent(float targetPercent, decimal? capPercent)
    {
        float max = capPercent.HasValue ? (float)NormalizeCap(capPercent.Value)!.Value : 100f;
        return Math.Clamp(targetPercent, 0f, max);
    }

    public static decimal ClampPercent(decimal targetPercent, decimal? capPercent)
    {
        decimal max = capPercent.HasValue ? NormalizeCap(capPercent.Value)!.Value : 100m;
        return Math.Clamp(targetPercent, 0m, max);
    }

    public static decimal? ResolveCap(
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
                    return NormalizeCap(candidate.MaxVolumePercent);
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
                return NormalizeCap(stableMatch.MaxVolumePercent);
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
                return NormalizeCap(nameMatch.MaxVolumePercent);
            }
        }

        return null;
    }

    public static decimal? ResolveCap(IReadOnlyList<CycleDevice>? outputCycleDevices, MMDevice? device)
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
        return ResolveCap(outputCycleDevices, deviceId, stableId, friendlyName);
    }
}
