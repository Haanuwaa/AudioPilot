using System.Windows.Threading;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class MixerSessionProjectionQueueTests
{
    private static AudioSessionLifecycleSignal Signal(string instance, float volume, string endpoint = "device",
        AudioMixerMode mode = AudioMixerMode.Output) =>
        new(mode, AudioSessionLifecycleSignalKind.VolumeChanged, instance, endpoint, VolumePercent: volume, IsMuted: false);

    [Fact]
    public void ReentrantChanges_CoalesceBySessionAndYieldToInput()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var log = TestLoggerScope.CreateInMemory("session-burst.log");
            var dispatcher = Dispatcher.CurrentDispatcher;
            List<int> changes = [];
            MixerSessionProjectionQueue? queue = null;
            queue = new(dispatcher, log.Logger, (_, instance, volume, _) =>
            {
                changes.Add((int)volume);
                if (instance != "start") return;
                queue!.Enqueue(Signal("id", 1, "a:b"));
                queue.Enqueue(Signal("ID", 2, "A:B"));
                queue.Enqueue(Signal("b:id", 3, "a"));
                queue.Enqueue(Signal("ID", 4, "a:b", AudioMixerMode.Input));
                queue.Enqueue(Signal("id", 5, "a:b") with { IsMuted = null });
                _ = dispatcher.InvokeAsync(() => changes.Add(-1), DispatcherPriority.Input);
            });

            queue.Enqueue(Signal("start", 0));
            Assert.Equal([0], changes);
            TestPrivateAccess.RunTaskOnDispatcher(dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            Assert.Equal([0, -1, 2, 3, 4], changes);
        });
    }

    [Fact]
    public void FailedProjection_DoesNotBlockOtherRowsOrFutureUpdates()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var log = TestLoggerScope.CreateInMemory("session-failure.log");
            var dispatcher = Dispatcher.CurrentDispatcher;
            List<string> applied = [];
            var queue = new MixerSessionProjectionQueue(dispatcher, log.Logger, (_, instance, _, _) =>
            {
                dispatcher.VerifyAccess();
                if (instance == "broken") throw new InvalidOperationException("projection failed");
                applied.Add(instance);
            });

            queue.Enqueue(Signal("broken", 10));
            queue.Enqueue(Signal("working", 20));
            Assert.Equal(["working"], applied);
            Assert.Contains("Failed to project mixer session state", log.DisposeAndReadLogText(), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackgroundNotifications_ApplyOnDispatcherUnlessStopped(bool stop)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var log = TestLoggerScope.CreateInMemory("session-stop.log");
            var dispatcher = Dispatcher.CurrentDispatcher;
            List<float> applied = [];
            var queue = new MixerSessionProjectionQueue(dispatcher, log.Logger, (_, _, volume, _) =>
            {
                dispatcher.VerifyAccess();
                applied.Add(volume);
            });
            using var posted = new ManualResetEventSlim();
            Task producer = Task.Run(() =>
            {
                queue.Enqueue(Signal("session", 12));
                queue.Enqueue(Signal("SESSION", 23));
                posted.Set();
            }, TestContext.Current.CancellationToken);
            Assert.True(posted.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            if (stop) queue.Stop();
            TestPrivateAccess.RunTaskOnDispatcher(producer);
            TestPrivateAccess.RunTaskOnDispatcher(dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            queue.Stop();
            queue.Enqueue(Signal("after-stop", 30));
            if (stop) Assert.Empty(applied);
            else Assert.Equal([23f], applied);
        });
    }
}
