namespace AudioPilot.Tests.Runtime;

public sealed class AppRuntimeHostShutdownTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void FailedRegistrationDetachesOnlyCompletedStepsInReverseOrder(int failAt)
    {
        var detached = new List<int>();
        var failure = new InvalidOperationException();
        var actual = Assert.Throws<InvalidOperationException>(() => RuntimeEventSubscriptions.Register(events =>
        {
            for (int i = 0; i < 6; i++)
            {
                int index = i;
                events.Subscribe(() => { if (index == failAt) throw failure; }, () => detached.Add(index));
            }
        }, _ => { }));
        Assert.Same(failure, actual);
        Assert.Equal(Enumerable.Range(0, failAt).Reverse(), detached);
    }

    [Fact]
    public void FailedDetachAndReportingCannotStrandThePowerRegistrationOrOtherEvents()
    {
        var detached = new List<string>();
        var failures = new List<Exception>();
        using var events = RuntimeEventSubscriptions.Register(group =>
        {
            group.Subscribe(() => { }, () => detached.Add("audio"));
            group.Own(new PowerRegistration(() => detached.Add("power")));
            group.Subscribe(() => { }, () => throw new InvalidOperationException());
        }, error =>
        {
            failures.Add(error);
            throw new IOException();
        });
        events.Dispose();
        events.Dispose();
        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
        Assert.Equal(["power", "audio"], detached);
    }

    private sealed class PowerRegistration(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    [Fact]
    public async Task StalledOwner_PreventsDependentResourceDisposal()
    {
        var ownerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        AppShutdownStepResult result = await AppRuntimeHost.EvaluateShutdownStepAsync(
            ownerCompletion.Task,
            Task.CompletedTask);
        bool dependentDisposed = false;
        if (AppRuntimeHost.CanDisposeDependentResources(result))
        {
            dependentDisposed = true;
        }

        Assert.Equal(AppShutdownStepOutcome.TimedOut, result.Outcome);
        Assert.False(dependentDisposed);
        ownerCompletion.SetResult();
    }

    [Fact]
    public async Task FaultedOwner_RetainsDependentResourcesBecauseChildWorkMayStillBeRunning()
    {
        var expected = new InvalidOperationException("synthetic cleanup failure");

        AppShutdownStepResult result = await AppRuntimeHost.EvaluateShutdownStepAsync(
            Task.FromException(expected),
            new TaskCompletionSource().Task);

        Assert.Equal(AppShutdownStepOutcome.Faulted, result.Outcome);
        Assert.Same(expected, result.Exception);
        Assert.False(AppRuntimeHost.CanDisposeDependentResources(result));
    }
}
