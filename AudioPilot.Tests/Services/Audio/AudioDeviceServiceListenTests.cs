using AudioPilot.Constants;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Audio;

[Collection("CoreAudioWorkerIsolation")]
public sealed class AudioDeviceServiceListenTests
{
    [Fact]
    public async Task ListenNotifications_FilterAndCoalesceWithoutMissingAChangeDuringRead()
    {
        var input = new FakeAudioEndpointInfo("mic", "Microphone");
        var resolver = new FakeInputListenAudioDeviceResolver();
        resolver.RecordingEndpointsById[input.Id] = input;
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.ListenEnabledResults.Enqueue((true, false, null));
        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), reader, resolver);
        var owner = Assert.IsType<InputListenRestore>(
            service.ApplyInputListenTransition(input.Id, null, null, false, null, true).Restore);

        // A rejected check must not prevent the next event from scheduling a read.
        var tasks = service.BackgroundTasksForTests;
        for (int i = 0; i < AppConstants.Limits.MaxConcurrentBackgroundTasks; i++) tasks[i] = Task.CompletedTask;
        service.QueueListenCheck(input.Id);
        tasks.Clear();

        await CoreAudioWorkerIsolationCollection.WithFullQueueAsync(() =>
        {
            service.QueueListenCheck(input.Id);
            return Task.WhenAll(tasks.Values);
        });

        // The background task can also be accepted but never start its Core Audio callback.
        Assert.True(owner.TryQueueCheck());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunListenCheckAsync(input.Id, owner, new CancellationToken(canceled: true)));

        Task[] duringRead = [];
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.ReadingEnabled = () =>
        {
            reader.ReadingEnabled = null;
            service.QueueListenCheck(input.Id);
            duringRead = [.. tasks.Values];
        };
        // Fire the burst on the audio worker so the first read cannot start mid-burst.
        var first = ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            service.QueueListenCheck("other");
            Assert.Empty(tasks);
            for (int i = 0; i < 40; i++) service.QueueListenCheck("MIC");
            return Assert.Single(tasks.Values);
        });
        await first.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await Task.WhenAll(duringRead).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(4, reader.ListenEnabledCalls);
        Assert.True(owner.ChangedExternally);
        service.QueueListenCheck(input.Id);
        Assert.Empty(tasks);
    }

    [Fact]
    public void TrySetCurrentInputListenState_WhenNoDefaultInputDevice_ReturnsExpectedError()
    {
        var resolver = new FakeInputListenAudioDeviceResolver();
        var reader = new QueueInputListenPropertyReader();
        var writer = new FakeInputListenPropertyWriter();
        using var service = new AudioDeviceService(writer, reader, resolver);

        bool success = service.TrySetCurrentInputListenState(enabled: true, out bool changed, out string? error);

        Assert.False(success);
        Assert.False(changed);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.NoDefaultInputDevice, error);
        Assert.Equal(0, writer.Calls);
    }

    [Fact]
    public void TrySetCurrentInputListenState_WhenVerificationMismatches_ReturnsFalse()
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));

        var writer = new FakeInputListenPropertyWriter { Result = true };
        using var service = new AudioDeviceService(writer, reader, resolver);

        bool success = service.TrySetCurrentInputListenState(enabled: true, out bool changed, out string? error);

        Assert.False(success);
        Assert.False(changed);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateVerifyMismatch, error);
        Assert.Equal(1, writer.Calls);
    }

    [Fact]
    public void TryGetCurrentInputListenState_WhenReaderReturnsUnknownType_FailsWithReaderError()
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((false, false, AppConstants.Audio.ErrorCodes.Listen.StateUnknownType));

        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = service.TryGetCurrentInputListenState(out bool enabled, out string? error);

        Assert.False(success);
        Assert.False(enabled);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateUnknownType, error);
    }

    [Fact]
    public void TryGetCurrentInputListenTargetOutputDeviceName_WhenReaderFails_ReturnsReaderError()
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((false, null, AppConstants.Audio.ErrorCodes.Listen.StateReadFailed));

        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = service.TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error);

        Assert.False(success);
        Assert.Null(targetOutputDeviceName);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateReadFailed, error);
    }

    [Fact]
    public void TryGetCurrentInputListenTargetOutputDeviceName_WhenListenDisabled_IgnoresStoredTarget()
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, "output-1", null));

        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = service.TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error);

        Assert.True(success);
        Assert.Null(targetOutputDeviceName);
        Assert.Null(error);
        Assert.Equal(0, reader.RenderTargetCalls);
    }
}
