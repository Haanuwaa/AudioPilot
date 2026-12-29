using System.Text.Json;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class MidiIndicatorTests
{
    [Fact]
    public void IndicatorsAreOptInAndSurviveRoundTripAndCloning()
    {
        Assert.DoesNotContain("Indicators", JsonSerializer.Serialize(new MidiSettings()), StringComparison.Ordinal);
        MidiIndicator led = new("Desk", 16, 127, MidiIndicatorState.Routine, "id");
        var policy = new MidiSettings { Indicators = [led] };
        var clone = MidiSettings.Clone(policy);
        policy.Indicators.Clear();
        var copy = JsonSerializer.Deserialize<MidiSettings>(JsonSerializer.Serialize(clone));
        Assert.Equal(led, Assert.Single(copy!.Indicators!));
    }

    [Fact]
    public void InvalidAddressesAndDuplicateOwnersAreRejected()
    {
        MidiIndicator led = new("Desk", 1, 0, MidiIndicatorState.Deafen);
        MidiVolumeMapping mute = new() { Control = "Midi:Ch1:CC7", FeedbackPort = "desk ", MuteNote = 0 };
        Assert.True(MidiIndicator.ValidSet([led], []));
        Assert.False(MidiIndicator.ValidSet([led], [mute]));
        Assert.True(MidiIndicator.ValidSet([led with { Channel = 2 }], [mute]));
        Assert.False(MidiIndicator.ValidSet([led, led with { Port = " desk " }], []));
        Assert.False(MidiIndicator.ValidSet([led with { Note = 128 }], []));
        Assert.False(MidiIndicator.ValidSet([led with { Channel = 0 }], []));
        Assert.False(MidiIndicator.ValidSet([led with { State = MidiIndicatorState.Routine }], []));
        Assert.False(MidiIndicator.ValidSet([null!], []));
        Assert.False(MidiIndicator.ValidSet([.. Enumerable.Range(0, 33).Select(note => led with { Note = note })], []));
    }

    [Fact]
    public async Task OutputOnlyDoesNotReadEndpointsOrOpenInputsAndClearsTheLightWhenRemoved()
    {
        using var port = new TestPort();
        using var service = new MidiVolumeControlService(null, port)
        {
            OpenFeedback = _ => port,
            ReadIndicator = led => led.RoutineId == "active",
        };
        service.UpdateMappings([], [new("Desk", 1, 64, MidiIndicatorState.Routine, "active")]);
        await port.Lit.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(service.IsActive);
        service.UpdateMappings([], []);
        await port.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal([0x7f4090u, 0x4090u], port.Sent);
        Assert.Equal(0, port.EndpointReads);
    }

    private sealed class TestPort : IMidiVolumeTargetApplier, IMidiEndpointReader, IMidiFeedbackPort
    {
        public TaskCompletionSource Lit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<uint> Sent { get; } = [];
        public int EndpointReads { get; private set; }
        public bool Connect(long now) => true;
        public bool Changed(uint message) => Sent.Count == 0 || Sent[^1] != message;
        public bool Send(uint message)
        {
            Sent.Add(message);
            Lit.TrySetResult();
            return true;
        }

        public void Dispose() => Closed.TrySetResult();
        public MidiEndpointState? ReadEndpoint(bool playback)
        {
            EndpointReads++;
            return null;
        }
        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) =>
            throw new InvalidOperationException();
        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent) =>
            throw new InvalidOperationException();
    }
}
