using System.Windows.Threading;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.UI;

public sealed class TrayBalloonQueueTests
{
    [Fact]
    public async Task Burst_AdvancesOneAtATimeAndRechecksEligibility()
    {
        await TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            var queue = new TrayBalloonQueue(Dispatcher.CurrentDispatcher, () => TimeSpan.FromMinutes(1));
            bool stillHidden = true;
            Assert.True(await queue.ShowAsync(MainWindowOpenTarget.Routines, () => true));
            Task<bool> stale = queue.ShowAsync(MainWindowOpenTarget.Settings, () => stillHidden);
            Task<bool> next = queue.ShowAsync(MainWindowOpenTarget.SettingsUpdates, () => true);
            Task<bool> last = queue.ShowAsync(MainWindowOpenTarget.Default, () => true);
            Assert.False(stale.IsCompleted);
            Assert.False(next.IsCompleted);
            stillHidden = false;
            Assert.Equal(MainWindowOpenTarget.Routines, queue.Finish());
            Assert.False(await stale.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.True(await next);
            Assert.False(last.IsCompleted);
            Assert.Equal(MainWindowOpenTarget.SettingsUpdates, queue.Finish());
            Assert.True(await last.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.Equal(MainWindowOpenTarget.Default, queue.Finish());
        });
    }

    [Fact]
    public async Task FailedSend_DoesNotBlockNextRequest()
    {
        await TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            var queue = new TrayBalloonQueue(Dispatcher.CurrentDispatcher, () => TimeSpan.FromMinutes(1));
            Assert.True(await queue.ShowAsync(MainWindowOpenTarget.Default, () => true));
            Task<bool> failed = queue.ShowAsync(MainWindowOpenTarget.Settings, () => throw new InvalidOperationException());
            Task<bool> next = queue.ShowAsync(MainWindowOpenTarget.Routines, () => true);
            queue.Finish();
            Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(() => failed);
            Assert.Equal(MainWindowOpenTarget.Routines, queue.Finish());
        });
    }

    [Fact]
    public async Task MissingShellCallback_RejectsBacklogWithoutReplacingVisibleTarget()
    {
        await TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            var queue = new TrayBalloonQueue(Dispatcher.CurrentDispatcher, () => TimeSpan.Zero);
            Assert.True(await queue.ShowAsync(MainWindowOpenTarget.Routines, () => true));
            Task<bool> pending = queue.ShowAsync(MainWindowOpenTarget.Settings, () => true);
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(await queue.ShowAsync(MainWindowOpenTarget.Settings, () => false));
            Assert.Equal(MainWindowOpenTarget.Routines, queue.Finish());
        });
    }

    [Fact]
    public async Task Shutdown_RejectsOverflowAndReleasesAllPendingRequests()
    {
        await TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            var queue = new TrayBalloonQueue(Dispatcher.CurrentDispatcher, () => TimeSpan.FromMinutes(1));
            Assert.True(await queue.ShowAsync(MainWindowOpenTarget.Routines, () => true));
            Task<bool>[] requests = [.. Enumerable.Range(0, 8)
                .Select(_ => queue.ShowAsync(MainWindowOpenTarget.Settings, () => true))];
            Assert.False(await queue.ShowAsync(MainWindowOpenTarget.SettingsUpdates, () => true));
            queue.Finish();
            queue.Clear();
            Assert.All(await Task.WhenAll(requests), result => Assert.False(result));
            Assert.Equal(MainWindowOpenTarget.Default, queue.Finish());
        });
    }
}
