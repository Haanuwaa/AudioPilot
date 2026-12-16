namespace AudioPilot.Tests.Helpers;

public sealed class ManualTimeProviderTests
{
    [Fact]
    public async Task RearmingAnExistingOneShotTimerWakesWaitersWithoutCreatingANewTimer()
    {
        using var clock = new ManualTimeProvider();
        var interval = TimeSpan.FromMilliseconds(50);
        using var timer = clock.CreateTimer(static _ => { }, null, interval, Timeout.InfiniteTimeSpan);
        await clock.WaitForTimerAsync();
        clock.Advance(interval);
        Task waiting = clock.WaitForActiveTimerAsync(TestContext.Current.CancellationToken);
        Assert.False(waiting.IsCompleted);
        Assert.True(timer.Change(interval, Timeout.InfiniteTimeSpan));
        await waiting;
        Assert.True(clock.HasActiveTimer);
    }
}
