using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Hotkeys;
using BenchmarkDotNet.Attributes;

namespace AudioPilot.Benchmarks;

[MemoryDiagnoser]
public class InputHotPathBenchmarks : IDisposable
{
    private const int MidiBurstLength = 64;
    private const int HidBurstLength = 16;

    private List<SpecificAppHotkeys> _groups = null!;
    private MixBalanceSettings _pair = null!;

    private SyntheticMidiInputBackend _midiBackend = null!;
    private CountingMidiVolumeApplier _midiApplier = null!;
    private MidiVolumeControlService _midiService = null!;
    private uint[] _midiBurstMessages = null!;
    private uint[] _nextMidiBurstMessages = null!;

    private byte[][] _playStationReports = null!;
    private (PlayStationControllerKind Kind, bool IsBluetooth)[] _playStationReportSpecs = null!;
    private (ushort UsagePage, ushort Usage)[] _genericHidUsages = null!;

    [GlobalSetup]
    public void SetUp()
    {
        // Resolve both ends of a saved pair without charging group creation or touching audio devices.
        _groups = [.. Enumerable.Range(0, 32).Select(i => new SpecificAppHotkeys($"Group {i}",
            Members: [@$"C:\Apps\Music{i}.exe", @$"C:\Apps\Game{i}.exe"], GroupId: (i + 1).ToString("x32")))];
        _pair = new("id:" + _groups[0].GroupId, "id:" + _groups[^1].GroupId);

        _midiBackend = new SyntheticMidiInputBackend();
        _midiApplier = new CountingMidiVolumeApplier();
        _midiService = new MidiVolumeControlService(
            _midiBackend,
            _midiApplier,
            Logger.Instance,
            new FixedTimestampTimeProvider(),
            isSuspended: static () => false,
            isInputDesktopActive: static () => true);

        var mappings = new List<MidiVolumeMapping>(8)
        {
            new() { Id = "m1", Name = "Master", Enabled = true, Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MainOutput, Mode = MidiVolumeControlMode.Absolute, MinPercent = 0f, MaxPercent = 100f },
            new() { Id = "m2", Name = "Mic", Enabled = true, Control = "Midi:Ch1:CC1", TargetKind = MidiVolumeTargetKind.MainInput, Mode = MidiVolumeControlMode.Absolute, MinPercent = 5f, MaxPercent = 95f },
            new() { Id = "m3", Name = "Foreground", Enabled = true, Control = "Midi:Ch1:CC11", TargetKind = MidiVolumeTargetKind.ForegroundApp, Mode = MidiVolumeControlMode.RelativeTwosComplement, RelativeStepPercent = 2f },
            new() { Id = "m4", Name = "Discord", Enabled = true, Control = "Midi:Ch1:CC14", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "Discord.exe", Mode = MidiVolumeControlMode.Absolute },
            new() { Id = "m5", Name = "Spotify", Enabled = true, Control = "Midi:Ch1:CC15", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "Spotify.exe", Mode = MidiVolumeControlMode.Absolute },
            new() { Id = "m6", Name = "Browser", Enabled = true, Control = "Midi:Ch2:PitchBend", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "chrome.exe", Mode = MidiVolumeControlMode.Absolute },
            new() { Id = "m7", Name = "Game", Enabled = true, Control = "Midi:Any:CC74", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "game.exe", Mode = MidiVolumeControlMode.RelativeBinaryOffset, RelativeStepPercent = 1.5f },
            new() { Id = "m8", Name = "Voice", Enabled = true, Control = "Midi:Ch3:CC71", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "obs64.exe", Mode = MidiVolumeControlMode.RelativeSignBit, RelativeStepPercent = 2.5f },
        };
        _midiService.UpdateMappings(mappings);

        _midiBurstMessages = new uint[MidiBurstLength];
        for (int i = 0; i < MidiBurstLength; i++)
        {
            int val7 = (i * 3) & 0x7F;
            _midiBurstMessages[i] = (i & 7) switch
            {
                0 => PackControlChange(channel: 1, cc: 7, value: (byte)val7),
                1 => PackControlChange(channel: 1, cc: 7, value: (byte)(((i - 1) * 3) & 0x7F)), // duplicate value filtered by deadband
                2 => PackControlChange(channel: 1, cc: 11, value: (byte)((i & 8) == 0 ? 1 : 127)),
                3 => PackPitchBend(channel: 2, value14Bit: (i * 257) & 0x3FFF),
                4 => PackPitchBend(channel: 2, value14Bit: (((i - 1) * 257) + 1) & 0x3FFF), // tiny jitter filtered by deadband
                5 => PackControlChange(channel: 4, cc: 74, value: (byte)(64 + ((i & 8) == 0 ? 2 : -1))),
                6 => PackControlChange(channel: 3, cc: 71, value: (byte)((i & 8) == 0 ? 2 : 66)), // RelativeSignBit (+/-2)
                _ => PackControlChange(channel: 1, cc: 1, value: (byte)((i * 5) & 0x7F)),
            };
        }

        // Rotate by one complete control group so all three faders finish at a
        // different position on alternate invocations, outside the deadband.
        _nextMidiBurstMessages = [.. _midiBurstMessages[8..], .. _midiBurstMessages[..8]];

        _playStationReports = new byte[HidBurstLength][];
        _playStationReportSpecs = new (PlayStationControllerKind, bool)[HidBurstLength];
        for (int i = 0; i < HidBurstLength; i++)
        {
            int variant = i % 3;
            if (variant == 0)
            {
                // DualSense Edge USB 64-byte report (0x01)
                byte[] report = new byte[64];
                report[0] = 0x01;
                report[5] = (byte)(i % 2 == 0 ? 200 : 10);
                report[6] = (byte)(i % 2 == 1 ? 210 : 0);
                report[8] = (byte)((i & 0x07) | 0x20); // D-pad + Cross
                report[9] = 0x23; // L1 + R1 + Options
                report[10] = 0x55; // PS + MicMute + Fn1 + LeftPaddle
                _playStationReports[i] = report;
                _playStationReportSpecs[i] = (PlayStationControllerKind.DualSenseEdge, false);
            }
            else if (variant == 1)
            {
                // DualSense Bluetooth enhanced 78-byte report (0x31)
                byte[] report = new byte[78];
                report[0] = 0x31;
                report[6] = 180;
                report[7] = 0;
                report[9] = (byte)((i & 0x07) | 0x40); // D-pad + Circle
                report[10] = 0x03; // L1 + R1
                report[11] = 0x04; // MicMute
                _playStationReports[i] = report;
                _playStationReportSpecs[i] = (PlayStationControllerKind.DualSense, true);
            }
            else
            {
                // DualShock 4 Bluetooth enhanced 78-byte report (0x11)
                byte[] report = new byte[78];
                report[0] = 0x11;
                report[7] = (byte)((i & 0x07) | 0x80); // D-pad + Triangle
                report[8] = 0x10; // Share
                report[9] = 0x02; // Touchpad click
                report[10] = 200; // L2
                report[11] = 200; // R2
                _playStationReports[i] = report;
                _playStationReportSpecs[i] = (PlayStationControllerKind.DualShock4, true);
            }
        }

        _genericHidUsages =
        [
            (GenericHidGamepadReportParser.UsagePageButton, 1),
            (GenericHidGamepadReportParser.UsagePageButton, 5),
            (GenericHidGamepadReportParser.UsagePageButton, 15),
            (GenericHidGamepadReportParser.UsagePageButton, 18),
            (GenericHidGamepadReportParser.UsagePageConsumer, GenericHidGamepadReportParser.UsageConsumerAcHome),
            (GenericHidGamepadReportParser.UsagePageConsumer, GenericHidGamepadReportParser.UsageConsumerAcBack),
            (GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadUp),
            (GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadRight),
        ];
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _midiService?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public int ResolveMixBalanceGroups() =>
        _pair.TryResolve(_groups, out var left, out var right) ? left.Count + right.Count : 0;

    [Benchmark(OperationsPerInvoke = MidiBurstLength)]
    public int MidiCcFaderBurstCoalescing()
    {
        int before = _midiApplier.TotalWrites;
        uint[] messages = _midiBurstMessages;
        (_midiBurstMessages, _nextMidiBurstMessages) = (_nextMidiBurstMessages, messages);
        for (int i = 0; i < messages.Length; i++)
        {
            _midiBackend.Emit(0, messages[i]);
        }

        _midiService.FlushNowForTests();
        return _midiApplier.TotalWrites - before;
    }

    [Benchmark(OperationsPerInvoke = HidBurstLength)]
    public int PlayStationHidReportParse()
    {
        int mask = 0;
        for (int i = 0; i < _playStationReports.Length; i++)
        {
            var (kind, isBluetooth) = _playStationReportSpecs[i];
            if (PlayStationHidReportParser.TryParseReport(kind, isBluetooth, _playStationReports[i], out GamepadButtons buttons))
            {
                mask ^= (int)buttons;
            }
        }

        return mask;
    }

    [Benchmark(OperationsPerInvoke = HidBurstLength)]
    public int GenericHidGamepadDecode()
    {
        int acc = 0;
        for (int i = 0; i < HidBurstLength; i++)
        {
            var (page, usage) = _genericHidUsages[i & 7];
            acc ^= (int)GenericHidGamepadReportParser.MapButtonUsage(page, usage);
            acc ^= (int)GenericHidGamepadReportParser.DecodeHatSwitch((uint)(i % 9), 0, 7, 4);
            if (GenericHidGamepadReportParser.IsTriggerPressed((uint)(i * 17), 0, 255, 8))
            {
                acc++;
            }

            if (GenericHidGamepadReportParser.IsTriggerPressed(unchecked((uint)(-128 + (i * 16))), -128, 127, 8))
            {
                acc += 2;
            }
        }

        return acc;
    }

    internal static void ValidateCases()
    {
        using var benchmark = new InputHotPathBenchmarks();
        benchmark.SetUp();

        if (benchmark.ResolveMixBalanceGroups() != 4)
            throw new InvalidOperationException("Mix balance fixture failed to resolve both groups.");

        int firstMidiWrites = benchmark.MidiCcFaderBurstCoalescing();
        int secondMidiWrites = benchmark.MidiCcFaderBurstCoalescing();
        if (firstMidiWrites != 6 || secondMidiWrites != 6)
        {
            throw new InvalidOperationException(
                $"MIDI hot-path benchmark expected 6 coalesced writes per burst across repeated invokes, got {firstMidiWrites} and {secondMidiWrites}.");
        }

        if (!PlayStationHidReportParser.TryParseReport(
                PlayStationControllerKind.DualSenseEdge,
                isBluetooth: false,
                benchmark._playStationReports[0],
                out GamepadButtons edgeButtons)
            || (edgeButtons & (GamepadButtons.A | GamepadButtons.LB | GamepadButtons.RB | GamepadButtons.L4 | GamepadButtons.Mute))
                != (GamepadButtons.A | GamepadButtons.LB | GamepadButtons.RB | GamepadButtons.L4 | GamepadButtons.Mute))
        {
            throw new InvalidOperationException($"PlayStation HID benchmark fixture validation failed: {edgeButtons}.");
        }

        if (benchmark.PlayStationHidReportParse() == 0 || benchmark.GenericHidGamepadDecode() == 0)
        {
            throw new InvalidOperationException("HID gamepad hot-path benchmark fixture validation failed.");
        }
    }

    private static uint PackControlChange(byte channel, byte cc, byte value) =>
        (uint)((0xB0 | ((channel - 1) & 0x0F)) | (cc << 8) | (value << 16));

    private static uint PackPitchBend(byte channel, int value14Bit) =>
        (uint)((0xE0 | ((channel - 1) & 0x0F)) | ((value14Bit & 0x7F) << 8) | (((value14Bit >> 7) & 0x7F) << 16));

    private sealed class SyntheticMidiInputBackend : IMidiInputBackend
    {
        private bool _active;
        public MidiInputState State => _active ? MidiInputState.Running : MidiInputState.Idle;

        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed { add { } remove { } }

        public void Emit(int portId, uint rawMessage) => ShortMessageReceived?.Invoke(portId, rawMessage);
        public void SetActive(bool active) => _active = active;
        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() => _active ? (1, 0) : (0, 0);
        public void Dispose() { }
    }

    private sealed class CountingMidiVolumeApplier : IMidiVolumeTargetApplier
    {
        public int TotalWrites { get; private set; }

        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) => TotalWrites++;

        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent) => TotalWrites++;
    }

    private sealed class FixedTimestampTimeProvider : TimeProvider
    {
        private static readonly ITimer NoopTimer = new InertTimer();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => NoopTimer;

        private sealed class InertTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
