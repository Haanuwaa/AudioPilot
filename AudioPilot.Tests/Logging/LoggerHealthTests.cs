using System.Reflection;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Logging;

[Collection("LogPrivacy")]
public sealed class LoggerHealthTests : IDisposable
{
    [Fact]
    public async Task FileWriteHealthReportsFailureIndependentlyOfQueueDropsAndClearsOnRecovery()
    {
        string path = Path.Combine(_directory.Root, "write-health.log");
        using var logger = new Logger(_directory.Root, "write-health.log");
        Directory.CreateDirectory(path);
        logger.Info("Test", "A failed write must be observable.");
        await TestExecutionGuards.WaitUntilAsync(() => logger.CaptureHealth().LastWriteSucceeded == false,
            "The file write failure was not captured.", TimeSpan.FromSeconds(10));
        var failure = logger.CaptureHealth();
        Assert.NotNull(failure.LastWriteError);
        Assert.Equal(1, failure.FailedWriteBatches);
        Assert.Equal(0, logger.TotalDroppedCount);
        Assert.DoesNotContain(_directory.Root, failure.LastWriteError, StringComparison.OrdinalIgnoreCase);
        Directory.Delete(path);
        logger.Info("Test", "Recovered.");
        await TestExecutionGuards.WaitUntilAsync(() => logger.CaptureHealth().LastWriteSucceeded == true,
            "The successful file write did not clear the failure.", TimeSpan.FromSeconds(10));
        Assert.Null(logger.CaptureHealth().LastWriteError);
        Assert.Equal(1, logger.CaptureHealth().FailedWriteBatches);
    }

    [Fact]
    public async Task UnavailableLogDirectoryDoesNotPreventConstructionAndRecoversOnTheNextWrite()
    {
        string root = Path.Combine(_directory.Root, "blocked-log-directory");
        File.WriteAllText(root, "keep this file");
        using var logger = new Logger(root);
        Assert.Equal(nameof(IOException), logger.CaptureHealth().FileDirectoryError);
        logger.Info("Test", "unavailable");
        await TestExecutionGuards.WaitUntilAsync(() => logger.CaptureHealth().FailedWriteBatches == 1,
            "Expected one failed batch while the log folder was unavailable.", TimeSpan.FromSeconds(5));
        Assert.Equal("keep this file", File.ReadAllText(root));

        File.Delete(root);
        logger.Info("Test", "after directory recovered");
        Assert.True(await logger.TryDrainAsync());
        var health = logger.CaptureHealth();
        Assert.True(health.LastWriteSucceeded);
        Assert.Null(health.FileDirectoryError);
        Assert.Equal(1, health.FailedWriteBatches);
        Assert.Contains("after directory recovered", logger.DisposeAndReadLogTextForTests(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShutdownReportsDeferredCleanupWithoutWaitingOnBlockedConsole()
    {
        using var logger = new Logger(_directory.Root, "blocked-console.log", Logger.LoggerWriteMode.FileBacked, disposeWaitMs: 100);
        TestPrivateAccess.SetField(logger, "_consoleAttached", true);
        TextWriter original = Console.Out;
        using var writer = new BlockedConsoleWriter();
        Console.SetOut(writer);
        try
        {
            logger.Info("Test", "blocked on console after file write");
            Assert.True(writer.Entered.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(await logger.TryDrainAsync().WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
            Assert.False(logger.IsShutdownComplete);
        }
        finally
        {
            writer.Resume.Set();
            Console.SetOut(original);
        }
        await TestExecutionGuards.WaitUntilAsync(() => logger.IsShutdownComplete,
            "The logger did not finish draining after console output resumed.", TimeSpan.FromSeconds(5));
        Assert.True(await logger.TryDrainAsync());
    }

    private sealed class BlockedConsoleWriter : StringWriter
    {
        internal ManualResetEventSlim Entered { get; } = new();
        internal ManualResetEventSlim Resume { get; } = new();

        public override void WriteLine(string? value)
        {
            Entered.Set();
            if (!Resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            base.WriteLine(value);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Entered.Dispose();
                Resume.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [Theory]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("")]
    [InlineData("invalid")]
    public void ApplyingAnInvalidLevel_RestoresInfoEvenWhenLoggingWasDisabled(string level)
    {
        using var logger = Logger.CreateInMemoryForTests();
        logger.MinimumLevel = LogLevel.None;
        logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = level } });
        Assert.Equal(LogLevel.Info, logger.MinimumLevel);
        Assert.True(logger.IsEnabled(LogLevel.Fatal));
        Assert.False(logger.IsEnabled(LogLevel.Trace));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AsyncLogCleanup_DoesNotBlockTheCallerOrDeleteLogsAfterReenabling(bool reenable)
    {
        string path = Path.Combine(_directory.Root, "async-level.log");
        File.WriteAllText(path, "existing history");
        using var logger = new Logger(_directory.Root, "async-level.log");
        Lock fileLock = TestPrivateAccess.GetField<Lock>(logger, "_fileLock");
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task holder = Task.Run(() =>
        {
            lock (fileLock)
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            }
        }, TestContext.Current.CancellationToken);
        Task cleanup = Task.CompletedTask;
        Task? disposal = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            cleanup = logger.ApplyLogLevelAsync(new Settings { Diagnostics = new() { LogLevel = "None" } });
            Assert.False(cleanup.IsCompleted);
            Assert.False(logger.IsEnabled(LogLevel.Fatal));
            if (reenable)
            {
                await logger.ApplyLogLevelAsync(new Settings());
                logger.Info("Test", "new history after reenabling");
            }
            disposal = logger.DisposeAsync().AsTask();
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(holder, cleanup, disposal ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        if (reenable)
        {
            Assert.Contains("existing history", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.Contains("new history after reenabling", File.ReadAllText(path), StringComparison.Ordinal);
        }
        else Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalDeadlineCoversTheFileLockAndRetainsPrimitivesUntilTheDrainStops(bool asyncDisposal)
    {
        using var logger = Logger.CreateWithWriterTaskForTests(Task.CompletedTask, disposeWaitMs: 20);
        Assert.True(logger.TryEnqueueForTests("message waiting for the file lock"));
        Lock fileLock = TestPrivateAccess.GetField<Lock>(logger, "_fileLock");
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task holder = Task.Run(() =>
        {
            lock (fileLock)
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            }
        }, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var invocationReturned = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task caller = Task.Run(() =>
        {
            if (asyncDisposal) invocationReturned.SetResult(logger.DisposeAsync().AsTask());
            else { logger.Dispose(); invocationReturned.SetResult(Task.CompletedTask); }
        }, TestContext.Current.CancellationToken);
        try
        {
            Task boundedDisposal = await invocationReturned.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await boundedDisposal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(logger.WriterPrimitivesDisposedForTests);
        }
        finally { release.Set(); }
        await Task.WhenAll(caller, holder).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await TestExecutionGuards.WaitUntilAsync(() => logger.WriterPrimitivesDisposedForTests,
            "Logger primitives were not released after the actual drain stopped.", TimeSpan.FromSeconds(5));
        Assert.Contains("message waiting for the file lock", logger.DisposeAndReadLogTextForTests(), StringComparison.Ordinal);
    }

    private readonly TestScopedDirectory _directory;

    public LoggerHealthTests()
    {
        _directory = new TestScopedDirectory(nameof(LoggerHealthTests));
    }

    [Fact]
    public void TryEnqueueForTests_ReportsOverflow_AndIncrementsDropCounters()
    {
        using var logger = new Logger(_directory.Root, "health-overflow.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        long beforePending = logger.PendingDroppedCount;
        long beforeTotal = logger.TotalDroppedCount;

        logger.SetQueueDepthForTests(logger.MaxQueueCapacity);
        bool enqueued = logger.TryEnqueueForTests("line");

        Assert.False(enqueued);
        Assert.True(logger.PendingDroppedCount > beforePending);
        Assert.True(logger.TotalDroppedCount > beforeTotal);
    }

    [Fact]
    public void LargeMessageBudgetLeavesRoomForNormalEntriesAndIsReleasedWhenCleared()
    {
        using var logger = Logger.CreateInMemoryForTests();
        string large = new('x', 64 * 1024);
        for (int index = 0; index < 128; index++) Assert.True(logger.TryEnqueueForTests(large));
        Assert.False(logger.TryEnqueueForTests(large));
        Assert.Equal(1, logger.TotalDroppedCount);
        Assert.True(logger.TryEnqueueForTests("regular entry"));
        Assert.Equal(129, logger.QueueDepth);
        logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });
        Assert.Equal(0, logger.QueueDepth);
        logger.MinimumLevel = LogLevel.Info;
        Assert.True(logger.TryEnqueueForTests(large));
    }

    [Fact]
    public void QueueCapacityReservation_AllowsOnlyRemainingSlots_UnderConcurrency()
    {
        using Logger logger = Logger.CreateInMemoryForTests();
        logger.SetQueueDepthForTests(logger.MaxQueueCapacity - 1);
        int successfulReservations = 0;

        Parallel.For(0, 64, _ =>
        {
            if (logger.TryReserveQueueSlotForTests())
            {
                Interlocked.Increment(ref successfulReservations);
            }
        });

        Assert.Equal(1, successfulReservations);
        Assert.Equal(logger.MaxQueueCapacity, logger.QueueDepth);
        logger.SetQueueDepthForTests(0);
    }

    [Fact]
    public void Dispose_DrainsQueueDepthToZero()
    {
        var logger = new Logger(_directory.Root, "health-drain.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        for (int i = 0; i < 2000; i++)
        {
            logger.Trace("Health", $"message-{i}");
        }

        logger.Dispose();

        Assert.Equal(0, logger.QueueDepth);
    }

    [Fact]
    public async Task DisposeAsync_DrainsQueueDepthToZero()
    {
        var logger = new Logger(_directory.Root, "health-async-drain.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        for (int i = 0; i < 2000; i++)
        {
            logger.Trace("Health", $"message-{i}");
        }

        await logger.DisposeAsync();

        Assert.Equal(0, logger.QueueDepth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispose_WhenWriterTimesOut_DefersPrimitiveDisposalUntilWriterCompletes(bool disposeAsync)
    {
        var writerCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Logger logger = Logger.CreateWithWriterTaskForTests(writerCompletion.Task, disposeWaitMs: 20);

        if (disposeAsync)
        {
            await logger.DisposeAsync();
        }
        else
        {
            logger.Dispose();
        }

        Assert.False(logger.WriterPrimitivesDisposedForTests);

        writerCompletion.TrySetResult();
        await TestExecutionGuards.WaitUntilAsync(
            () => logger.WriterPrimitivesDisposedForTests,
            "Logger writer primitives were not disposed after the timed-out writer completed.",
            TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Dispose_ReleasesWriterResourcesWithinTimeout()
    {
        const string fileName = "health-dispose-release.log";
        string logPath = Path.Combine(_directory.Root, fileName);

        var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Trace
        };

        for (int i = 0; i < 256; i++)
        {
            logger.Trace("Health", $"message-{i}");
        }

        logger.Dispose();

        bool released = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    using var stream = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
            },
            TimeSpan.FromSeconds(2));

        Assert.True(released);
    }

    [Fact]
    public void Dispose_CanBeCalledMultipleTimes()
    {
        var logger = new Logger(_directory.Root, "health-dispose-idempotent.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        logger.Trace("Health", "first");

        logger.Dispose();
        logger.Dispose();

        Assert.False(logger.IsEnabled(LogLevel.Trace));
    }

    [Fact]
    public async Task Dispose_WaitsForInFlightMessageFactory_AndPersistsMessage()
    {
        const string fileName = "health-dispose-inflight.log";
        using var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Trace
        };

        var factoryEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFactoryToFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task producerTask = Task.Run(() =>
            logger.Info("Health", () =>
            {
                factoryEntered.TrySetResult(true);
                allowFactoryToFinish.Task.GetAwaiter().GetResult();
                return "in-flight-message";
            }), TestContext.Current.CancellationToken);

        Task? disposeTask = null;
        Lock producerLock = TestPrivateAccess.GetField<Lock>(logger, "_producerStateLock");
        try
        {
            await factoryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            disposeTask = Task.Run(logger.Dispose, TestContext.Current.CancellationToken);
            await TestExecutionGuards.WaitUntilAsync(() =>
            {
                lock (producerLock) return TestPrivateAccess.GetField<TaskCompletionSource<bool>?>(logger, "_activeProducerCompletionSource") != null;
            }, "Logger disposal did not reach the accepted-producer wait.", TimeSpan.FromSeconds(2));
            Assert.False(logger.IsEnabled(LogLevel.Trace));
            Assert.False(logger.WriterPrimitivesDisposedForTests);
            Assert.False(producerTask.IsCompleted);
            Assert.False(disposeTask.IsCompleted);
        }
        finally
        {
            allowFactoryToFinish.TrySetResult(true);
            await Task.WhenAll(producerTask, disposeTask ?? Task.CompletedTask)
                .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }

        string logText = logger.DisposeAndReadLogTextForTests();
        Assert.Contains("in-flight-message", logText, StringComparison.Ordinal);
        Assert.Equal(0, logger.QueueDepth);
    }

    [Fact]
    public void IsEnabled_ReturnsFalseForFatal_WhenMinimumLevelIsNone()
    {
        using var logger = new Logger(_directory.Root, "health-none-level.log")
        {
            MinimumLevel = LogLevel.None
        };

        Assert.False(logger.IsEnabled(LogLevel.Fatal));
    }

    [Fact]
    public void ApplyLogLevel_None_DeletesExistingLogFile()
    {
        const string fileName = "health-none-delete.log";
        string logPath = Path.Combine(_directory.Root, fileName);

        using var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Info
        };

        logger.Info("Health", "create-file");
        logger.Dispose();

        Assert.True(File.Exists(logPath));

        using var loggerForApply = new Logger(_directory.Root, fileName);
        loggerForApply.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });

        Assert.False(File.Exists(logPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablingLogging_RemovesOtherFilesWhenOneLogIsLocked(bool lockActiveLog)
    {
        const string name = "health-none-locked.log";
        string active = Path.Combine(_directory.Root, name);
        string backupDirectory = Path.Combine(_directory.Root, "backups");
        Directory.CreateDirectory(backupDirectory);
        string[] paths = [active, Path.Combine(backupDirectory, name + ".bak"), Path.Combine(backupDirectory, name + ".bak.1")];
        foreach (string path in paths) File.WriteAllText(path, "private history");
        string unrelated = Path.Combine(backupDirectory, "settings.json.bak");
        File.WriteAllText(unrelated, "settings history");
        string locked = paths[lockActiveLog ? 0 : 1];
        using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using (var logger = new Logger(_directory.Root, name))
            logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });

        Assert.True(File.Exists(locked));
        foreach (string path in paths.Where(path => path != locked)) Assert.False(File.Exists(path), path);
        Assert.Equal("settings history", File.ReadAllText(unrelated));
    }

    [Fact]
    public void RotationCount_Increments_WhenLogExceedsMaxSize()
    {
        using var logger = new Logger(_directory.Root, "health-rotation.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        string payload = new('Y', 64 * 1024);
        for (int i = 0; i < 120; i++)
        {
            logger.Trace("Health", payload);
        }

        logger.Dispose();

        Assert.True(logger.RotationCount > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisablingLogging_DiscardsAnAlreadyDequeuedBatchEvenIfLoggingResumes(bool reenable)
    {
        const string fileName = "health-none-dequeued.log";
        string path = Path.Combine(_directory.Root, fileName);
        using var logger = new Logger(_directory.Root, fileName);
        logger.Info("Health", "seed");
        Assert.Contains("seed", TestLogFileAssert.WaitForLogText(path, "seed", timeoutMs: 10_000), StringComparison.Ordinal);
        var fileLock = (Lock)typeof(Logger).GetField("_fileLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(logger)!;
        lock (fileLock)
        {
            logger.Info("Health", "dequeued-before-disable");
            Assert.True(SpinWait.SpinUntil(() => logger.QueueDepth == 0, TimeSpan.FromSeconds(2)));
            logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });
            if (reenable) logger.ApplyLogLevel(new Settings());
        }
        logger.Dispose();
        if (reenable)
        {
            string persisted = logger.DisposeAndReadLogTextForTests();
            Assert.Contains("Log level set to: Info", persisted, StringComparison.Ordinal);
            Assert.DoesNotContain("dequeued-before-disable", persisted, StringComparison.Ordinal);
        }
        else Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisablingLogging_DiscardsAMessageFactoryThatCompletesAfterDeletion(bool inMemory)
    {
        using var logger = inMemory ? Logger.CreateInMemoryForTests() : new Logger(_directory.Root, "health-none-factory.log");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task producer = Task.Run(() => logger.Info("Health", () =>
        {
            entered.SetResult();
            resume.Task.GetAwaiter().GetResult();
            return "completed-after-disable";
        }), TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });
        }
        finally { resume.TrySetResult(); }
        await producer;
        Assert.Empty(logger.DisposeAndReadLogTextForTests());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedactingAgain_DiscardsInFlightRawMessages(bool disableFirst)
    {
        using var logger = new Logger(_directory.Root, "privacy-transition.log");
        logger.ApplyLogLevel(new Settings { Diagnostics = new() { RedactLogContent = false } });
        var captured = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task producer = Task.Run(() => logger.Info("Health", () =>
        {
            string message = LogPrivacy.Device("private-before-change");
            captured.SetResult(message);
            resume.Task.GetAwaiter().GetResult();
            return message;
        }), TestContext.Current.CancellationToken);
        try
        {
            Assert.Contains("raw:", await captured.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken), StringComparison.Ordinal);
            if (disableFirst) logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });
            logger.ApplyLogLevel(new Settings());
        }
        finally
        {
            resume.TrySetResult();
            LogPrivacy.ApplySettings(null);
        }
        await producer;
        logger.Info("Health", "new-policy-message");
        string persisted = logger.DisposeAndReadLogTextForTests();
        Assert.DoesNotContain("private-before-change", persisted, StringComparison.Ordinal);
        Assert.Contains("new-policy-message", persisted, StringComparison.Ordinal);
    }

    [Fact]
    public void Rotation_UsesUtf8BytesForNonAsciiMessages()
    {
        const string fileName = "health-utf8-rotation.log";
        string path = Path.Combine(_directory.Root, fileName);
        using (var stream = File.Create(path))
            stream.SetLength(AudioPilot.Constants.AppConstants.Logging.MaxLogFileBytes - 10000);
        using var logger = new Logger(_directory.Root, fileName);
        logger.Info("Health", new string('\u4E2D', 4000));
        logger.Dispose();
        Assert.Equal(1, logger.RotationCount);
        Assert.InRange(new FileInfo(path).Length, 12000, 13000);
    }

    [Fact]
    public void Warning_WithException_SanitizesPathInExceptionMessage()
    {
        const string fileName = "health-sanitize.log";
        string logPath = Path.Combine(_directory.Root, fileName);
        const string rawPath = @"C:\path\to\settings.json";

        using var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Trace
        };

        var ex = new IOException($"Failed to open {rawPath} for read");
        logger.Warning("Health", "path-sanitize-check", nameof(Warning_WithException_SanitizesPathInExceptionMessage), ex);
        logger.Dispose();

        string logText = TestLogFileAssert.WaitForLogText(logPath, "hash=");
        Assert.Contains("hash=", logText);
        Assert.DoesNotContain(rawPath, logText);
    }

    [Fact]
    public void Debug_WithException_SanitizesPathInExceptionMessage()
    {
        const string fileName = "health-debug-sanitize.log";
        string logPath = Path.Combine(_directory.Root, fileName);
        const string rawPath = @"C:\\private\\secret\\settings.json";

        using var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Trace
        };

        var ex = new IOException($"Failed to open {rawPath} in debug");
        logger.Log(LogLevel.Debug, "Health", "debug-path-sanitize-check", nameof(Debug_WithException_SanitizesPathInExceptionMessage), ex);
        logger.Dispose();

        string logText = TestLogFileAssert.WaitForLogText(logPath, "hash=");
        Assert.Contains("hash=", logText);
        Assert.DoesNotContain(rawPath, logText);
    }

    [Fact]
    public void Warning_WithException_SanitizesUncPathInExceptionMessage()
    {
        const string fileName = "health-unc-sanitize.log";
        string logPath = Path.Combine(_directory.Root, fileName);
        const string rawPath = @"\\\\server\\share\\secrets.txt";

        using var logger = new Logger(_directory.Root, fileName)
        {
            MinimumLevel = LogLevel.Trace
        };

        var ex = new IOException($"UNC open failed: {rawPath}");
        logger.Warning("Health", "unc-path-sanitize-check", nameof(Warning_WithException_SanitizesUncPathInExceptionMessage), ex);
        logger.Dispose();

        string logText = TestLogFileAssert.WaitForLogText(logPath, "hash=");
        Assert.Contains("hash=", logText);
        Assert.DoesNotContain(rawPath, logText);
    }

    [Fact]
    public void SanitizeExceptionDetails_RemovesUncPathsFromStackTraceText()
    {
        const string rawDetails = "\n  Exception: IOException: boom\n   at AudioPilot.Tests.Logging.LoggerHealthTests.Test() in \\\\server\\share\\secret\\LoggerHealthTests.cs:line 42";

        string sanitized = Logger.SanitizeExceptionDetails(rawDetails);

        Assert.Contains("at AudioPilot.Tests.Logging.LoggerHealthTests.Test()", sanitized);
        Assert.DoesNotContain("\\\\server\\share\\secret", sanitized);
        Assert.DoesNotContain("LoggerHealthTests.cs:line 42", sanitized);
    }

    [Fact]
    public void WriteBatch_WhenFallbackTriggered_EmitsExceptionTypeWithoutRawMessage()
    {
        using var logger = new Logger(_directory.Root, "health-fallback.log")
        {
            MinimumLevel = LogLevel.Trace
        };

        TestPrivateAccess.SetField(logger, "_logFilePath", _directory.Root);
        TestPrivateAccess.SetField(logger, "_consoleAttached", true);
        MethodInfo? writeBatch = typeof(Logger).GetMethod("WriteBatch", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(writeBatch);

        using var consoleCapture = new StringWriter();
        TextWriter originalOut = Console.Out;
        Console.SetOut(consoleCapture);
        try
        {
            var logEntry = new Logger.LogEntry(DateTime.Now, LogLevel.Info, "Test", "queued-message", null, null, logger.CapturePolicy());
            writeBatch!.Invoke(logger, [new List<Logger.LogEntry> { logEntry }]);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        string output = consoleCapture.ToString();
        Assert.Contains("Failed to write to log file: UnauthorizedAccessException", output, StringComparison.Ordinal);
        Assert.Contains("queued-message", output, StringComparison.Ordinal);
        Assert.DoesNotContain(_directory.Root, output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WriteBatch_WhenFileAndConsoleFail_ContainsFailureAndCanResumeFileWrites()
    {
        const string fileName = "health-fallback-recovery.log";
        using var logger = new Logger(_directory.Root, fileName);
        string logPath = Path.Combine(_directory.Root, fileName);
        TestPrivateAccess.SetField(logger, "_logFilePath", _directory.Root);
        TestPrivateAccess.SetField(logger, "_consoleAttached", true);
        MethodInfo? writeBatch = typeof(Logger).GetMethod("WriteBatch", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(writeBatch);
        var entries = new List<Logger.LogEntry>
        {
            new(DateTime.Now, LogLevel.Info, "Test", "queued-message", null, null, logger.CapturePolicy())
        };

        TextWriter originalOut = Console.Out;
        using var failingOutput = new FailingTextWriter();
        Console.SetOut(failingOutput);
        try
        {
            for (int index = 0; index < 10; index++)
            {
                writeBatch.Invoke(logger, [entries]);
            }
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        Assert.InRange(failingOutput.WriteAttempts, 1, 4);
        TestPrivateAccess.SetField(logger, "_logFilePath", logPath);
        logger.Info("Test", "file-writer-recovered");
        logger.Dispose();
        Assert.Contains("file-writer-recovered", File.ReadAllText(logPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Error_WithAggregateException_RecordsInnerFailuresAndHResultsWithoutPaths()
    {
        using var scope = TestLoggerScope.CreateInMemory("inner-exceptions.log");
        var exception = new AggregateException("operation failed",
            new IOException("wrapper", new System.Runtime.InteropServices.COMException("device disconnected", unchecked((int)0x88890004))),
            new UnauthorizedAccessException(@"Cannot open C:\private\settings.json"));

        scope.Logger.Error("Test", "error-details", exception: exception);
        string text = scope.DisposeAndReadLogText();

        Assert.Contains("Inner exception: IOException", text, StringComparison.Ordinal);
        Assert.Contains("Inner exception: COMException (HRESULT=0x88890004)", text, StringComparison.Ordinal);
        Assert.Contains("Inner exception: UnauthorizedAccessException", text, StringComparison.Ordinal);
        Assert.Contains("hash=", text, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\private", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Error_WithOversizedExceptionDetails_RemainsBounded(bool aggregate)
    {
        using var scope = TestLoggerScope.CreateInMemory("bounded-exceptions.log");
        Exception exception = aggregate
            ? new AggregateException(Enumerable.Range(0, 100).Select(index => new IOException($"failure-{index}")))
            : new IOException(new string('x', 100_000));

        scope.Logger.Error("Test", "bounded-details", exception: exception);
        string text = scope.DisposeAndReadLogText();

        if (aggregate) Assert.Contains("[truncated]", text, StringComparison.Ordinal);
        else Assert.Contains("len=100000 hash=", text, StringComparison.Ordinal);
        Assert.True(text.Length < AudioPilot.Constants.AppConstants.Logging.MaxExceptionDetailsChars + 200);
        Assert.True(text.Split("Inner exception:", StringSplitOptions.None).Length <= 8);
    }

    [Fact]
    public void OversizedMessagesAreOmittedWithoutSplittingRecordsOrRawValues()
    {
        using var scope = TestLoggerScope.CreateInMemory("bounded-entries.log");
        scope.Logger.Info("Test\r\nCategory", "device[raw:\"" + new string('x', 100_000) + "\"]", "Method\nName");
        scope.Logger.Info("Test", "next record");
        string text = scope.DisposeAndReadLogText();
        Assert.Contains(@"Test\r\nCategory", text, StringComparison.Ordinal);
        Assert.Contains(@"Method\nName", text, StringComparison.Ordinal);
        Assert.Contains("[oversized message omitted", text, StringComparison.Ordinal);
        Assert.DoesNotContain("raw:", text, StringComparison.Ordinal);
        Assert.Contains("next record", text, StringComparison.Ordinal);
        Assert.True(text.Length < 1000);
    }

    private sealed class UnreadableException : Exception
    {
        public override string Message => throw new InvalidOperationException();
    }

    [Fact]
    public void ExceptionWithFailingGetterStillLogsTheOriginalType()
    {
        using var scope = TestLoggerScope.CreateInMemory("exception-getter.log");
        scope.Logger.Error("Test", "unexpected failure", exception: new UnreadableException());
        string text = scope.DisposeAndReadLogText();
        Assert.Contains("UnreadableException", text, StringComparison.Ordinal);
        Assert.Contains("[details unavailable]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NonNoneLevelChange_PreservesQueuedEntriesAndEscapesMessageNewlines()
    {
        const string fileName = "level-transition-preserve.log";
        using var logger = new Logger(_directory.Root, fileName);
        MethodInfo? writeBatch = typeof(Logger).GetMethod("WriteBatch", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(writeBatch);

        var infoEntry = new Logger.LogEntry(DateTime.Now, LogLevel.Info, "Startup", "line1\r\nline2", null, null, logger.CapturePolicy());
        logger.MinimumLevel = LogLevel.Debug;
        writeBatch!.Invoke(logger, [new List<Logger.LogEntry> { infoEntry }]);
        logger.Dispose();

        string content = File.ReadAllText(Path.Combine(_directory.Root, fileName));
        Assert.Contains("line1\\r\\nline2", content, StringComparison.Ordinal);
        Assert.DoesNotContain("line1\nline2", content, StringComparison.Ordinal);
    }

    [Fact]
    public void OrphanedRotationTempFiles_AreDeletedWhenDisabledAndPruned()
    {
        const string fileName = "orphan-rotation-cleanup.log";
        string backupsDir = Path.Combine(_directory.Root, "backups");
        Directory.CreateDirectory(backupsDir);
        string orphan1 = Path.Combine(backupsDir, $"{fileName}.rotating.{Guid.NewGuid():N}.tmp");
        string orphan2 = Path.Combine(backupsDir, $"{fileName}.rotating.{Guid.NewGuid():N}.tmp");
        string unrelated = Path.Combine(backupsDir, $"{fileName}.rotating.keep.tmp");
        File.WriteAllText(orphan1, "stale-staging-1");
        File.WriteAllText(unrelated, "unrelated");

        using var logger = new Logger(_directory.Root, fileName);
        MethodInfo? prune = typeof(Logger).GetMethod("PruneOldLogBackups", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(prune);
        prune!.Invoke(logger, null);
        Assert.False(File.Exists(orphan1));
        Assert.True(File.Exists(unrelated));

        File.WriteAllText(orphan2, "stale-staging-2");
        logger.ApplyLogLevel(new Settings { Diagnostics = new() { LogLevel = "None" } });
        Assert.False(File.Exists(orphan2));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void LoggerRefusesToAppendThroughAnActiveHardLink()
    {
        string original = Path.Combine(_directory.Root, "unrelated.txt");
        File.WriteAllText(original, "unchanged");
        TestScopedDirectory.CreateHardLink(Path.Combine(_directory.Root, "linked.log"), original);
        using (var logger = new Logger(_directory.Root, "linked.log"))
            logger.Info("Test", "Fixture entry");
        Assert.Equal("unchanged", File.ReadAllText(original));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoggerSkipsRedirectedFoldersDuringWritingAndCleanup(bool redirectRoot)
    {
        string root = Path.Combine(_directory.Root, "logs");
        string outside = Directory.CreateDirectory(Path.Combine(_directory.Root, "unrelated")).FullName;
        if (!redirectRoot) Directory.CreateDirectory(root);
        string link = redirectRoot ? root : Path.Combine(root, "backups");
        string original = Path.Combine(outside, redirectRoot ? "fixture.log" : "fixture.log.bak");
        File.WriteAllText(original, "unchanged");
        await TestScopedDirectory.CreateJunctionAsync(link, outside);
        try
        {
            using (var logger = new Logger(root, "fixture.log"))
                logger.Info("Test", "Fixture entry");
            Assert.Equal("unchanged", File.ReadAllText(original));
            using var cleanup = new Logger(root, "fixture.log");
            cleanup.ApplyLogLevel("None", true);
            Assert.Equal("unchanged", File.ReadAllText(original));
            if (!redirectRoot) Assert.False(File.Exists(Path.Combine(root, "fixture.log")));
        }
        finally { Directory.Delete(link); }
    }

    private sealed class FailingTextWriter : StringWriter
    {
        public int WriteAttempts { get; private set; }

        public override void WriteLine(string? value)
        {
            WriteAttempts++;
            throw new IOException("console unavailable");
        }
    }

    public void Dispose()
    {
        _directory.Dispose();
    }
}

