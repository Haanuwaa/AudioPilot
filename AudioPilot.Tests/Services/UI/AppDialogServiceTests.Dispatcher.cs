using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.UI;

public sealed partial class AppDialogServiceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BeforeDispatcherPresentation_ObservesCancellationAndPreservesDistinctNotices(bool cancel)
    {
        await TestExecutionGuards.RunOnSharedStaAsync(async () =>
        {
            using var logger = Logger.CreateInMemoryForTests();
            using var release = new ManualResetEventSlim();
            using var cancellation = new CancellationTokenSource();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var guardReleased = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            int dispatchCount = 0;
            var presenter = new ControlledPresenter();
            var fallback = new RecordingFallback(AppDialogResult.Cancelled);
            await using var service = new AppDialogService(logger, presenter, fallback, applicationDispatcherProvider: () =>
            {
                if (!dispatcher.CheckAccess() && Interlocked.Increment(ref dispatchCount) == 1)
                {
                    entered.TrySetResult();
                    guardReleased.TrySetResult(release.Wait(TimeSpan.FromSeconds(5)));
                }

                return dispatcher;
            });
            TestPrivateAccess.SetField(service, "_presenterRunsWithoutApplication", false);

            Task<AppDialogResult> first = service.ShowWarningAsync("original", cancellationToken: cancellation.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                if (cancel)
                {
                    cancellation.Cancel();
                    Assert.Equal(AppDialogResult.Cancelled, await first);
                    release.Set();
                    await TestPrivateAccess.GetField<TaskCompletionSource<object?>>(service, "_pumpCompletion").Task
                        .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                    Assert.Empty(presenter.Presented);
                }
                else
                {
                    Task<AppDialogResult> latest = service.ShowErrorAsync("latest", cancellationToken: TestContext.Current.CancellationToken);
                    release.Set();
                    await presenter.WaitForPresentationCountAsync(1);
                    Assert.Equal("original", Assert.Single(presenter.Presented).Message);
                    presenter.CompleteActive(AppDialogResult.Acknowledged);
                    Assert.Equal(AppDialogResult.Acknowledged, await first);
                    await presenter.WaitForPresentationCountAsync(2);
                    Assert.Equal("latest", presenter.Presented[1].Message);
                    Assert.False(latest.IsCompleted);
                    presenter.CompleteActive(AppDialogResult.Acknowledged);
                    Assert.Equal(AppDialogResult.Acknowledged, await latest);
                }
                Assert.True(await guardReleased.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
                    "The background presentation guard expired before the test released it.");
                Assert.Null(fallback.Request);
                Assert.Null(fallback.Reason);
            }
            finally
            {
                release.Set();
            }
        });
    }

    [Fact]
    public async Task ShuttingDownDispatcher_ReturnsCancelledWithoutNativeFallback()
    {
        Dispatcher? shuttingDownDispatcher = null;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            shuttingDownDispatcher = Dispatcher.CurrentDispatcher;
            shuttingDownDispatcher.InvokeShutdown();
            ready.TrySetResult();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        thread.Join(TimeSpan.FromSeconds(5));
        Assert.NotNull(shuttingDownDispatcher);
        Assert.True(shuttingDownDispatcher!.HasShutdownStarted || shuttingDownDispatcher.HasShutdownFinished);

        using var logger = Logger.CreateInMemoryForTests();
        var presenter = new ControlledPresenter();
        var fallback = new RecordingFallback(AppDialogResult.Acknowledged);
        await using var service = new AppDialogService(logger, presenter, fallback, applicationDispatcherProvider: () => shuttingDownDispatcher);
        TestPrivateAccess.SetField(service, "_presenterRunsWithoutApplication", false);

        AppDialogResult result = await service.ShowErrorAsync("shutdown test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(AppDialogResult.Cancelled, result);
        Assert.Null(fallback.Request);
        Assert.Null(fallback.Reason);
        Assert.Empty(presenter.Presented);
    }

    [Fact]
    public async Task SessionEnding_ReturnsCancelledWithoutNativeFallbackWhenDispatcherIsNull()
    {
        using var logger = Logger.CreateInMemoryForTests();
        var presenter = new ControlledPresenter();
        var fallback = new RecordingFallback(AppDialogResult.Acknowledged);
        await using var service = new AppDialogService(
            logger,
            presenter,
            fallback,
            applicationDispatcherProvider: static () => null,
            isSessionEnding: static () => true);
        TestPrivateAccess.SetField(service, "_presenterRunsWithoutApplication", false);

        AppDialogResult result = await service.ShowErrorAsync("sign-out dialog", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(AppDialogResult.Cancelled, result);
        Assert.Null(fallback.Request);
        Assert.Null(fallback.Reason);
        Assert.Empty(presenter.Presented);
    }
}
