using System.IO.Pipes;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using AudioPilot.Cli;
using AudioPilot.Logging;

namespace AudioPilot.Tests.Helpers;

public sealed class SingleInstanceHelperTests
{
    [Fact]
    public async Task ForwardingMetadataCannotInterruptValidationOfMalformedJsonStrings()
    {
        string scope = Guid.NewGuid().ToString("N");
        using var logger = Logger.CreateInMemoryForTests();
        logger.MinimumLevel = LogLevel.Debug;
        await using var owner = new SingleInstanceHelper(scope, scope, logger: logger);
        owner.CommandRequested += (payload, token) => Task.FromResult(
            new SingleInstanceCommandResult(CliCommand.TryFromPipePayload(payload, out _) ? 0 : 6));
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        using var client = new SingleInstanceHelper(scope, scope, logger: logger);
        Assert.False(client.TryAcquire("""{"kind":"cli-command","protocolVersion":1,"action":"\uD800","workingDirectory":"C:\\"}"""));
        Assert.True(client.LastSignalExistingSucceeded);
        Assert.Equal(6, client.LastSignalExitCode);
    }

    [Fact]
    public async Task ForwardingLogsKeepCommandContextWithoutAccountScopeOrPeerText()
    {
        string scope = "PrivateScope" + Guid.NewGuid().ToString("N");
        using var logger = Logger.CreateInMemoryForTests();
        logger.MinimumLevel = LogLevel.Debug;
        await using (var owner = new SingleInstanceHelper(scope, scope, logger: logger))
        {
            owner.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(
                3, ErrorCode: "PrivateCode", ErrorMessage: "PrivateMessage"));
            Assert.True(owner.TryAcquire());
            await owner.ActivationListenerReadyForTests;
            using var client = new SingleInstanceHelper(scope, scope, logger: logger);
            Assert.False(client.TryAcquire("""{"protocolVersion":"PrivateProtocol","action":"Status\n"}"""));
            Assert.True(client.LastSignalExistingSucceeded);
            Assert.Equal("PrivateCode", client.LastSignalErrorCode);
        }
        string log = logger.DisposeAndReadLogTextForTests();
        Assert.Contains("requestAction=Status", log, StringComparison.Ordinal);
        Assert.Contains("exitCode=3", log, StringComparison.Ordinal);
        Assert.DoesNotContain("Private", log, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeadlessOwner_RejectsActivationAndCommandsWithoutDispatch(bool command)
    {
        string scope = Guid.NewGuid().ToString("N");
        using var owner = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", $"AudioPilot.Tests.Pipe.{scope}", isHeadless: true);
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests;
        using var incoming = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{scope}", $"AudioPilot.Tests.Pipe.{scope}");
        SingleInstanceAcquireResult result = incoming.TryAcquireDetailed(command ? new CliCommand { Action = CliAction.Show }.ToPipePayload() : null, showUserErrors: false);
        Assert.True(result.ExistingHealthy);
        Assert.Equal(3, result.ResponseExitCode);
        Assert.Equal(SingleInstanceHelper.HeadlessBusyErrorCode, result.ResponseErrorCode);
        Assert.Equal(0, owner.ActivationWaiterCountForTests);
        owner.BeginShutdown();
        Assert.Equal(result, incoming.TryAcquireDetailed(showUserErrors: false));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"output\":\"done\"}")]
    [InlineData("{\"protocolVersion\":1}")]
    [InlineData("{\"exitCode\":0}")]
    [InlineData("{\"exitCode\":0,\"protocolVersion\":null}")]
    [InlineData("{\"exitCode\":null}")]
    [InlineData("{\"exitCode\":\"0\"}")]
    [InlineData("{\"exitCode\":7,\"exitCode\":0}")]
    [InlineData("{\"exitCode\":0,\"protocolVersion\":2,\"protocolVersion\":1}")]
    [InlineData("null")]
    [InlineData("[]")]
    public void ResponseParser_RejectsMissingInvalidOrDuplicateFields(string payload)
    {
        Assert.False(SingleInstanceCommandResultParser.TryParse(Encoding.UTF8.GetBytes(payload), out _));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 1)]
    public void ResponseParser_PreservesExplicitExitCodeAndProtocolVersion(int exitCode, int protocolVersion)
    {
        var expected = new SingleInstanceCommandResult(exitCode, "result", ProtocolVersion: protocolVersion);

        Assert.True(SingleInstanceCommandResultParser.TryParse(SingleInstanceCommandResultParser.Serialize(expected), out var parsed));

        Assert.Equal(expected, parsed);
    }

    [Fact]
    public async Task TryAcquire_WhenSecondInstanceStarts_RaisesActivationOnFirst()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        var activationSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.ActivationRequested += (_, _) => activationSignal.TrySetResult(true);

        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(second.TryAcquire());

        bool activated = await activationSignal.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(activated);
    }

    [Fact]
    public async Task TryAcquireDetailed_ActivationWaitsForAsyncPresentationCompletion()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        var presentationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowPresentation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.ActivationRequestedAsync += async _ =>
        {
            presentationStarted.TrySetResult();
            await allowPresentation.Task;
            return true;
        };

        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        Task<SingleInstanceAcquireResult> acquire = Task.Run(
            () => second.TryAcquireDetailed(showUserErrors: false),
            TestContext.Current.CancellationToken);

        await presentationStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.False(acquire.IsCompleted);

        allowPresentation.TrySetResult();
        SingleInstanceAcquireResult result = await acquire.WaitAsync(
            TimeSpan.FromSeconds(3),
            TestContext.Current.CancellationToken);

        Assert.True(result.ExistingHealthy);
        Assert.True(second.LastSignalExistingSucceeded);
        Assert.Equal(0, second.LastSignalExitCode);
    }

    [Fact]
    public async Task TryAcquireDetailed_ActivationPresentationFailurePreservesResponseFailure()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());
        first.ActivationRequestedAsync += static _ => Task.FromResult(false);
        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        SingleInstanceAcquireResult result = await Task.Run(
            () => second.TryAcquireDetailed(showUserErrors: false),
            TestContext.Current.CancellationToken);

        Assert.True(result.ExistingHealthy);
        Assert.False(result.ExistingRequestSucceeded);
        Assert.Equal(3, result.ResponseExitCode);
        Assert.Equal("activation-failed", result.ResponseErrorCode);
    }

    [Fact]
    public async Task TryAcquireDetailed_ThrowingActivationHandlerPreservesResponseFailure()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());
        first.ActivationRequestedAsync += static _ => Task.FromException<bool>(new InvalidOperationException("synthetic activation failure"));
        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        SingleInstanceAcquireResult result = await Task.Run(
            () => second.TryAcquireDetailed(showUserErrors: false),
            TestContext.Current.CancellationToken);

        Assert.True(result.ExistingHealthy);
        Assert.False(result.ExistingRequestSucceeded);
        Assert.Equal(7, result.ResponseExitCode);
        Assert.Equal("activation-handler-failed", result.ResponseErrorCode);
    }

    [Fact]
    public async Task TryAcquireDetailed_ActivationAcknowledgementDoesNotCaptureCallerSynchronizationContext()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        first.ActivationRequestedAsync += static _ => Task.FromResult(true);
        Assert.True(first.TryAcquire());
        await first.ActivationListenerReadyForTests;

        SynchronizationContext? originalContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new RejectingSynchronizationContext());
            using var second = new SingleInstanceHelper(mutexName, pipeName);

            SingleInstanceAcquireResult result = second.TryAcquireDetailed(showUserErrors: false);

            Assert.True(result.ExistingHealthy);
            Assert.True(second.LastSignalExistingSucceeded);
            Assert.Equal(0, second.LastSignalExitCode);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }
    }

    [Fact]
    public void TryAcquire_WithDifferentScopes_AllowsBothInstances()
    {
        string leftScope = Guid.NewGuid().ToString("N");
        string rightScope = Guid.NewGuid().ToString("N");

        using var left = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{leftScope}", $"AudioPilot.Tests.Pipe.{leftScope}");
        using var right = new SingleInstanceHelper($"AudioPilot.Tests.Mutex.{rightScope}", $"AudioPilot.Tests.Pipe.{rightScope}");

        Assert.True(left.TryAcquire());
        Assert.True(right.TryAcquire());
    }

    [Fact]
    public async Task ActivationListener_IgnoresInvalidPayload()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        var activationSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.ActivationRequested += (_, _) => activationSignal.TrySetResult(true);

        await first.ActivationListenerReadyForTests;

        using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None))
        {
            await client.ConnectAsync(3000, TestContext.Current.CancellationToken);
            byte[] invalidPayload = Encoding.UTF8.GetBytes("INVALID");
            byte[] length = BitConverter.GetBytes(invalidPayload.Length);
            await client.WriteAsync(length, TestContext.Current.CancellationToken);
            await client.WriteAsync(invalidPayload, TestContext.Current.CancellationToken);
            await client.FlushAsync(TestContext.Current.CancellationToken);
        }

        await first.RequestProcessedForTests.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.False(activationSignal.Task.IsCompleted);
    }

    [Fact]
    public async Task TryAcquire_CommandForwarding_ReceivesExitCodeAndOutput()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        first.CommandRequested += (payload, cancellationToken) =>
        {
            if (payload == new CliCommand { Action = CliAction.SwitchOutput, Reverse = true }.ToPipePayload())
            {
                return Task.FromResult(new SingleInstanceCommandResult(5, "precondition-failed", ProtocolVersion: 1));
            }

            return Task.FromResult(new SingleInstanceCommandResult(2, "invalid", ProtocolVersion: 1));
        };

        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(second.TryAcquire(new CliCommand { Action = CliAction.SwitchOutput, Reverse = true }.ToPipePayload()));
        Assert.True(second.LastSignalExistingSucceeded);
        Assert.Equal(5, second.LastSignalExitCode);
        Assert.Equal("precondition-failed", second.LastSignalOutput);
    }

    [Fact]
    public async Task TryAcquire_StartupStatusForwarding_ReceivesOutput()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        first.CommandRequested += (_, _) => Task.FromResult(new SingleInstanceCommandResult(0, "enabled", ProtocolVersion: 1));

        await first.ActivationListenerReadyForTests;

        var statusCommand = new CliCommand { Action = CliAction.StartupStatus };
        using var second = new SingleInstanceHelper(mutexName, pipeName);

        Assert.False(second.TryAcquire(statusCommand.ToPipePayload()));
        Assert.True(second.LastSignalExistingSucceeded);
        Assert.Equal(0, second.LastSignalExitCode);
        Assert.Equal("enabled", second.LastSignalOutput);
    }

    [Fact]
    public void TryAcquire_CommandForwarding_WhenExistingInstanceUnreachable_SetsFailureState()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var orphanedMutex = new Mutex(true, mutexName, out bool createdNew);
        Assert.True(createdNew);

        using var helper = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(helper.TryAcquire(new CliCommand { Action = CliAction.SwitchOutput }.ToPipePayload()));
        Assert.True(helper.ExistingInstanceDetected);
        Assert.False(helper.LastSignalExistingSucceeded);
        Assert.Null(helper.LastSignalExitCode);
        Assert.Null(helper.LastSignalOutput);
    }

    [Fact]
    public async Task TryAcquireDetailed_WhenExistingInstanceHealthy_ReturnsHealthyDisposition()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());
        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);

        SingleInstanceAcquireResult result = second.TryAcquireDetailed(showUserErrors: false);

        Assert.False(result.Acquired);
        Assert.True(result.ExistingHealthy);
        Assert.Equal(SingleInstanceSignalFailureKind.None, result.FailureKind);
    }

    [Fact]
    public async Task TryAcquireDetailed_ActivationWaitsForAcknowledgement()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var orphanedMutex = new Mutex(true, mutexName, out bool createdNew);
        Assert.True(createdNew);
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var requestRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TokenImpersonationLevel observedImpersonation = TokenImpersonationLevel.None;
        Task serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync(TestContext.Current.CancellationToken);

            byte[] lengthBuffer = new byte[sizeof(int)];
            await server.ReadExactlyAsync(lengthBuffer, TestContext.Current.CancellationToken);
            int payloadLength = BitConverter.ToInt32(lengthBuffer, 0);
            byte[] payloadBuffer = new byte[payloadLength];
            await server.ReadExactlyAsync(payloadBuffer, TestContext.Current.CancellationToken);
            server.RunAsClient(() =>
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                observedImpersonation = identity.ImpersonationLevel;
            });
            requestRead.TrySetResult();
            await allowResponse.Task.WaitAsync(TestContext.Current.CancellationToken);

            byte[] responseBytes = SingleInstanceCommandResultParser.Serialize(
                new SingleInstanceCommandResult(0, ProtocolVersion: 1));
            await server.WriteAsync(BitConverter.GetBytes(responseBytes.Length), TestContext.Current.CancellationToken);
            await server.WriteAsync(responseBytes, TestContext.Current.CancellationToken);
            await server.FlushAsync(TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        try
        {
            using var helper = new SingleInstanceHelper(mutexName, pipeName);
            Task<SingleInstanceAcquireResult> acquireTask = Task.Run(
                () => helper.TryAcquireDetailed(showUserErrors: false),
                TestContext.Current.CancellationToken);

            await requestRead.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.False(acquireTask.IsCompleted);
            allowResponse.TrySetResult();
            SingleInstanceAcquireResult result = await acquireTask.WaitAsync(
                TimeSpan.FromSeconds(3),
                TestContext.Current.CancellationToken);

            Assert.True(result.ExistingHealthy);
            Assert.True(helper.LastSignalExistingSucceeded);
            Assert.Equal(TokenImpersonationLevel.Identification, observedImpersonation);
        }
        finally
        {
            allowResponse.TrySetResult();
            await serverTask;
        }
    }

    [Fact]
    public void TryAcquireDetailed_DistinguishesMutexCreationFailureFromContention()
    {
        string name = $"AudioPilot.Tests.Mutex.{Guid.NewGuid():N}";
        using var collision = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        using var helper = new SingleInstanceHelper(name, $"{name}.Activation");

        var result = helper.TryAcquireDetailed(showUserErrors: false);

        Assert.False(helper.ExistingInstanceDetected);
        Assert.Equal(SingleInstanceAcquireDisposition.AcquisitionFailed, result.Disposition);
        Assert.Equal(SingleInstanceSignalFailureKind.AcquisitionFailed, helper.LastSignalFailureKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PeerDisconnectAfterSubmissionLeavesCommandOutcomeUnknown(bool partialResponse)
    {
        string mutexName = $"AudioPilot.Tests.Mutex.{Guid.NewGuid():N}";
        string pipeName = $"{mutexName}.Activation";
        using var mutex = new Mutex(false, mutexName);
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = new SingleInstanceHelper(mutexName, pipeName);
        Task<SingleInstanceAcquireResult> pending = Task.Run(() => client.TryAcquireDetailed("test-request"), deadline.Token);
        await server.WaitForConnectionAsync(deadline.Token);
        byte[] header = new byte[sizeof(int)];
        await server.ReadExactlyAsync(header, deadline.Token);
        byte[] request = new byte[BitConverter.ToInt32(header)];
        await server.ReadExactlyAsync(request, deadline.Token);
        Assert.Equal("test-request", Encoding.UTF8.GetString(request));
        if (partialResponse)
        {
            await server.WriteAsync(BitConverter.GetBytes(20), deadline.Token);
            await server.WriteAsync("{\"exitCode\":"u8.ToArray(), deadline.Token);
        }
        await server.DisposeAsync();

        Assert.Equal(SingleInstanceSignalFailureKind.OutcomeUnknown, (await pending.WaitAsync(deadline.Token)).FailureKind);
    }

    [Fact]
    public void TryAcquireDetailed_WhenExistingInstanceUnreachable_ReturnsUnresponsiveConnectionFailure()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var orphanedMutex = new Mutex(true, mutexName, out bool createdNew);
        Assert.True(createdNew);

        using var helper = new SingleInstanceHelper(mutexName, pipeName);

        SingleInstanceAcquireResult result = helper.TryAcquireDetailed(
            new CliCommand { Action = CliAction.SwitchOutput }.ToPipePayload(),
            showUserErrors: false);

        Assert.False(result.Acquired);
        Assert.True(result.ExistingUnresponsive);
        Assert.Equal(SingleInstanceSignalFailureKind.ConnectionFailed, result.FailureKind);
        Assert.Equal(SingleInstanceSignalFailureKind.ConnectionFailed, helper.LastSignalFailureKind);
    }

    [Fact]
    public async Task TryAcquireDetailed_WhenExistingInstanceReturnsInvalidResponse_ReturnsUnresponsiveInvalidResponse()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var orphanedMutex = new Mutex(true, mutexName, out bool createdNew);
        Assert.True(createdNew);
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task serverTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();

            byte[] lengthBuffer = new byte[sizeof(int)];
            int bytesRead = await server.ReadAsync(lengthBuffer);
            Assert.Equal(sizeof(int), bytesRead);

            int payloadLength = BitConverter.ToInt32(lengthBuffer, 0);
            byte[] payloadBuffer = new byte[payloadLength];
            int offset = 0;
            while (offset < payloadLength)
            {
                offset += await server.ReadAsync(payloadBuffer.AsMemory(offset, payloadLength - offset));
            }

            byte[] invalidPayload = Encoding.UTF8.GetBytes("not-json");
            byte[] invalidLength = BitConverter.GetBytes(invalidPayload.Length);
            await server.WriteAsync(invalidLength);
            await server.WriteAsync(invalidPayload);
            await server.FlushAsync();
        }, TestContext.Current.CancellationToken);

        using var helper = new SingleInstanceHelper(mutexName, pipeName);
        SingleInstanceAcquireResult result = helper.TryAcquireDetailed(
            new CliCommand { Action = CliAction.SwitchOutput }.ToPipePayload(),
            showUserErrors: false);

        Assert.False(result.Acquired);
        Assert.True(result.ExistingUnresponsive);
        Assert.Equal(SingleInstanceSignalFailureKind.InvalidResponse, result.FailureKind);
        Assert.Equal(SingleInstanceSignalFailureKind.InvalidResponse, helper.LastSignalFailureKind);
        await serverTask;
    }

    [Fact]
    public async Task TryAcquireDetailed_WhenExistingInstanceStallsAfterConnect_ReturnsOutcomeUnknown()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var orphanedMutex = new Mutex(true, mutexName, out bool createdNew);
        Assert.True(createdNew);
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        Task connectionTask = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);

        using var clock = new ManualTimeProvider();
        using var helper = new SingleInstanceHelper(mutexName, pipeName, responseTimeoutMs: 100, timeProvider: clock);
        var acquire = Task.Run(() => helper.TryAcquireDetailed(
            new CliCommand { Action = CliAction.SwitchOutput }.ToPipePayload(), showUserErrors: false), TestContext.Current.CancellationToken);
        await connectionTask;
        await server.ReadExactlyAsync(new byte[sizeof(int)], TestContext.Current.CancellationToken);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        SingleInstanceAcquireResult result = await acquire.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.False(result.Acquired);
        Assert.True(result.ExistingUnresponsive);
        Assert.Equal(SingleInstanceSignalFailureKind.OutcomeUnknown, result.FailureKind);
        Assert.Equal(SingleInstanceSignalFailureKind.OutcomeUnknown, helper.LastSignalFailureKind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TryAcquire_CommandForwarding_ReportsProtocolMismatch(bool unsupportedReplyVersion)
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        first.CommandRequested += (payload, cancellationToken) =>
        {
            return Task.FromResult(
                CliCommand.TryFromPipePayload(payload, out _)
                    ? new SingleInstanceCommandResult(0, "ok", ProtocolVersion: 99)
                    : new SingleInstanceCommandResult(6, ErrorCode: "forwarded-protocol-mismatch", ErrorMessage: "The running AudioPilot instance uses an incompatible CLI forwarding protocol.", ProtocolVersion: 1));
        };

        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        string request = unsupportedReplyVersion ? new CliCommand { Action = CliAction.Show }.ToPipePayload() : "not-json";
        Assert.False(second.TryAcquire(request));
        Assert.True(second.LastSignalExistingSucceeded);
        Assert.Equal(6, second.LastSignalExitCode);
        Assert.Equal("forwarded-protocol-mismatch", second.LastSignalErrorCode);
        Assert.Equal("The running AudioPilot instance uses an incompatible CLI forwarding protocol.", second.LastSignalErrorMessage);
        Assert.Equal(unsupportedReplyVersion ? 99 : 1, second.LastSignalProtocolVersion);
    }

    [Fact]
    public async Task TryAcquire_CommandForwarding_WhenHandlerThrows_ReceivesRuntimeFailure()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var first = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(first.TryAcquire());

        first.CommandRequested += (_, _) => throw new InvalidOperationException("handler-failed");

        await first.ActivationListenerReadyForTests;

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(second.TryAcquire(new CliCommand { Action = CliAction.Status }.ToPipePayload()));
        Assert.True(second.LastSignalExistingSucceeded);
        Assert.Equal(7, second.LastSignalExitCode);
        Assert.Equal("forwarded-runtime-failed", second.LastSignalErrorCode);
        Assert.Equal("Command execution failed in the running UI host.", second.LastSignalErrorMessage);
    }

    [Fact]
    public async Task ActivationListener_WhenClientConnectsAndSendsNothing_TimesOutAndAcceptsNextClient()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        var activationSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var clock = new ManualTimeProvider();
        await using var first = new SingleInstanceHelper(mutexName, pipeName, requestReadTimeoutMs: 100, timeProvider: clock);
        first.ActivationRequested += (_, _) => activationSignal.TrySetResult(true);
        Assert.True(first.TryAcquire());

        await first.ActivationListenerReadyForTests;

        await using var stalledClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await stalledClient.ConnectAsync(3000, TestContext.Current.CancellationToken);
        await clock.WaitForTimerAsync();
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await first.RequestReadTimedOutForTests.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        using var second = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(second.TryAcquire());
        Assert.True(second.LastSignalExistingSucceeded);

        bool activated = await activationSignal.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(activated);
    }

    [Fact]
    public async Task Dispose_AfterAcquire_ClearsActivationListenerState()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        var helper = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(helper.TryAcquire());

        await helper.ActivationListenerReadyForTests;

        var ctsField = typeof(SingleInstanceHelper).GetField("_activationListenerCts", BindingFlags.Instance | BindingFlags.NonPublic);
        var taskField = typeof(SingleInstanceHelper).GetField("_activationListenerTask", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(ctsField);
        Assert.NotNull(taskField);

        var listenerTask = taskField!.GetValue(helper) as Task;
        Assert.NotNull(listenerTask);

        helper.Dispose();

        Assert.Null(ctsField!.GetValue(helper));
        Assert.Null(taskField.GetValue(helper));

        await listenerTask!;
    }

    [Fact]
    public async Task Dispose_AfterAcquire_AllowsNextInstanceToBecomePrimary()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        var firstActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = new SingleInstanceHelper(mutexName, pipeName);
        first.ActivationRequested += (_, _) => firstActivation.TrySetResult(true);
        Assert.True(first.TryAcquire());
        await first.ActivationListenerReadyForTests;

        await first.DisposeAsync();

        var secondActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var second = new SingleInstanceHelper(mutexName, pipeName);
        second.ActivationRequested += (_, _) => secondActivation.TrySetResult(true);
        Assert.True(second.TryAcquire());
        await second.ActivationListenerReadyForTests;

        using var third = new SingleInstanceHelper(mutexName, pipeName);
        Assert.False(third.TryAcquire());

        bool activated = await secondActivation.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.True(activated);
        Assert.False(firstActivation.Task.IsCompleted);
    }

    [Fact]
    public void TryAcquire_WhenAlreadyOwned_IsIdempotent()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        using var helper = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(helper.TryAcquire());

        var ctsField = typeof(SingleInstanceHelper).GetField("_activationListenerCts", BindingFlags.Instance | BindingFlags.NonPublic);
        var taskField = typeof(SingleInstanceHelper).GetField("_activationListenerTask", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(ctsField);
        Assert.NotNull(taskField);

        object? firstCts = ctsField!.GetValue(helper);
        object? firstTask = taskField!.GetValue(helper);

        Assert.True(helper.TryAcquire());
        Assert.Same(firstCts, ctsField.GetValue(helper));
        Assert.Same(firstTask, taskField.GetValue(helper));
    }

    [Fact]
    public async Task BeginShutdown_StopsForwardingButRetainsOwnershipUntilAsyncDisposeCompletes()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutexName = $"AudioPilot.Tests.Mutex.{scope}";
        string pipeName = $"AudioPilot.Tests.Pipe.{scope}";

        var first = new SingleInstanceHelper(mutexName, pipeName);
        first.ActivationRequested += static (_, _) => { };
        first.CommandRequested += static (_, _) => Task.FromResult(new SingleInstanceCommandResult(0));
        Assert.True(first.TryAcquire());
        await first.ActivationListenerReadyForTests;

        first.BeginShutdown();

        Assert.True(first.IsShutdownStartedForTests);
        Assert.False(first.HasActivationRequestedSubscribersForTests);
        Assert.False(first.HasCommandRequestedSubscribersForTests);
        Assert.Throws<ObjectDisposedException>(() => first.TryAcquire());

        using (var blockedSecond = new SingleInstanceHelper(mutexName, pipeName))
        {
            SingleInstanceAcquireResult blockedResult = blockedSecond.TryAcquireDetailed(showUserErrors: false);
            Assert.False(blockedResult.Acquired);
        }

        await first.DisposeAsync();

        await using var replacement = new SingleInstanceHelper(mutexName, pipeName);
        Assert.True(replacement.TryAcquire());
        await replacement.ActivationListenerReadyForTests;
    }

    [Theory]
    [InlineData(SingleInstanceHelper.SecurityMandatoryHighRid, SingleInstanceHelper.SecurityMandatoryMediumRid, false)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryHighRid, SingleInstanceHelper.SecurityMandatoryLowRid, false)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryHighRid, null, false)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryHighRid, SingleInstanceHelper.SecurityMandatoryHighRid, true)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryMediumRid, SingleInstanceHelper.SecurityMandatoryLowRid, false)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryMediumRid, SingleInstanceHelper.SecurityMandatoryUntrustedRid, false)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryMediumRid, SingleInstanceHelper.SecurityMandatoryMediumRid, true)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryMediumRid, SingleInstanceHelper.SecurityMandatoryHighRid, true)]
    [InlineData(SingleInstanceHelper.SecurityMandatoryMediumRid, null, false)]
    [InlineData(null, SingleInstanceHelper.SecurityMandatoryMediumRid, false)]
    public void IsClientIntegrityAllowed_EnforcesMandatoryIntegrityBoundaries(uint? serverRid, uint? clientRid, bool expected)
    {
        Assert.Equal(expected, SingleInstanceHelper.IsClientIntegrityAllowed(serverRid, clientRid));
    }

    private sealed class RejectingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            throw new InvalidOperationException("The pipe acknowledgement captured the caller synchronization context.");
    }
}

