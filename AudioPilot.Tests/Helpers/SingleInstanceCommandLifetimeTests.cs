using System.IO.Pipes;
using System.Text;
using AudioPilot.Cli;

namespace AudioPilot.Tests.Helpers;

public sealed class SingleInstanceCommandLifetimeTests
{
    [Fact]
    public async Task ShellPresentationBypassesBlockedCliCommandWhileCliCommandsStaySerialized()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        string first = new CliCommand { Action = CliAction.ConfigSet, Key = "theme", Value = "Light" }.ToPipePayload();
        string second = new CliCommand { Action = CliAction.ConfigSet, Key = "theme", Value = "Dark" }.ToPipePayload();
        string presentation = ShellActivation.ToPayload(ShellAction.DevicePicker);
        owner.CommandRequested += async (payload, token) =>
        {
            if (payload == first)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            if (payload == second) secondStarted.TrySetResult();
            return new(0, payload);
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests.WaitAsync(deadline.Token);
        await using var firstClient = await SendAsync(pipe, first);
        try
        {
            await started.Task.WaitAsync(deadline.Token);
            await using var secondClient = await SendAsync(pipe, second);
            await using var shellClient = await SendAsync(pipe, presentation);
            Assert.Equal(presentation, (await ReadAsync(shellClient).WaitAsync(deadline.Token)).Output);
            Assert.False(secondStarted.Task.IsCompleted);
            release.TrySetResult();
            Assert.Equal(first, (await ReadAsync(firstClient).WaitAsync(deadline.Token)).Output);
            Assert.Equal(second, (await ReadAsync(secondClient).WaitAsync(deadline.Token)).Output);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task ShutdownCallbackRunsAfterAcknowledgementAndIsNotSerialized()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int callbacks = 0;
        owner.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(0, "accepted")
        {
            AfterResponse = () =>
            {
                Interlocked.Increment(ref callbacks);
                owner.BeginShutdown();
                shutdown.TrySetResult();
            },
        });
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, new CliCommand { Action = CliAction.Exit }.ToPipePayload());
        var response = await ReadAsync(client);
        Assert.Equal(0, response.ExitCode);
        Assert.Equal("accepted", response.Output);
        Assert.Null(response.AfterResponse);
        await shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(owner.IsShutdownStartedForTests);
        Assert.Equal(1, Volatile.Read(ref callbacks));
    }

    [Fact]
    public async Task AcceptedShutdownStillRunsWhenClientDisconnectsBeforeAcknowledgement()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.CommandRequested += async (_, _) =>
        {
            accepted.TrySetResult();
            await release.Task;
            return new(0, "accepted") { AfterResponse = () => shutdown.TrySetResult() };
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, "exit");
        try
        {
            await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await client.DisposeAsync();
        }
        finally { release.TrySetResult(); }
        await shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(0, 30000)]
    [InlineData(60000, 90000)]
    [InlineData(int.MaxValue, 30000 + SingleInstanceHelper.MaxDeviceWaitTimeoutMs)]
    public void ExplicitDeviceWaitExtendsTransportBudgetWithoutOverflow(int waitMs, int expected)
    {
        var command = new CliCommand { Action = CliAction.WaitForDevice, Key = "missing", Value = waitMs.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        Assert.Equal(expected, SingleInstanceHelper.ResolveCommandTimeoutMs(command.ToPipePayload(), 30000));
        Assert.Equal(30000, SingleInstanceHelper.ResolveCommandTimeoutMs("ACTIVATE", 30000));
    }

    [Theory]
    [InlineData(0, 30000)]
    [InlineData(60000, 90000)]
    [InlineData(SingleInstanceHelper.MaxDeviceWaitTimeoutMs, 30000 + SingleInstanceHelper.MaxDeviceWaitTimeoutMs)]
    public void CliArgvWaitCommandExtendsTransportBudget(int waitMs, int expected)
    {
        string argvPayload = CliCommand.ToArgvPipePayload(["wait", "--wait-for-device", "missing", "--timeout", waitMs.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        Assert.Equal(expected, SingleInstanceHelper.ResolveCommandTimeoutMs(argvPayload, 30000));
        string paddedArgvPayload = CliCommand.ToArgvPipePayload([" wait ", "--wait-for-device", "missing", "--timeout", waitMs.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        Assert.Equal(expected, SingleInstanceHelper.ResolveCommandTimeoutMs(paddedArgvPayload, 30000));
    }

    [Fact]
    public async Task ExpiredCommand_RetainsSerializationUntilItDrains_AndQueuedCommandNeverRuns()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        using var clock = new ManualTimeProvider();
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe, commandTimeoutMs: 200, timeProvider: clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int executions = 0;
        owner.ActivationRequested += static (_, _) => { };
        owner.CommandRequested += async (payload, _) =>
        {
            Interlocked.Increment(ref executions);
            if (payload == "blocked")
            {
                started.TrySetResult();
                await release.Task;
            }
            return new(0, payload);
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        try
        {
            await using var first = await SendAsync(pipe, "blocked");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await clock.WaitForTimerAsync();
            await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromMilliseconds(200));
            Assert.Equal("forwarded-command-outcome-unknown", (await ReadAsync(first)).ErrorCode);
            await clock.WaitForTimerAsync(); // The first command's reply deadline.

            await using var queued = await SendAsync(pipe, "must-not-run");
            await clock.WaitForTimerAsync();
            await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromMilliseconds(200));
            Assert.Equal("forwarded-command-expired", (await ReadAsync(queued)).ErrorCode);
            Assert.Equal(1, Volatile.Read(ref executions));

            await using var activation = await SendAsync(pipe, "ACTIVATE");
            Assert.Equal(0, (await ReadAsync(activation)).ExitCode);

            release.TrySetResult();
            await using var next = await SendAsync(pipe, "next");
            Assert.Equal("next", (await ReadAsync(next)).Output);
            Assert.Equal(2, Volatile.Read(ref executions));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisconnectOrShutdown_CancelsAcceptedCooperativeWork(bool shutdown)
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.CommandRequested += async (payload, token) =>
        {
            if (payload != "wait") return new(0, payload);
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                canceled.TrySetResult();
            }
            return new(0);
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, "wait");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (shutdown) owner.BeginShutdown();
        else await client.DisposeAsync();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (!shutdown)
        {
            await using var next = await SendAsync(pipe, "next");
            Assert.Equal("next", (await ReadAsync(next)).Output);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_RetainsCancellationSourceUntilAcceptedWorkDrains(bool asynchronous)
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.CommandRequested += async (_, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return new(0);
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        var listenerCts = Assert.IsType<CancellationTokenSource>(typeof(SingleInstanceHelper)
            .GetField("_activationListenerCts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(owner));
        await using var client = await SendAsync(pipe, "wait");
        Task disposal = Task.CompletedTask;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (asynchronous) disposal = owner.DisposeAsync().AsTask();
            else owner.Dispose();

            Assert.True(listenerCts.Token.IsCancellationRequested);
            if (asynchronous) Assert.False(disposal.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await disposal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            owner.BeginShutdown();
            var stopped = Assert.IsType<Task>(typeof(SingleInstanceHelper)
                .GetField("_activationListenerStopTask", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(owner), exactMatch: false);
            await stopped.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.Throws<ObjectDisposedException>(() => listenerCts.Token);
    }

    [Fact]
    public async Task ActivationDeadline_CancelsPresentationAndReleasesRequestCapacity()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        using var clock = new ManualTimeProvider();
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe, commandTimeoutMs: 200, timeProvider: clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.ActivationRequestedAsync += async token =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { canceled.TrySetResult(); }
            return true;
        };
        owner.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(0, "available"));
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, "ACTIVATE");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(200));
        Assert.Equal("activation-expired", (await ReadAsync(client)).ErrorCode);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await using var command = await SendAsync(pipe, "probe");
        Assert.Equal("available", (await ReadAsync(command)).Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivationDisconnectOrShutdown_CancelsPresentation(bool shutdown)
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.ActivationRequestedAsync += async token =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { canceled.TrySetResult(); }
            return true;
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, "ACTIVATE");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        if (shutdown) owner.BeginShutdown();
        else await client.DisposeAsync();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SequentialActivationsCannotReuseACompletedResultWhileThePreviousPipeDrains()
    {
        string scope = $"AudioPilot.Tests.Activate.{Guid.NewGuid():N}";
        await using var owner = new SingleInstanceHelper(scope, $"{scope}.Activation");
        await using var client = new SingleInstanceHelper(scope, $"{scope}.Activation");
        int presentations = 0;
        owner.ActivationRequestedAsync += _ => Task.FromResult(Interlocked.Increment(ref presentations) % 2 == 0);
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        for (int i = 1; i <= 100; i++)
        {
            bool shown = client.TryForwardActivationToExistingInstance(TestContext.Current.CancellationToken);
            Assert.Equal(i, Volatile.Read(ref presentations));
            Assert.Equal(i % 2 == 0, shown);
        }
    }

    [Fact]
    public async Task DuplicateActivations_SharePresentationAndOnlyLastDisconnectCancelsIt()
    {
        string scope = Guid.NewGuid().ToString("N");
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        await using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", pipe);
        int presentations = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.ActivationRequestedAsync += async token =>
        {
            Interlocked.Increment(ref presentations);
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { canceled.TrySetResult(); }
            return true;
        };
        owner.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(0));
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        List<NamedPipeClientStream> clients = [];
        try
        {
            for (int i = 0; i < 8; i++) clients.Add(await SendAsync(pipe, "ACTIVATE"));
            await TestExecutionGuards.WaitUntilAsync(() => owner.ActivationWaiterCountForTests == 8, "Activation clients did not join the shared presentation", TimeSpan.FromSeconds(5));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(1, Volatile.Read(ref presentations));
            await clients[0].DisposeAsync();
            await TestExecutionGuards.WaitUntilAsync(() => owner.ActivationWaiterCountForTests == 7, "Disconnected activation did not release its request", TimeSpan.FromSeconds(5));
            Assert.False(canceled.Task.IsCompleted);
            foreach (NamedPipeClientStream client in clients.Skip(1)) await client.DisposeAsync();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await using var command = await SendAsync(pipe, "capacity");
            Assert.Equal(0, (await ReadAsync(command)).ExitCode);
        }
        finally
        {
            foreach (NamedPipeClientStream client in clients) await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task FreshActivationWaitsForAbandonedWorkThenStartsASeparatePresentation()
    {
        string pipe = $"AudioPilot.Tests.Pipe.{Guid.NewGuid():N}";
        await using var owner = new SingleInstanceHelper($"{pipe}.Mutex", pipe);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int presentations = 0;
        owner.ActivationRequestedAsync += token =>
        {
            if (Interlocked.Increment(ref presentations) != 1) return Task.FromResult(true);
            started.TrySetResult(token);
            return release.Task;
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        try
        {
            CancellationToken abandoned;
            await using (NamedPipeClientStream first = await SendAsync(pipe, "ACTIVATE"))
                abandoned = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await TestExecutionGuards.WaitUntilAsync(() => abandoned.IsCancellationRequested,
                "Abandoned presentation was not canceled", TimeSpan.FromSeconds(5));

            await using var second = await SendAsync(pipe, "ACTIVATE");
            Task<SingleInstanceCommandResult> response = ReadAsync(second);
            await Assert.ThrowsAsync<TimeoutException>(() => response.WaitAsync(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
            Assert.Equal(1, Volatile.Read(ref presentations));
            release.TrySetResult(false);

            Assert.Equal(0, (await response).ExitCode);
            Assert.Equal(2, Volatile.Read(ref presentations));
        }
        finally { release.TrySetResult(false); }
    }

    [Fact]
    public async Task Shutdown_RetainsMutexUntilNonCooperativeActivationActuallyDrains()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutex = $"AudioPilot.Tests.Mutex.{scope}";
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        using var clock = new ManualTimeProvider();
        await using var owner = new SingleInstanceHelper(mutex, pipe, timeProvider: clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.ActivationRequestedAsync += _ => { started.TrySetResult(); return release.Task; };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        await using var client = await SendAsync(pipe, "ACTIVATE");
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Task disposing = owner.DisposeAsync().AsTask();
            // The read, client activation, shared activation, listener stop, and disposal deadlines.
            for (int i = 0; i < 5; i++) await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromSeconds(1));
            await disposing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(Mutex.TryOpenExisting(mutex, out Mutex? retained));
            retained?.Dispose();
        }
        finally
        {
            release.TrySetResult(true);
            await owner.DisposeAsync();
        }
        bool stillExists = Mutex.TryOpenExisting(mutex, out Mutex? remaining);
        remaining?.Dispose();
        Assert.False(stillExists);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task TryForwardShellActionToExistingInstance_ForwardsToRunningOwner_WithoutTakingMutex(int actionValue)
    {
        var action = (ShellAction)actionValue;
        string scope = Guid.NewGuid().ToString("N");
        string mutex = $"AudioPilot.Tests.Mutex.{scope}";
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        string expectedPayload = ShellActivation.ToPayload(action);
        string? receivedPayload = null;
        await using var owner = new SingleInstanceHelper(mutex, pipe);
        owner.CommandRequested += (payload, _) =>
        {
            receivedPayload = payload;
            return Task.FromResult(new SingleInstanceCommandResult(0));
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        using (var forwarder = new SingleInstanceHelper(mutex, pipe, deferActivationListener: true, logger: null))
        {
            Assert.True(forwarder.TryForwardShellActionToExistingInstance(expectedPayload, TestContext.Current.CancellationToken));
            Assert.True(forwarder.ExistingInstanceDetected);
            Assert.True(forwarder.LastSignalExistingSucceeded);
            Assert.Equal(0, forwarder.LastSignalExitCode);
        }

        Assert.Equal(expectedPayload, receivedPayload);
        Assert.True(Mutex.TryOpenExisting(mutex, out Mutex? retained));
        retained?.Dispose();
    }

    [Fact]
    public async Task TryForwardShellActionToExistingInstance_ReturnsFalse_WhenNoOwnerOrRejectedOrNonShellPayload()
    {
        string missingScope = Guid.NewGuid().ToString("N");
        string missingMutex = $"AudioPilot.Tests.Mutex.{missingScope}";
        string missingPipe = $"AudioPilot.Tests.Pipe.{missingScope}";
        using (var noOwner = new SingleInstanceHelper(missingMutex, missingPipe, deferActivationListener: true))
        {
            Assert.False(noOwner.TryForwardShellActionToExistingInstance(
                ShellActivation.ToPayload(ShellAction.DevicePicker), TestContext.Current.CancellationToken));
            Assert.False(noOwner.ExistingInstanceDetected);
            Assert.False(noOwner.LastSignalExistingSucceeded);
        }
        bool createdByProbe = Mutex.TryOpenExisting(missingMutex, out Mutex? leaked);
        leaked?.Dispose();
        Assert.False(createdByProbe);

        string activeScope = Guid.NewGuid().ToString("N");
        string activeMutex = $"AudioPilot.Tests.Mutex.{activeScope}";
        string activePipe = $"AudioPilot.Tests.Pipe.{activeScope}";
        int receivedCount = 0;
        await using var owner = new SingleInstanceHelper(activeMutex, activePipe);
        owner.CommandRequested += (_, _) =>
        {
            Interlocked.Increment(ref receivedCount);
            return Task.FromResult(new SingleInstanceCommandResult(3, ErrorCode: "update-preparation-active"));
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        using var forwarder = new SingleInstanceHelper(activeMutex, activePipe, deferActivationListener: true);
        Assert.False(forwarder.TryForwardShellActionToExistingInstance("ACTIVATE", TestContext.Current.CancellationToken));
        Assert.Equal(0, Volatile.Read(ref receivedCount));

        Assert.False(forwarder.TryForwardShellActionToExistingInstance(
            ShellActivation.ToPayload(ShellAction.VolumeMixer), TestContext.Current.CancellationToken));
        Assert.Equal(1, Volatile.Read(ref receivedCount));
        Assert.True(forwarder.ExistingInstanceDetected);
        Assert.True(forwarder.LastSignalExistingSucceeded);
        Assert.Equal(3, forwarder.LastSignalExitCode);
        Assert.Equal("update-preparation-active", forwarder.LastSignalErrorCode);
    }

    private static async Task<NamedPipeClientStream> SendAsync(string pipe, string payload)
    {
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(5000, TestContext.Current.CancellationToken);
            byte[] bytes = Encoding.UTF8.GetBytes(payload);
            await client.WriteAsync(BitConverter.GetBytes(bytes.Length), TestContext.Current.CancellationToken);
            await client.WriteAsync(bytes, TestContext.Current.CancellationToken);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    private static async Task<SingleInstanceCommandResult> ReadAsync(NamedPipeClientStream client)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        byte[] header = new byte[4];
        await client.ReadExactlyAsync(header, deadline.Token);
        int length = BitConverter.ToInt32(header);
        Assert.InRange(length, 1, 8192);
        byte[] body = new byte[length];
        await client.ReadExactlyAsync(body, deadline.Token);
        Assert.True(SingleInstanceCommandResultParser.TryParse(body, out var parsed));
        return parsed;
    }
}
