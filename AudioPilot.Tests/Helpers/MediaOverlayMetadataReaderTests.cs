namespace AudioPilot.Tests.Helpers;

public sealed class MediaOverlayMetadataReaderTests
{
    [Fact]
    public async Task Timeout_DoesNotResubmitPendingRead_AndDiscardsItsLateResult()
    {
        var session = new object();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var reader = new MediaOverlayMetadataReader<object, string>(
            _ => ++calls == 1 ? pending.Task : Task.FromResult("fresh"), TimeSpan.FromMilliseconds(25));

        await Assert.ThrowsAsync<TimeoutException>(() => reader.ReadAsync(session, TestContext.Current.CancellationToken));
        Assert.Null(await reader.ReadAsync(session, TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
        Assert.Equal("fresh", await reader.ReadAsync(new object(), TestContext.Current.CancellationToken));
        pending.SetResult("stale");
        Assert.Equal("fresh", await reader.ReadAsync(session, TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StalledSinglePlayer_AllowsOneRecoveryRead(bool originalCompletesFirst)
    {
        var session = new object();
        long clock = 0;
        int calls = 0;
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new MediaOverlayMetadataReader<object, string>(
            _ => ++calls == 1 ? first.Task : replacement.Task, TimeSpan.FromSeconds(5), () => clock);
        var token = TestContext.Current.CancellationToken;
        using var cancellation = new CancellationTokenSource();
        var abandoned = reader.ReadAsync(session, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        clock = 59_999;
        Assert.Null(await reader.ReadAsync(session, token));
        clock++;
        var fresh = reader.ReadAsync(session, token);
        if (originalCompletesFirst) first.SetResult("stale");
        else clock += 60_000;
        Assert.Null(await reader.ReadAsync(session, token));
        Assert.Equal(2, calls);
        replacement.SetResult("new track");
        Assert.Equal("new track", await fresh);
        if (!originalCompletesFirst) first.SetException(new InvalidOperationException("late fault"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RecoverySuccess_DoesNotAllowAccumulatingStalledReads()
    {
        var session = new object();
        long clock = 0;
        int calls = 0;
        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var later = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new MediaOverlayMetadataReader<object, string>(
            _ => ++calls switch { 1 => first.Task, 2 => Task.FromResult("fresh"), _ => later.Task },
            TimeSpan.FromSeconds(5), () => clock);
        var token = TestContext.Current.CancellationToken;
        using var cancellation = new CancellationTokenSource();
        var abandoned = reader.ReadAsync(session, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);

        clock += 60_000;
        Assert.Equal("fresh", await reader.ReadAsync(session, token));
        var current = reader.ReadAsync(session, token);
        clock += 60_000;
        Assert.Null(await reader.ReadAsync(session, token));
        Assert.Equal(3, calls);
        later.SetResult("latest");
        Assert.Equal("latest", await current);
        first.SetResult("stale");
    }

    [Fact]
    public async Task Cancellation_StopsWaitingForUncooperativeProvider_AndAllowsReplacementSession()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new object();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new MediaOverlayMetadataReader<object, string>(
            candidate => ReferenceEquals(candidate, session) ? pending.Task : Task.FromResult("replacement"), TimeSpan.FromSeconds(30));
        Task<string?> request = reader.ReadAsync(session, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.Equal("replacement", await reader.ReadAsync(new object(), TestContext.Current.CancellationToken));
        pending.SetException(new InvalidOperationException("late provider failure"));
    }

    [Fact]
    public async Task FailedRead_CanBeRetried_AndPreCanceledCallDoesNotRead()
    {
        int calls = 0;
        var session = new object();
        var reader = new MediaOverlayMetadataReader<object, string>(
            _ => ++calls == 1 ? Task.FromException<string>(new InvalidOperationException()) : Task.FromResult("recovered"), TimeSpan.FromSeconds(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(session, new CancellationToken(true)));
        Assert.Equal(0, calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(session, TestContext.Current.CancellationToken));
        Assert.Equal("recovered", await reader.ReadAsync(session, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AwaitRecentPending_ReusesInFlightRead_InsteadOfReturningNull()
    {
        var session = new object();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var reader = new MediaOverlayMetadataReader<object, string>(_ => { calls++; return pending.Task; }, TimeSpan.FromSeconds(5));

        using var firstCts = new CancellationTokenSource();
        Task<string?> first = reader.ReadAsync(session, firstCts.Token);
        firstCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // Read-only trailing capture opts into awaiting the just-started in-flight read
        Task<string?> trailing = reader.ReadAsync(session, TestContext.Current.CancellationToken, awaitRecentPending: true);
        pending.SetResult("Track B");
        Assert.Equal("Track B", await trailing);
        Assert.Equal(1, calls);
    }
}
