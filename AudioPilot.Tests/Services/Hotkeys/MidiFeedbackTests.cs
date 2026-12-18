using System.Text.Json;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class MidiFeedbackTests
{
    [Fact]
    public void ReversedRangePitchBendAndLedUseExplicitChannels()
    {
        var cc = new MidiContinuousControl(MidiContinuousKind.ControlChange, 16, 7);
        var pitch = new MidiContinuousControl(MidiContinuousKind.PitchBend, 1, 0);
        Assert.Equal((127, 0x7f07bfu), MidiFeedbackMessages.Volume(cc, 80, 20, 10));
        Assert.Equal((0, 0x07bfu), MidiFeedbackMessages.Volume(cc, 80, 20, 99));
        Assert.Equal((8192, 0x4000e0u), MidiFeedbackMessages.Volume(pitch, 0, 100, 50));
        Assert.Equal((16383, 0x7f7fe0u), MidiFeedbackMessages.Volume(pitch, 0, 100, 100));
        Assert.Equal(0x7f2191u, MidiFeedbackMessages.Led(2, 33, true));
        Assert.Equal(0x002191u, MidiFeedbackMessages.Led(2, 33, false));
    }

    [Fact]
    public void PickupWaitsForCrossingAndRearmsOnDeviceOrExternalChange()
    {
        var state = new MidiPickup();
        Assert.False(state.Accept(true, 30, 24, 400));
        state.Observe(new("A", 50, false), 410);
        Assert.False(state.Accept(true, 30, 24, 415));
        Assert.True(state.Accept(true, 68, 54, 420));
        state.Observe(new("A", 54, false), 480);
        Assert.True(state.Accept(true, 80, 63, 490));
        state.Observe(new("A", 12, true), 800);
        Assert.False(state.Accept(true, 88, 69, 810));
        Assert.True(state.Accept(true, 15, 12, 820));
        state.Observe(new("B", 88, false), 835);
        Assert.False(state.Accept(true, 18, 14, 840));
        state.Observe(null, 850);
        Assert.False(state.Accept(true, 99, 78, 860));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExternalChangeWithinWriteGraceRearmsPickupEvenWithoutAnotherChange(bool repeatRead)
    {
        var state = new MidiPickup();
        state.Observe(new("A", 50, false), 0);
        Assert.True(state.Accept(true, 64, 50, 10));
        state.Observe(new("A", 12, false), 100);
        if (repeatRead) state.Observe(new("A", 12, false), 400);
        Assert.False(state.Accept(true, 83, 65, 410));
        Assert.True(state.Accept(true, 14, 11, 420));
    }

    [Fact]
    public void SlowReadbackOfOwnMovementKeepsPickupLatched()
    {
        var state = new MidiPickup();
        state.Observe(new("A", 50, false), 0);
        Assert.True(state.Accept(true, 64, 50, 10));
        Assert.True(state.Accept(true, 83, 65, 20));
        state.Observe(new("A", 50, false), 100);
        state.Observe(new("A", 65.2f, false), 260);
        Assert.True(state.Accept(true, 100, 79, 270));
    }

    [Fact]
    public void ReturningToAppliedLevelBeforeFlushCancelsPendingExcursion()
    {
        using var time = new ManualTimeProvider();
        using var fader = new TestFader();
        using var service = new MidiVolumeControlService(fader, fader, timeProvider: time);
        service.UpdateMappings([new() { Control = "Midi:Ch1:CC7" }]);
        fader.Move(64);
        time.Advance(MidiVolumeControlService.FlushInterval);
        float initial = Assert.Single(fader.Writes);

        fader.Move(127);
        fader.Move(64);
        time.Advance(MidiVolumeControlService.FlushInterval);
        Assert.Equal(initial, Assert.Single(fader.Writes));

        fader.Move(0);
        time.Advance(MidiVolumeControlService.FlushInterval);
        Assert.Equal([initial, 0f], fader.Writes);
    }

    [Fact]
    public void ReturningToAppliedLevelDuringFlushQueuesCorrection()
    {
        using var time = new ManualTimeProvider();
        using var fader = new TestFader();
        using var service = new MidiVolumeControlService(fader, fader, timeProvider: time);
        service.UpdateMappings([new() { Control = "Midi:Ch1:CC7" }]);
        fader.Move(64);
        time.Advance(MidiVolumeControlService.FlushInterval);
        float initial = Assert.Single(fader.Writes);
        fader.DuringWrite = () => fader.Move(64);
        fader.Move(127);
        time.Advance(MidiVolumeControlService.FlushInterval);
        fader.DuringWrite = null;
        time.Advance(MidiVolumeControlService.FlushInterval);
        Assert.Equal([initial, 100f, initial], fader.Writes);
    }

    private sealed class TestFader : IMidiInputBackend, IMidiVolumeTargetApplier
    {
        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed;
        public List<float> Writes { get; } = [];
        public Action? DuringWrite { get; set; }
        public void Move(byte value) => ShortMessageReceived?.Invoke(1, 0x07b0u | ((uint)value << 16));
        public MidiInputState State { get; private set; }
        public void SetActive(bool active) => State = active ? MidiInputState.Running : MidiInputState.Idle;
        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() => (1, 0);
        public void Dispose() => PortClosed?.Invoke(1);
        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent)
        {
            Writes.Add(percent);
            DuringWrite?.Invoke();
        }
        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent) =>
            throw new InvalidOperationException();
    }

    [Fact]
    public void DelayedOrInvalidReadsDisarmPickup()
    {
        var pickup = new MidiPickup();
        pickup.Observe(new("a", 40, false), 0);
        Assert.True(pickup.Accept(true, 51, 40, 10));
        Assert.False(pickup.Accept(true, 60, 47, 520));
        pickup.Observe(new("a", 40, false), 530);
        Assert.False(pickup.Accept(true, 75, 59, 540));
        Assert.True(pickup.Accept(true, 51, 40, 550));
        pickup.Observe(new("a", float.NaN, false), 560);
        Assert.False(pickup.Accept(true, 51, 40, 570));
    }

    [Fact]
    public void OneMissingEndpointCannotBlockTheOther()
    {
        var reader = new PartiallyAvailableReader();
        Assert.False(MidiFeedbackMessages.TryRead(reader, true, out var playback));
        Assert.Null(playback);
        Assert.True(MidiFeedbackMessages.TryRead(reader, false, out var capture));
        Assert.Equal(34, capture?.Level);
    }

    private sealed class PartiallyAvailableReader : IMidiEndpointReader
    {
        public MidiEndpointState? ReadEndpoint(bool playback) => playback
            ? throw new InvalidOperationException("Unplugged")
            : new MidiEndpointState("input", 34, false);
    }

    [Fact]
    public void EchoSuppressionOnlyAppliesToRecentIdenticalMessages()
    {
        var state = new MidiPickup();
        state.Sent(80, 500);
        Assert.False(state.Accept(false, 80, 63, 515));
        Assert.True(state.Accept(false, 78, 62, 516));
        Assert.True(state.Accept(false, 80, 63, 701));
    }

    [Fact]
    public void OutputMessagesCannotBeOwnedByTwoTargets()
    {
        MidiVolumeMapping a = new() { Control = "Midi:Ch1:CC7", FeedbackPort = "Desk", MuteNote = 9 };
        var b = a.Clone();
        b.TargetKind = MidiVolumeTargetKind.DefaultInput;
        b.FeedbackPort = "desk ";
        Assert.True(a.ConflictsWithFeedback(b));
        b.Control = "Midi:Ch1:CC8";
        Assert.True(a.ConflictsWithFeedback(b));
        b.MuteNote = 8;
        Assert.False(a.ConflictsWithFeedback(b));
        b.Control = a.Control;
        b.Enabled = false;
        Assert.False(a.ConflictsWithFeedback(b));
    }

    [Theory]
    [InlineData("Midi:Any:CC1", 0, false)]
    [InlineData("Midi:Ch1:CC120", 0, false)]
    [InlineData("Midi:Ch1:CC2", -1, false)]
    [InlineData("Midi:Ch1:CC2", 128, false)]
    [InlineData("Midi:Ch1:CC2", 127, true)]
    [InlineData("Midi:Ch2:PitchBend", null, true)]
    public void ValidatesAndClonesFeedback(string control, int? note, bool expected)
    {
        MidiVolumeMapping model = new() { Control = control, SoftTakeover = true, FeedbackPort = "Controller", MuteNote = note };
        Assert.Equal(expected, model.ValidFeedback());
        Assert.Equal(JsonSerializer.Serialize(model), JsonSerializer.Serialize(model.Clone()));
        model.TargetKind = MidiVolumeTargetKind.ForegroundApp;
        Assert.False(model.ValidFeedback());
        model.TargetKind = MidiVolumeTargetKind.MasterOutput;
        model.Mode = MidiVolumeControlMode.RelativeBinaryOffset;
        Assert.False(model.ValidFeedback());
    }
}
