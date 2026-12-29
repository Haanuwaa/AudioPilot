using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineInputMonitoringServiceTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void FailedCommandOrChangeToAnotherInputPreservesRestoreToOff(bool otherInput, bool commandEnabled)
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-preserve-restore.log");
        var input = new FakeAudioEndpointInfo("temporary", "Mic");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("speakers", "Speakers"),
        };
        resolver.RecordingEndpointsById[input.Id] = input;
        var reader = new QueueInputListenPropertyReader();
        void Snapshot(bool state)
        {
            reader.ListenEnabledResults.Enqueue((true, state, null));
            reader.RenderTargetResults.Enqueue((true, null, null));
        }
        Snapshot(false);
        Snapshot(true);
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        using var change = RoutineInputMonitoringService.Apply(audio, logger.Logger, true, true, "temporary").Change;
        Assert.NotNull(change);
        if (otherInput)
        {
            resolver.DefaultRecordingEndpoint = new FakeAudioEndpointInfo("different", "Other");
            Snapshot(false);
            Snapshot(true);
        }
        else if (commandEnabled) Snapshot(true);
        writer.Result = otherInput;
        Assert.Equal(otherInput, audio.SetCurrentInputListenState(null, null, commandEnabled).Applied);
        writer.Result = true;
        Snapshot(true);
        Snapshot(false);
        change.Restore();
        Assert.Equal(3, writer.Calls);
        Assert.Equal(input.Id, writer.LastInputDeviceId);
        Assert.False(writer.LastEnabled);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void ManualListenCommandSupersedesRestorationEvenWhenTheFinalStateMatches(bool enabled, bool toggle, bool failedOff)
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-manual-override.log");
        var input = new FakeAudioEndpointInfo("manual-override", "Mic");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("speakers", "Speakers"),
        };
        resolver.RecordingEndpointsById[input.Id] = input;
        var reader = new QueueInputListenPropertyReader();
        void Snapshot(bool state)
        {
            reader.ListenEnabledResults.Enqueue((true, state, null));
            reader.RenderTargetResults.Enqueue((true, null, null));
        }
        Snapshot(!enabled);
        Snapshot(enabled);
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        using var change = RoutineInputMonitoringService.Apply(audio, logger.Logger, enabled, true, "temporary").Change;
        Assert.NotNull(change);
        if (toggle && !failedOff)
        {
            Snapshot(false);
            Snapshot(true);
            Assert.True(audio.ToggleCurrentInputListenState(null, null).Applied);
        }
        if (toggle || enabled) Snapshot(true);
        if (!failedOff) Snapshot(enabled);
        writer.Result = !failedOff;
        var command = toggle ? audio.ToggleCurrentInputListenState(null, null) : audio.SetCurrentInputListenState(null, null, enabled);
        Assert.Equal(!failedOff, command.Applied);
        writer.Result = true;
        Snapshot(enabled);
        Snapshot(!enabled);
        int manualWrites = writer.Calls;
        var report = new RoutineRestoreReport();
        change.Restore(report);
        Assert.Equal(manualWrites, writer.Calls);
        Assert.Equal(1, report.Superseded);
    }

    [Fact]
    public void FailedPermanentOffCancelsPendingEnableOnlyOnTheTargetedInput()
    {
        using var logger = TestLoggerScope.CreateInMemory("listen-permanent-off.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Speakers"),
        };
        foreach (var id in new[] { "first", "second" })
            resolver.RecordingEndpointsById[id] = new FakeAudioEndpointInfo(id, "Mic");
        var reader = new QueueInputListenPropertyReader();
        void Snapshot(bool state)
        {
            reader.ListenEnabledResults.Enqueue((true, state, null));
            reader.RenderTargetResults.Enqueue((true, null, null));
        }
        var writer = new FakeInputListenPropertyWriter();
        using var audio = new AudioDeviceService(writer, reader, resolver);
        Snapshot(true);
        Snapshot(false);
        using var first = RoutineInputMonitoringService.Apply(audio, logger.Logger, "first", false, true, "one").Change;
        Snapshot(true);
        Snapshot(false);
        using var second = RoutineInputMonitoringService.Apply(audio, logger.Logger, "second", false, true, "two").Change;
        Assert.NotNull(first);
        Assert.NotNull(second);
        // External enable followed by a one-shot Off that takes effect but reports failure.
        Snapshot(true);
        writer.Result = false;
        Assert.False(RoutineInputMonitoringService.Apply(audio, logger.Logger, "first", false, false, "manual").Success);
        writer.Result = true;
        var report = new RoutineRestoreReport();
        first.Restore(report);
        Assert.Equal(1, report.Superseded);
        Snapshot(false);
        Snapshot(true);
        second.Restore(report);
        Assert.Equal(4, writer.Calls);
        Assert.Equal("second", writer.LastInputDeviceId);
        Assert.True(writer.LastEnabled);
    }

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
    [InlineData(null, true, true)]
    [InlineData("disconnected-output", true, true)]
    [InlineData("output-1", true, false)]
    [InlineData(null, false, true)]
    [InlineData("disconnected-output", true, false)]
    public void Restore_VerifiesMonitoringAndAnyRewrittenDestination(string? savedOutput, bool enabledRead, bool targetRead)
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
        // Windows may accept the restore but fail to return one of the properties.
        reader.ListenEnabledResults.Enqueue((enabledRead, false, null));
        reader.RenderTargetResults.Enqueue((targetRead, savedOutput, null));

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
        var report = new RoutineRestoreReport();
        change.Restore(report);
        Assert.Equal(2, writer.Calls);
        Assert.False(writer.LastEnabled);
        Assert.Equal(savedOutput != "output-1", writer.LastRestoreDisabledTarget);
        Assert.Equal(enabledRead && (savedOutput == "output-1" || targetRead) ? 0 : 1, report.Failed);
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
