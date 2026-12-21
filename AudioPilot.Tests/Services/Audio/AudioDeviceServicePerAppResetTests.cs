using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioDeviceServicePerAppResetTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Reset_OnlySuccessfulResetRetiresTemporaryRoutes(bool success, bool hadAssignments)
    {
        using var logger = TestLoggerScope.CreateInMemory("reset-routing-ownership.log");
        var resetter = new FakePerAppAudioRoutingResetter { Result = new(success, hadAssignments) };
        await using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter(),
            perAppAudioRoutingResetter: resetter, logger: logger.Logger);
        var field = typeof(AudioDeviceService).GetField("_routineRoutes",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var owners = Assert.IsType<RoutineRouteOwnership>(field?.GetValue(audio));
        string? actual = "original";
        using var change = owners.Apply(42, true, "temporary", true, () => true, () => new(true, false, actual),
            id => { actual = id; return true; }).Change!;

        var result = await audio.ResetAllPerAppAudioRoutingAsync(TestContext.Current.CancellationToken);
        Assert.Equal(success, result.Success);
        change.Restore();
        Assert.Equal(success ? "temporary" : "original", actual);
    }

    [Fact]
    public async Task Reset_RejectsDisposedAndCanceledRequestsWithoutChangingAssignments()
    {
        using var logger = new TestLoggerScope(nameof(AudioDeviceServicePerAppResetTests), "reset-admission.log");
        var resetter = new FakePerAppAudioRoutingResetter();
        var audio = new AudioDeviceService(new FakeInputListenPropertyWriter(), perAppAudioRoutingResetter: resetter, logger: logger.Logger);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => audio.ResetAllPerAppAudioRoutingAsync(canceled.Token));
        }
        finally { await audio.DisposeAsync(); }

        Assert.Throws<ObjectDisposedException>(() => audio.ResetAllPerAppAudioRouting());
        Assert.Equal(0, resetter.ResetAllCalls);
    }

    [Fact]
    public async Task Disposal_JoinsAnAlreadyStartedReset()
    {
        using var logger = new TestLoggerScope(nameof(AudioDeviceServicePerAppResetTests), "reset-drain.log");
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resetter = new FakePerAppAudioRoutingResetter
        {
            ResetOverride = () =>
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
                return new PerAppAudioRoutingResetResult(true, true);
            },
        };
        var audio = new AudioDeviceService(new FakeInputListenPropertyWriter(), perAppAudioRoutingResetter: resetter, logger: logger.Logger);
        Task<PerAppAudioRoutingResetResult> reset = audio.ResetAllPerAppAudioRoutingAsync(TestContext.Current.CancellationToken);
        Task? disposal = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Contains(audio.BackgroundTasksForTests.Values, task => !task.IsCompleted);
            disposal = audio.DisposeAsync().AsTask();
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            release.Set();
            await (disposal ?? audio.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        Assert.True((await reset).Success);
        Assert.Equal(1, resetter.ResetAllCalls);
    }
}
