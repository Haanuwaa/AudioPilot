using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineInputMonitoringServiceTests
{
    [Fact]
    public void Apply_WhenAlreadyInTargetState_IsSuccessfulNoOpWithoutCapture()
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-noop.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Headphones"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, enable: true, captureRestore: true, "test-noop");

        Assert.True(result.Success);
        Assert.False(result.Changed);
        Assert.Null(result.Change);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public void EnablingDefaultOutputClearsAndRestoresAnAlreadyActivePinnedTarget()
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-follow-default.log");
        var mic = new FakeAudioEndpointInfo("follow-default-input", "Mic");
        var output = new FakeAudioEndpointInfo("headphones", "Headphones");
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = mic, DefaultPlaybackEndpoint = output };
        resolver.RecordingEndpointsById[mic.Id] = mic;
        resolver.PlaybackEndpointsById[output.Id] = output;
        var reader = new QueueInputListenPropertyReader();
        // Even when today's default matches the pinned device, the stored preference must change.
        foreach (string? target in new string?[] { output.Id, null, null, output.Id })
        {
            reader.ListenEnabledResults.Enqueue((true, true, null));
            reader.RenderTargetResults.Enqueue((true, target, null));
        }
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        var result = RoutineInputMonitoringService.Apply(audio, logger.Logger, true, true, "default", () => ("", "", null));
        using var change = result.Change;
        Assert.True(result.Success);
        Assert.True(result.Changed);
        Assert.NotNull(change);
        Assert.Equal(1, writer.Calls);
        Assert.True(writer.LastEnabled);
        Assert.Null(writer.LastRenderDeviceId);
        change.Restore();
        Assert.Equal(2, writer.Calls);
        Assert.True(writer.LastEnabled);
        Assert.Equal(output.Id, writer.LastRenderDeviceId);
    }

    [Fact]
    public void Apply_WhenSetFails_ReturnsFailureDetailAndNoChange()
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-fail.log");
        var resolver = new FakeInputListenAudioDeviceResolver();
        var reader = new QueueInputListenPropertyReader();
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, enable: true, captureRestore: true, "test-fail");

        Assert.False(result.Success);
        Assert.False(result.Changed);
        Assert.Null(result.Change);
        Assert.Contains("Input monitoring could not be changed", result.FailureDetail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("disconnected-output")]
    [InlineData("output-1")]
    public void ApplyAndRestore_RestoresOriginalStateWhenUnchangedExternally(string? savedOutput)
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-restore.log");
        var input = new FakeAudioEndpointInfo("input-1", "Microphone");
        var output = new FakeAudioEndpointInfo("output-1", "Headphones");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = output,
        };
        resolver.RecordingEndpointsById["input-1"] = input;
        resolver.PlaybackEndpointsById["output-1"] = output;
        var reader = new QueueInputListenPropertyReader();
        // Initial read -> disabled (original = false)
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, savedOutput, null));
        // Verification read after enabling -> enabled
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output-1", null));
        // Restore check read -> still enabled (matches applied = true)
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "OUTPUT-1", null));
        // Verification read after restoring -> disabled
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, savedOutput, null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, enable: true, captureRestore: true, "test-restore",
            () => ("output-1", "Headphones", null));

        Assert.True(result.Success);
        Assert.True(result.Changed);
        Assert.NotNull(result.Change);
        Assert.Equal(1, writer.Calls);
        Assert.True(writer.LastEnabled);

        using var change = result.Change!;
        change.Restore();
        Assert.Equal(2, writer.Calls);
        Assert.False(writer.LastEnabled);
        Assert.Equal(savedOutput != "output-1", writer.LastRestoreDisabledTarget);
        if (writer.LastRestoreDisabledTarget) Assert.Equal(savedOutput, writer.LastRenderDeviceId);
    }

    [Theory]
    [InlineData("speakers", null, true)]
    [InlineData(null, "speakers", true)]
    [InlineData("speakers", "headphones", true)]
    [InlineData(null, null, false)]
    public void RestoreRequiresTheSameListenDestination(string? applied, string? current, bool readable)
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-target-change.log");
        var input = new FakeAudioEndpointInfo("listen-input", "Mic");
        var speakers = new FakeAudioEndpointInfo("speakers", "Speakers");
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = input, DefaultPlaybackEndpoint = speakers };
        resolver.RecordingEndpointsById[input.Id] = input;
        resolver.PlaybackEndpointsById[speakers.Id] = speakers;
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, applied, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((readable, current, null));
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        var result = RoutineInputMonitoringService.Apply(audio, logger.Logger, true, true, "target", () => (applied, null, null));
        using var change = result.Change;
        Assert.NotNull(change);
        var report = new RoutineRestoreReport();
        change.Restore(report);
        Assert.Equal(1, writer.Calls);
        Assert.Equal(readable ? 1 : 0, report.Changed);
        Assert.Equal(readable ? 0 : 1, report.Unavailable);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void TemporaryChangesRequireReadableOriginalStateAndActiveDestination(bool stateReadable, bool enable)
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-unknown.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input", "Mic"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Headphones"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((stateReadable, true, null));
        reader.RenderTargetResults.Enqueue((false, null, null));
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        var result = RoutineInputMonitoringService.Apply(audio, logger.Logger, enable, true, "unknown");
        Assert.False(result.Success);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public void Restore_SkipsWhenStateWasModifiedExternally()
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-skip-external.log");
        var input = new FakeAudioEndpointInfo("input-1", "Microphone");
        var output = new FakeAudioEndpointInfo("output-1", "Headphones");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = output,
        };
        resolver.RecordingEndpointsById["input-1"] = input;
        resolver.PlaybackEndpointsById["output-1"] = output;
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        reader.RenderTargetResults.Enqueue((true, "output-1", null));
        // External user already disabled monitoring before restore runs
        reader.ListenEnabledResults.Enqueue((true, false, null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, enable: true, captureRestore: true, "test-external",
            () => ("output-1", "Headphones", null));

        Assert.True(result.Success);
        Assert.NotNull(result.Change);
        Assert.Equal(1, writer.Calls);

        using var change = result.Change!;
        change.Restore();
        Assert.Equal(1, writer.Calls);
        Assert.Equal(3, reader.ListenEnabledCalls);
    }

    [Fact]
    public void Restore_SkipsWhenRecordingEndpointIsUnavailable()
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-skip-missing.log");
        var input = new FakeAudioEndpointInfo("input-1", "Microphone");
        var output = new FakeAudioEndpointInfo("output-1", "Headphones");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = output,
        };
        resolver.PlaybackEndpointsById["output-1"] = output;
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        reader.RenderTargetResults.Enqueue((true, "output-1", null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, enable: true, captureRestore: true, "test-missing",
            () => ("output-1", "Headphones", null));

        Assert.True(result.Success);
        Assert.NotNull(result.Change);
        Assert.Equal(1, writer.Calls);

        // input-1 is absent from RecordingEndpointsById, simulating a disconnected microphone.
        using var change = result.Change!;
        change.Restore();
        Assert.Equal(1, writer.Calls);
        Assert.Equal(2, reader.ListenEnabledCalls);
    }

    [Fact]
    public void DisableAndRestore_PreservesOriginalRenderTargetAndRespectsOwnership()
    {
        using var logger = TestLoggerScope.CreateInMemory("routine-input-monitoring-render-target.log");
        var input = new FakeAudioEndpointInfo("input-1", "Microphone");
        var headphones = new FakeAudioEndpointInfo("headphones-id", "Headphones");
        var speakers = new FakeAudioEndpointInfo("speakers-id", "Speakers");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = speakers,
        };
        resolver.RecordingEndpointsById["input-1"] = input;
        resolver.PlaybackEndpointsById["headphones-id"] = headphones;
        resolver.PlaybackEndpointsById["speakers-id"] = speakers;

        var reader = new QueueInputListenPropertyReader();
        // Initial read -> enabled on headphones-id
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "headphones-id", null));
        // Ordinary disable keeps Windows' saved render target.
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, "headphones-id", null));
        // Restore check read -> still disabled
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, "headphones-id", null));
        // Verification read after restoring -> enabled on headphones-id
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "headphones-id", null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var audio = new AudioDeviceService(writer, reader, resolver);

        // Even though getMonitorOutput points to Speakers, disabling & restoring must restore original Headphones.
        RoutineInputMonitoringApplicationResult result = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, "input-1", enable: false, captureRestore: true, "test-disable",
            () => ("speakers-id", "Speakers", null));

        Assert.True(result.Success);
        Assert.True(result.Changed);
        Assert.NotNull(result.Change);
        Assert.False(writer.LastEnabled);

        result.Change!.Restore();
        Assert.Equal(2, writer.Calls);
        Assert.True(writer.LastEnabled);
        Assert.Equal("headphones-id", writer.LastRenderDeviceId);

        // A manual request for the already-pinned headphones is a no-op that supersedes the previous owner.
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "headphones-id", null));
        RoutineInputMonitoringApplicationResult noop = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, "input-1", enable: true, captureRestore: false, "test-supersede",
            () => ("headphones-id", "Headphones", null));
        Assert.True(noop.Success);
        Assert.False(noop.Changed);

        result.Change.Restore();
        Assert.Equal(2, writer.Calls);
        result.Change.Dispose();
    }

    [Fact]
    public void Apply_OverlappingRestoringNoOp_PreservesEarlierOwner()
    {
        using var logger = TestLoggerScope.CreateInMemory(nameof(Apply_OverlappingRestoringNoOp_PreservesEarlierOwner));
        var input = new FakeAudioEndpointInfo("input-1", "Microphone");
        var speakers = new FakeAudioEndpointInfo("speakers-id", "Speakers");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = speakers,
        };
        resolver.RecordingEndpointsById["input-1"] = input;
        resolver.PlaybackEndpointsById["speakers-id"] = speakers;
        var reader = new QueueInputListenPropertyReader();
        // First apply: initial disabled -> verify enabled
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        // Overlap: already enabled
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        // Restore: check enabled -> verify disabled
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, null, null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var audio = new AudioDeviceService(writer, reader, resolver);

        RoutineInputMonitoringApplicationResult first = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, "input-1", enable: true, captureRestore: true, "first");
        Assert.True(first.Success);
        Assert.True(first.Changed);
        using var change = first.Change!;

        RoutineInputMonitoringApplicationResult overlap = RoutineInputMonitoringService.Apply(
            audio, logger.Logger, "input-1", enable: true, captureRestore: true, "overlap");
        Assert.True(overlap.Success);
        Assert.False(overlap.Changed);
        Assert.Null(overlap.Change);

        change.Restore();
        Assert.Equal(2, writer.Calls);
        Assert.False(writer.LastEnabled);
    }
}
