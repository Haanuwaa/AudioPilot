using System.Buffers.Binary;

namespace AudioPilot.Tests.Helpers;

public sealed class AudioEndpointIdentityTests
{
    [Theory]
    [InlineData(@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_VID&00010075\7&1234", true)]
    [InlineData(@"BTHHFENUM\BthHFPAudio\8&5678", true)]
    [InlineData(@"BTHLE\Dev_aabbccddeeff\8&1234", true)]
    [InlineData(@"SWD\MMDEVAPI\BTHLEDEVICE_{00001800}\0001", true)]
    [InlineData(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0892\4&1234", false)]
    [InlineData(@"USB\VID_1234&PID_5678\MI_00", false)]
    [InlineData("", null)]
    [InlineData("UNKNOWN_BUS\\DEV_01", null)]
    public void ClassifyHardwarePathAsBluetooth_DistinguishesBluetoothAndWiredPaths(
        string hardwarePath,
        bool? expected)
    {
        Assert.Equal(expected, AudioEndpointIdentity.ClassifyHardwarePathAsBluetooth(hardwarePath));
    }

    [Fact]
    public void TryExtractChannelMaskFromWaveFormatBlob_ExtractsExtensibleMaskAndRejectsNonExtensible()
    {
        byte[] stereoExtensible = new byte[40];
        BinaryPrimitives.WriteUInt16LittleEndian(stereoExtensible.AsSpan(0, 2), 0xFFFE); // WAVE_FORMAT_EXTENSIBLE
        BinaryPrimitives.WriteUInt16LittleEndian(stereoExtensible.AsSpan(16, 2), 22);    // cbSize >= 22
        BinaryPrimitives.WriteUInt32LittleEndian(stereoExtensible.AsSpan(20, 4), 0x3F);  // 5.1 mask

        Assert.Equal(0x3Fu, AudioEndpointIdentity.TryExtractChannelMaskFromWaveFormatBlob(stereoExtensible));

        byte[] pcmBlob = new byte[40];
        BinaryPrimitives.WriteUInt16LittleEndian(pcmBlob.AsSpan(0, 2), 1); // WAVE_FORMAT_PCM
        Assert.Null(AudioEndpointIdentity.TryExtractChannelMaskFromWaveFormatBlob(pcmBlob));

        Assert.Null(AudioEndpointIdentity.TryExtractChannelMaskFromWaveFormatBlob(new byte[20]));
    }
}
