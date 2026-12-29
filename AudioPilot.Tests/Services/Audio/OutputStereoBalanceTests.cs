using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class OutputStereoBalanceTests
{
    [Theory]
    [InlineData(0.8f, 0, 0.8f, 0.8f)]
    [InlineData(0.8f, -25, 0.8f, 0.6f)]
    [InlineData(0.8f, -100, 0.8f, 0f)]
    [InlineData(0.8f, 50, 0.4f, 0.8f)]
    [InlineData(0.8f, 100, 0f, 0.8f)]
    [InlineData(0f, -50, 0f, 0f)]
    [InlineData(1.2f, 25, 0.75f, 1f)]
    public void ComputeChannelScalars_PreservesMasterAsStrongerChannel(float master, int balance, float expectedLeft, float expectedRight)
    {
        (float left, float right) = OutputStereoBalancePolicy.ComputeChannelScalars(master, balance);

        Assert.Equal(expectedLeft, left, precision: 4);
        Assert.Equal(expectedRight, right, precision: 4);
        Assert.Equal(Math.Clamp(master, 0f, 1f), Math.Max(left, right), precision: 4);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, null)]
    [InlineData(-25, -25)]
    [InlineData(40, 40)]
    [InlineData(-150, -100)]
    [InlineData(200, 100)]
    public void NormalizeBalance_NormalizesZeroToNullAndClampsRange(int? input, int? expected)
    {
        Assert.Equal(expected, OutputStereoBalancePolicy.NormalizeBalance(input));
    }

    [Theory]
    [InlineData("", true, null)]
    [InlineData("0", true, null)]
    [InlineData("-35", true, -35)]
    [InlineData("+20%", true, 20)]
    [InlineData("100", true, 100)]
    [InlineData("-100", true, -100)]
    [InlineData("101", false, null)]
    [InlineData("-101", false, null)]
    [InlineData("12.5", false, null)]
    [InlineData("left", false, null)]
    public void TryParseBalance_ValidatesIntegerRange(string raw, bool expectedOk, int? expectedValue)
    {
        bool ok = OutputStereoBalancePolicy.TryParseBalance(raw, out int? parsed);

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedValue, parsed);
    }

    [Fact]
    public void ResolveBalance_DoesNotLeakAcrossDuplicateDeviceNames()
    {
        List<CycleDevice> cycle =
        [
            new CycleDevice { Id = "dev-1", Name = "USB Audio", StereoBalancePercent = -30 },
            new CycleDevice { Id = "dev-2", Name = "USB Audio", StereoBalancePercent = null },
        ];

        Assert.Equal(-30, OutputStereoBalancePolicy.ResolveBalance(cycle, "dev-1", deviceName: "USB Audio"));
        Assert.Null(OutputStereoBalancePolicy.ResolveBalance(cycle, "dev-2", deviceName: "USB Audio"));
        Assert.Null(OutputStereoBalancePolicy.ResolveBalance(cycle, "dev-unknown", deviceName: "USB Audio"));

        // Distinct non-empty StableIds must not fall back to name-matching another device.
        List<CycleDevice> singleWithStableId =
        [
            new CycleDevice { Id = "dev-1", StableId = "stable-a", Name = "USB Audio", MaxVolumePercent = 40m, StereoBalancePercent = -30 },
        ];
        Assert.Null(OutputStereoBalancePolicy.ResolveBalance(singleWithStableId, "dev-2", stableId: "stable-b", deviceName: "USB Audio"));
        Assert.Null(OutputVolumeCapPolicy.ResolveCap(singleWithStableId, "dev-2", stableId: "stable-b", deviceName: "USB Audio"));
    }

    [Fact]
    public void ResolveBalance_MatchesByUniqueStableIdOrUniqueNameWhenIdChanges()
    {
        List<CycleDevice> cycle =
        [
            new CycleDevice { Id = "old-id", StableId = "stable-iem", Name = "IEMs", StereoBalancePercent = 18 },
        ];

        Assert.Equal(18, OutputStereoBalancePolicy.ResolveBalance(cycle, "new-id", stableId: "stable-iem", deviceName: "Other Name"));
        Assert.Equal(18, OutputStereoBalancePolicy.ResolveBalance(cycle, "new-id", stableId: null, deviceName: "IEMs"));
    }

    [Fact]
    public void CycleDevice_FormatDisplayName_FormatsCapAndStereoBalanceInEnglishAndSpanish()
    {
        var en = new LocalizationService("en");
        var es = new LocalizationService("es");

        var balanceOnly = new CycleDevice { Id = "out-1", Name = "Headphones", DisplayOrder = 1, StereoBalancePercent = -25 };
        Assert.Equal("1. Headphones (L 25%)", balanceOnly.FormatDisplayName(en));
        Assert.Equal("1. Headphones (I 25%)", balanceOnly.FormatDisplayName(es));

        var both = new CycleDevice { Id = "out-2", Name = "IEMs", DisplayOrder = 2, MaxVolumePercent = 40m, StereoBalancePercent = 15 };
        Assert.Equal("2. IEMs (Max 40%, R 15%)", both.FormatDisplayName(en));
        Assert.Equal("2. IEMs (Máx. 40%, D 15%)", both.FormatDisplayName(es));

        var centered = new CycleDevice { Id = "out-3", Name = "Speakers", DisplayOrder = 3, StereoBalancePercent = 0 };
        Assert.Equal("3. Speakers", centered.FormatDisplayName(en));
    }

    [Fact]
    public void ValidationAndSerialization_EnforcesStereoBalanceBoundsAndOmitsCenteredValue()
    {
        var validSettings = new Settings();
        validSettings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "out-1", Name = "Headphones", StereoBalancePercent = 0 });
        validSettings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "out-2", Name = "IEMs", StereoBalancePercent = -20 });

        SettingsValidationService.Normalize(validSettings);
        Assert.Null(validSettings.DeviceSwitching.Output.CycleDevices[0].StereoBalancePercent);
        Assert.Equal(-20, validSettings.DeviceSwitching.Output.CycleDevices[1].StereoBalancePercent);

        string json = JsonSerializer.Serialize(validSettings, SettingsJson.Options);
        Assert.Contains("\"StereoBalancePercent\": -20", json, StringComparison.Ordinal);

        SettingsCommitValidationResult validCommit = SettingsCommitValidator.Validate(validSettings);
        Assert.False(validCommit.HasBlockingIssues);

        var invalidOutput = new Settings();
        invalidOutput.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "out-1", Name = "Headphones", StereoBalancePercent = 120 });
        SettingsValidationService.Normalize(invalidOutput);
        SettingsCommitValidationResult invalidOutputResult = SettingsCommitValidator.Validate(invalidOutput);
        Assert.True(invalidOutputResult.HasBlockingIssues);
        Assert.Contains(invalidOutputResult.BlockingMessages, static m => m.Contains("stereo balance", StringComparison.OrdinalIgnoreCase));

        var invalidInput = new Settings();
        invalidInput.DeviceSwitching.Input.CycleDevices.Add(new CycleDevice { Id = "in-1", Name = "Mic", StereoBalancePercent = -10 });
        SettingsValidationService.Normalize(invalidInput);
        SettingsCommitValidationResult invalidInputResult = SettingsCommitValidator.Validate(invalidInput);
        Assert.True(invalidInputResult.HasBlockingIssues);
        Assert.Contains(invalidInputResult.BlockingMessages, static m => m.Contains("StereoBalancePercent", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CycleHelpers_PreserveAndCompareStereoBalance()
    {
        var saved = new CycleDevice { Id = "out-1", Name = "Headphones", StableId = "s1", MaxVolumePercent = 60m, StereoBalancePercent = -15 };
        var updated = saved.Clone();
        updated.StereoBalancePercent = 15;

        Assert.False(AppSettingsWorkflowCoordinator.AreCycleListsEquivalent([saved], [updated]));

        CycleDevice reconciled = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
            saved,
            [new CycleDevice { Id = "out-1-new", Name = "Headphones", StableId = "s1" }]);
        Assert.Equal(-15, reconciled.StereoBalancePercent);
        Assert.Equal(60m, reconciled.MaxVolumePercent);
    }

    [Fact]
    public void ResolveChannelLayout_AndComputeChannelScalars_SupportSurroundMasksAndRejectMono()
    {
        // Mono (1-channel) is unsupported.
        Assert.Empty(OutputStereoBalancePolicy.ResolveChannelLayout(1));
        Assert.Empty(OutputStereoBalancePolicy.ResolveChannelLayout(1, physicalSpeakerMask: 0x4u));
        Assert.Equal(OutputBalanceSupport.Mono, OutputStereoBalancePolicy.EvaluateBalanceSupport(1));
        Assert.Equal(OutputBalanceSupport.Unknown, OutputStereoBalancePolicy.EvaluateBalanceSupport(0));

        // 2-channel stereo.
        Assert.Equal(
            [BalanceChannelSide.Left, BalanceChannelSide.Right],
            OutputStereoBalancePolicy.ResolveChannelLayout(2));
        Assert.Equal(OutputBalanceSupport.Supported, OutputStereoBalancePolicy.EvaluateBalanceSupport(2));

        // Explicit two-channel masks take priority over the stereo fallback.
        Assert.Equal(OutputBalanceSupport.UnsupportedChannelLayout, OutputStereoBalancePolicy.EvaluateBalanceSupport(2, 0xCu));
        Assert.Equal([BalanceChannelSide.Right, BalanceChannelSide.Left], OutputStereoBalancePolicy.ResolveChannelLayout(2, 0x12u));
        Assert.Equal(OutputStereoBalancePolicy.ResolveChannelLayout(2), OutputStereoBalancePolicy.ResolveChannelLayout(2, 0x3u));
        Assert.Equal(OutputStereoBalancePolicy.ResolveChannelLayout(2), OutputStereoBalancePolicy.ResolveChannelLayout(2, 0x3Fu));

        // Standard 5.1 (FL, FR, FC, LFE, BL, BR) and 7.1 (FL, FR, FC, LFE, BL, BR, SL, SR) fallbacks.
        ImmutableArray<BalanceChannelSide> surround51 = OutputStereoBalancePolicy.ResolveChannelLayout(6);
        Assert.Equal(
            [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center, BalanceChannelSide.Center, BalanceChannelSide.Left, BalanceChannelSide.Right],
            surround51);
        float[] scalars51 = OutputStereoBalancePolicy.ComputeChannelScalarsForLayout(0.8f, 50, surround51.AsSpan());
        Assert.Equal(0.4f, scalars51[0], 4); // FL attenuated
        Assert.Equal(0.8f, scalars51[1], 4); // FR at master
        Assert.Equal(0.8f, scalars51[2], 4); // FC preserved
        Assert.Equal(0.8f, scalars51[3], 4); // LFE preserved
        Assert.Equal(0.4f, scalars51[4], 4); // BL attenuated
        Assert.Equal(0.8f, scalars51[5], 4); // BR at master

        // Explicit PKEY_AudioEndpoint_PhysicalSpeakers bitmask for 7.1 (0x63F = FL|FR|FC|LFE|BL|BR|SL|SR).
        ImmutableArray<BalanceChannelSide> mask71 = OutputStereoBalancePolicy.ResolveChannelLayout(8, physicalSpeakerMask: 0x063Fu);
        Assert.Equal(
            [
                BalanceChannelSide.Left, BalanceChannelSide.Right,
                BalanceChannelSide.Center, BalanceChannelSide.Center,
                BalanceChannelSide.Left, BalanceChannelSide.Right,
                BalanceChannelSide.Left, BalanceChannelSide.Right,
            ],
            mask71);

        // Explicit 4-channel 3.1 mask (FL|FR|FC|LFE = 0xF) keeps Center/LFE unattenuated instead of falling back to 4.0 quad.
        Assert.Equal(
            [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center, BalanceChannelSide.Center],
            OutputStereoBalancePolicy.ResolveChannelLayout(4, physicalSpeakerMask: 0x0000000Fu));

        // Explicit 3-channel (2.1), 5-channel (5.0), and 10-channel (7.1.2) masks.
        Assert.Equal(
            [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center],
            OutputStereoBalancePolicy.ResolveChannelLayout(3, physicalSpeakerMask: 0x0000000Bu));
        Assert.Equal(
            [BalanceChannelSide.Left, BalanceChannelSide.Right, BalanceChannelSide.Center, BalanceChannelSide.Left, BalanceChannelSide.Right],
            OutputStereoBalancePolicy.ResolveChannelLayout(5, physicalSpeakerMask: 0x00000037u));
        Assert.Equal(OutputBalanceSupport.Supported, OutputStereoBalancePolicy.EvaluateBalanceSupport(5, physicalSpeakerMask: 0x00000037u));
        Assert.Equal(
            [
                BalanceChannelSide.Left, BalanceChannelSide.Right,
                BalanceChannelSide.Center, BalanceChannelSide.Center,
                BalanceChannelSide.Left, BalanceChannelSide.Right,
                BalanceChannelSide.Left, BalanceChannelSide.Right,
                BalanceChannelSide.Left, BalanceChannelSide.Right,
            ],
            OutputStereoBalancePolicy.ResolveChannelLayout(10, physicalSpeakerMask: 0x0000563Fu));

        // Explicit 4-channel mask with only Center/LFE/BC/TC (no L/R speakers) returns empty rather than falling back to Quad.
        Assert.Empty(OutputStereoBalancePolicy.ResolveChannelLayout(4, physicalSpeakerMask: 0x0000090Cu));
        Assert.Equal(OutputBalanceSupport.UnsupportedChannelLayout, OutputStereoBalancePolicy.EvaluateBalanceSupport(4, physicalSpeakerMask: 0x0000090Cu));

        // Mismatched PopCount mask falls back cleanly to standard 5.1 layout.
        Assert.Equal(surround51, OutputStereoBalancePolicy.ResolveChannelLayout(6, physicalSpeakerMask: 0x3u));

        // Centered balance (0%) restores every channel equally to master.
        float[] recentered = OutputStereoBalancePolicy.ComputeChannelScalarsForLayout(0.6f, 0, mask71.AsSpan());
        Assert.All(recentered, value => Assert.Equal(0.6f, value, 4));

        // Unmapped exotic channel count without a valid mask returns empty safely.
        Assert.Empty(OutputStereoBalancePolicy.ResolveChannelLayout(5));
        Assert.Equal(OutputBalanceSupport.UnsupportedChannelLayout, OutputStereoBalancePolicy.EvaluateBalanceSupport(5));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void FailedMasterWritePreservesMuteEvenWhenDriverChangedTheLevel(bool muted, bool step)
    {
        var (endpoint, proxy) = CreateFakeEndpointVolume([.3f, .3f], muted, driverClearsMute: true);
        proxy.FailAfterMasterWrite = true;
        if (step) Assert.Throws<COMException>(() => EndpointVolumeOperations.StepEndpointVolume(endpoint, 10, true));
        else Assert.Throws<COMException>(() => EndpointVolumeOperations.TryApplyEndpointVolume(endpoint, 40, false, false, out _));
        Assert.Equal(.4f, proxy.Channels[0], 5);
        Assert.Equal(muted, proxy.Muted);
    }

    [Fact]
    public void ApplyMasterVolumeWithBalance_OrdersIncreasingWritesFirst_PropagatesContext_AndRestoresMuteOnException()
    {
        var contextGuid = Guid.NewGuid();
        (AudioEndpointVolume endpoint, MultiChannelEndpointProxy proxy) = CreateFakeEndpointVolume([0.4f, 0.8f], muted: true, driverClearsMute: true);
        endpoint.NotificationGuid = contextGuid;

        // Flip balance from right-heavy to left-heavy at 0.8 master: Left rises 0.4 -> 0.8 BEFORE Right drops 0.8 -> 0.4.
        OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(endpoint, 0.8f, stereoBalancePercent: -50);

        Assert.Equal(2, proxy.ChannelWrites.Count);
        Assert.Equal((0, 0.8f, contextGuid), proxy.ChannelWrites[0]);
        Assert.Equal((1, 0.4f, contextGuid), proxy.ChannelWrites[1]);
        Assert.True(proxy.Muted);
        Assert.Equal(Guid.Empty, endpoint.Channels[0].NotificationGuid);
        Assert.Equal(Guid.Empty, endpoint.Channels[1].NotificationGuid);

        // Mid-write COM exception must STILL restore mute and channel NotificationGuids in finally.
        (AudioEndpointVolume throwingEndpoint, MultiChannelEndpointProxy throwingProxy) = CreateFakeEndpointVolume([0.2f, 0.2f], muted: true, driverClearsMute: true);
        throwingEndpoint.NotificationGuid = contextGuid;
        throwingProxy.ThrowOnChannelWriteIndex = 1;

        Assert.Throws<COMException>(() => OutputStereoBalancePolicy.ApplyMasterVolumeWithBalance(throwingEndpoint, 0.8f, stereoBalancePercent: -25));
        Assert.True(throwingProxy.Muted);
        Assert.Equal(Guid.Empty, throwingEndpoint.Channels[0].NotificationGuid);
        Assert.Equal(Guid.Empty, throwingEndpoint.Channels[1].NotificationGuid);
    }

    [Fact]
    public void TryApplyStereoBalance_WritesTrueSilenceAtZero_AndKeeps51CenterLfeAtMaster()
    {
        // Channel slightly above 0 (within epsilon) must still be zeroed when target master is 0.
        (AudioEndpointVolume silentEndpoint, MultiChannelEndpointProxy silentProxy) = CreateFakeEndpointVolume([0.0003f, 0.0003f]);
        bool appliedZero = OutputStereoBalancePolicy.TryApplyStereoBalance(silentEndpoint, balancePercent: -50, targetMasterScalar: 0f);
        Assert.True(appliedZero);
        Assert.Equal(0f, silentProxy.Channels[0], 6);
        Assert.Equal(0f, silentProxy.Channels[1], 6);

        // 5.1 surround keeps Center (2) and LFE (3) at 0.8 while attenuating Left channels (0, 4) to 0.4.
        (AudioEndpointVolume surroundEndpoint, MultiChannelEndpointProxy surroundProxy) = CreateFakeEndpointVolume([0.8f, 0.8f, 0.8f, 0.8f, 0.8f, 0.8f]);
        bool appliedSurround = OutputStereoBalancePolicy.TryApplyStereoBalance(surroundEndpoint, balancePercent: 50, targetMasterScalar: 0.8f, physicalSpeakerMask: 0x3Fu);
        Assert.True(appliedSurround);
        Assert.Equal(0.4f, surroundProxy.Channels[0], 4);
        Assert.Equal(0.8f, surroundProxy.Channels[1], 4);
        Assert.Equal(0.8f, surroundProxy.Channels[2], 4);
        Assert.Equal(0.8f, surroundProxy.Channels[3], 4);
        Assert.Equal(0.4f, surroundProxy.Channels[4], 4);
        Assert.Equal(0.8f, surroundProxy.Channels[5], 4);
    }

    [Fact]
    public void VolumeCapAndBalanceValidationWarnings_RedactDeviceNamesIncludingApostrophes()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices =
        [
            new() { Id = "out-1", Name = "Arman's AirPods Pro", MaxVolumePercent = 150m, StereoBalancePercent = 200 },
        ];
        settings.DeviceSwitching.Input.CycleDevices =
        [
            new() { Id = "in-1", Name = "Arman's Blue Yeti", MaxVolumePercent = 80m, StereoBalancePercent = -10 },
        ];

        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(
            settings,
            settings.DeviceSwitching.Output.CycleDevices,
            settings.DeviceSwitching.Input.CycleDevices);
        Assert.Equal(4, diagnostics.Warnings.Count);

        foreach (SettingsDiagnostic warning in diagnostics.Warnings)
        {
            string redacted = AudioPilot.Cli.CliOutputFormatter.RedactDiagnosticText(warning.Message, redactOutput: true);
            Assert.DoesNotContain("Arman", redacted, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AirPods", redacted, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Blue Yeti", redacted, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("device[", redacted, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ListManagerProjection_FormatsOutputCapAndBalanceBadges_AndDetectsPolicyChangesInRowEquality()
    {
        var en = new LocalizationService("en");
        var es = new LocalizationService("es");
        var device = new CycleDevice { Id = "out-1", Name = "Headphones", MaxVolumePercent = 80m, StereoBalancePercent = -25 };
        var inventory = new ListManagerDeviceInventory(
            Active: [new CycleDevice { Id = "out-1", Name = "Headphones" }],
            Defaults: new Dictionary<Role, string>(),
            UnreadableRoles: []);

        ListManagerRow before = Assert.Single(ListManagerProjection.BuildDeviceRows([device], inventory));
        Assert.Equal("1. Headphones (Max 80%, L 25%)", before.TitlePresentation(en));
        Assert.Equal("1. Headphones (Máx. 80%, I 25%)", before.TitlePresentation(es));

        device.StereoBalancePercent = 15;
        ListManagerRow after = Assert.Single(ListManagerProjection.BuildDeviceRows([device], inventory));
        Assert.NotEqual(before, after);
        Assert.Equal("1. Headphones (Max 80%, R 15%)", after.TitlePresentation(en));
        Assert.Equal("1. Headphones (Máx. 80%, D 15%)", after.TitlePresentation(es));
    }

    private static (AudioEndpointVolume Endpoint, MultiChannelEndpointProxy Proxy) CreateFakeEndpointVolume(
        float[] initialChannels,
        bool muted = false,
        bool driverClearsMute = false)
    {
        var endpoint = (AudioEndpointVolume)RuntimeHelpers.GetUninitializedObject(typeof(AudioEndpointVolume));
        FieldInfo nativeField = typeof(AudioEndpointVolume).GetField("audioEndPointVolume", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var proxy = (MultiChannelEndpointProxy)DispatchProxy.Create(nativeField.FieldType, typeof(MultiChannelEndpointProxy));
        proxy.Channels = [.. initialChannels];
        proxy.Muted = muted;
        proxy.DriverClearsMute = driverClearsMute;
        nativeField.SetValue(endpoint, proxy);

        // Wire AudioEndpointVolumeChannels backed by the same proxy.
        ConstructorInfo channelsCtor = typeof(AudioEndpointVolumeChannels).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)[0];
        var channels = (AudioEndpointVolumeChannels)channelsCtor.Invoke([proxy]);
        FieldInfo channelsField = typeof(AudioEndpointVolume)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(static field => field.FieldType == typeof(AudioEndpointVolumeChannels));
        channelsField.SetValue(endpoint, channels);
        return (endpoint, proxy);
    }

    public class MultiChannelEndpointProxy : DispatchProxy
    {
        public float[] Channels = [0.5f, 0.5f];
        public bool Muted;
        public bool DriverClearsMute;
        public bool FailAfterMasterWrite;
        public int? ThrowOnChannelWriteIndex;
        public List<(int Channel, float Level, Guid Context)> ChannelWrites { get; } = [];

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "GetChannelCount":
                    args![0] = Channels.Length;
                    break;
                case "GetChannelVolumeLevelScalar":
                    args![1] = Channels[(int)(uint)args[0]!];
                    break;
                case "SetChannelVolumeLevelScalar":
                    {
                        int index = (int)(uint)args![0]!;
                        float level = (float)args[1]!;
                        Guid context = args.Length > 2 && args[2] is Guid g ? g : Guid.Empty;
                        if (DriverClearsMute) Muted = false;
                        if (ThrowOnChannelWriteIndex == index)
                        {
                            throw new COMException("Simulated channel write failure");
                        }

                        Channels[index] = level;
                        ChannelWrites.Add((index, level, context));
                        break;
                    }
                case "GetMasterVolumeLevelScalar":
                    args![0] = Channels.Length > 0 ? Channels.Max() : 0f;
                    break;
                case "SetMasterVolumeLevelScalar":
                    {
                        float master = (float)args![0]!;
                        for (int i = 0; i < Channels.Length; i++) Channels[i] = master;
                        if (DriverClearsMute) Muted = false;
                        if (FailAfterMasterWrite) throw new COMException("Master write failed");
                        break;
                    }
                case "GetMute":
                    args![0] = Muted;
                    break;
                case "SetMute":
                    Muted = (bool)args![0]!;
                    break;
                default:
                    throw new InvalidOperationException(targetMethod?.Name);
            }

            return 0;
        }
    }
}
