using NAudio.CoreAudioApi;

namespace AudioPilot.Helpers;

internal static class AudioEndpointIdentity
{
    /// <summary>Reads the optional Windows 11 24H2 stable ID without changing its opaque, case-sensitive value.</summary>
    internal static string? TryGetStableId(MMDevice device)
    {
        try
        {
            var key = new PropertyKey(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 12);
            return device.Properties.Contains(key) && device.Properties[key].Value is string id && id.Length > 0 ? id : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static Guid? TryGetContainerId(string endpointId)
    {
        if (string.IsNullOrEmpty(endpointId)) return null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using MMDevice device = enumerator.GetDevice(endpointId);
            var key = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
            return device.Properties.Contains(key) && device.Properties[key].Value is Guid id && id != Guid.Empty ? id : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly PropertyKey ControllerDeviceIdKey = new(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 2);
    private static readonly PropertyKey DeviceParentKey = new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 8);
    private static readonly PropertyKey AudioEngineDeviceFormatKey = new(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);
    private const ushort WaveFormatExtensibleTag = 0xFFFE;

    /// <summary>
    /// Inspects Core Audio endpoint PnP hardware properties to determine whether an endpoint is backed by
    /// Bluetooth Classic or Bluetooth LE Audio, independent of Windows display language or user renaming.
    /// Returns <see langword="null"/> when the endpoint cannot be queried or has no decisive hardware signal.
    /// </summary>
    internal static bool? TryIsBluetoothEndpoint(string? endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using MMDevice device = enumerator.GetDevice(endpointId);
            if (TryReadStringProperty(device, ControllerDeviceIdKey) is { } controllerId
                && ClassifyHardwarePathAsBluetooth(controllerId) is bool controllerResult)
            {
                return controllerResult;
            }

            if (TryReadStringProperty(device, DeviceParentKey) is { } parentId
                && ClassifyHardwarePathAsBluetooth(parentId) is bool parentResult)
            {
                return parentResult;
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static bool? ClassifyHardwarePathAsBluetooth(string? hardwarePath)
    {
        if (string.IsNullOrWhiteSpace(hardwarePath)) return null;

        if (hardwarePath.Contains("bthenum", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("bthhfenum", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("bthle", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("bthavrcp", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("bluetooth", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (hardwarePath.Contains("hdaudio", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("usb\\", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("usb#", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("pci\\", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("pci#", StringComparison.OrdinalIgnoreCase)
            || hardwarePath.Contains("inteldisplay", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return null;
    }

    /// <summary>
    /// Reads <c>PKEY_AudioEndpoint_PhysicalSpeakers</c>, falling back to <c>WAVEFORMATEXTENSIBLE.dwChannelMask</c>
    /// from <c>PKEY_AudioEngine_DeviceFormat</c> when drivers leave the physical speaker mask unset.
    /// </summary>
    internal static uint? TryGetPhysicalSpeakerMask(MMDevice? device)
    {
        if (device == null) return null;
        try
        {
            if (device.Properties.Contains(PropertyKeys.PKEY_AudioEndpoint_PhysicalSpeakers))
            {
                object? value = device.Properties[PropertyKeys.PKEY_AudioEndpoint_PhysicalSpeakers].Value;
                uint? physicalMask = value switch
                {
                    uint mask when mask != 0 => mask,
                    int signedMask when signedMask != 0 => unchecked((uint)signedMask),
                    _ => null,
                };
                if (physicalMask.HasValue)
                {
                    return physicalMask;
                }
            }

            if (device.Properties.Contains(AudioEngineDeviceFormatKey)
                && device.Properties[AudioEngineDeviceFormatKey].Value is byte[] formatBlob)
            {
                return TryExtractChannelMaskFromWaveFormatBlob(formatBlob);
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static uint? TryExtractChannelMaskFromWaveFormatBlob(ReadOnlySpan<byte> blob)
    {
        // WAVEFORMATEXTENSIBLE: wFormatTag (0..1), nChannels (2..3), ..., cbSize (16..17), wValidBitsPerSample (18..19), dwChannelMask (20..23)
        if (blob.Length < 24)
        {
            return null;
        }

        ushort formatTag = BitConverter.ToUInt16(blob[..2]);
        ushort cbSize = BitConverter.ToUInt16(blob.Slice(16, 2));
        if (formatTag != WaveFormatExtensibleTag || cbSize < 22)
        {
            return null;
        }

        uint channelMask = BitConverter.ToUInt32(blob.Slice(20, 4));
        return channelMask != 0 ? channelMask : null;
    }

    private static string? TryReadStringProperty(MMDevice device, PropertyKey key)
    {
        try
        {
            return device.Properties.Contains(key) && device.Properties[key].Value is string s && s.Length > 0 ? s : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
