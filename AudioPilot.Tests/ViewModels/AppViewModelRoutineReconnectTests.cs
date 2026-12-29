using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Collection("AppDialogServiceIsolation")]
public sealed class AppViewModelRoutineReconnectTests : IDisposable
{
    private readonly AudioDeviceService _audio = new();

    [Fact]
    public async Task ExecuteRoutineAsync_Output_AttemptsBluetoothReconnect_WhenTargetMissingAndReconnectSucceeds()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = true };
        using var logScope = TestLoggerScope.CreateInMemory("routine-output-switch.log");
        var overlayPresenter = new RecordingOverlayPresenter();
        using var harness = CreateHarness(fakeReconnectService, logScope.Logger, overlayPresenter);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-output",
            Name = "Routine Output",
            OutputDeviceId = "missing-output-device",
            OutputDeviceName = "Bluetooth Headset",
        };

        using var trace = OperationTrace.Start("routine-request", logScope.Logger, "routine-request-trace");
        RoutineExecutionResult result = await viewModel.ExecuteRoutineAsync(routine, showOverlay: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Output.FailureDetail));
        Assert.Equal(1, fakeReconnectService.Calls);

        string logText = logScope.DisposeAndReadLogText();
        AssertRoutineOutputSwitchLogOrder(logText);
        Assert.All(logText.Split(Environment.NewLine).Where(line => line.Contains("routine-target-reconnect-", StringComparison.Ordinal)),
            line => Assert.Contains("traceId=routine-request-trace", line));
        Assert.Contains($"routineId={LogPrivacy.Id("routine-output")}", logText, StringComparison.Ordinal);
        Assert.Contains($"routineName={LogPrivacy.Label("Routine Output")}", logText, StringComparison.Ordinal);
        Assert.Contains("opId=routine-output-reconnect:", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("opId=routine-output-reconnect:routine-output", logText, StringComparison.Ordinal);
        if (logText.Contains("routine-output-switch-started", StringComparison.Ordinal))
        {
            Assert.Contains("opId=routine-output:", logText, StringComparison.Ordinal);
            Assert.DoesNotContain("opId=routine-output:routine-output", logText, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("Routine Output", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Bluetooth Headset", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteRoutineAsync_Output_UsesFallbackReconnect_WhenPairDoesNotReconnectTarget()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService();
        fakeReconnectService.EnqueueResult(false);
        fakeReconnectService.NextFallbackResult = true;
        using var logScope = TestLoggerScope.CreateInMemory("routine-output-fallback.log");
        using var harness = CreateHarness(fakeReconnectService, logScope.Logger);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-output-fallback",
            Name = "Routine Output Fallback",
            OutputDeviceId = "missing-output-device",
            OutputDeviceName = "Bluetooth Headset",
        };

        using var trace = OperationTrace.Start("routine-request", logScope.Logger, "routine-request-trace");
        RoutineExecutionResult result = await viewModel.ExecuteRoutineAsync(routine, showOverlay: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Output.FailureDetail));
        Assert.Equal(1, fakeReconnectService.Calls);
        Assert.Equal(1, fakeReconnectService.FallbackCalls);
        Assert.Equal(["output"], fakeReconnectService.Kinds);

        string logText = logScope.DisposeAndReadLogText();
        AssertRoutineOutputSwitchLogOrder(logText);
        Assert.All(logText.Split(Environment.NewLine).Where(line => line.Contains("routine-target-reconnect-", StringComparison.Ordinal)),
            line => Assert.Contains("traceId=routine-request-trace", line));
    }

    [Fact]
    public async Task ExecuteRoutineAsync_Input_AttemptsBluetoothReconnect_WhenTargetMissingAndReconnectFails()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = false };
        using var logScope = TestLoggerScope.CreateInMemory("routine-input-switch.log");
        using var harness = CreateHarness(fakeReconnectService, logScope.Logger);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-input",
            Name = "Routine Input",
            InputDeviceId = "missing-input-device",
            InputDeviceName = "Bluetooth Microphone",
        };

        RoutineExecutionResult result = await viewModel.ExecuteRoutineAsync(routine, showOverlay: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Input.FailureDetail));
        Assert.Equal(1, fakeReconnectService.Calls);

        string logText = logScope.DisposeAndReadLogText();
        AssertLogOrder(
            logText,
            "routine-target-reconnect-started",
            "routine-target-reconnect-completed",
            "routine-input-switch-started",
            "routine-input-switch-completed");
        Assert.Contains($"routineId={LogPrivacy.Id("routine-input")}", logText, StringComparison.Ordinal);
        Assert.Contains($"routineName={LogPrivacy.Label("Routine Input")}", logText, StringComparison.Ordinal);
        Assert.Contains("opId=routine-input-reconnect:", logText, StringComparison.Ordinal);
        Assert.Contains("opId=routine-input:", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("opId=routine-input-reconnect:routine-input", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("opId=routine-input:routine-input", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Routine Input", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Bluetooth Microphone", logText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("application-launch")]
    public async Task ExecuteRoutineAsync_AttemptsInputReconnect_AfterOutputFailure(string source)
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = false };
        var overlayPresenter = new RecordingOverlayPresenter();
        using var logScope = TestLoggerScope.CreateInMemory("routine-execution.log");
        using var harness = CreateHarness(fakeReconnectService, logScope.Logger, overlayPresenter);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-dual",
            Name = "Desk",
            OutputDeviceId = "missing-output-device",
            OutputDeviceName = "Bluetooth Headset",
            InputDeviceId = "missing-input-device",
            InputDeviceName = "Bluetooth Microphone",
        };

        RoutineExecutionResult result = await viewModel.ExecuteRoutineAsync(routine, showOverlay: true, executionSource: source, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Output.FailureDetail));
        Assert.False(string.IsNullOrWhiteSpace(result.Input.FailureDetail));
        Assert.Equal(2, fakeReconnectService.Calls);
        Assert.Equal(["output", "input"], fakeReconnectService.Kinds);

        Assert.True(result.IsExpectedAutomaticSkip);
        if (source == "manual")
        {
            var (kind, header, deviceName) = Assert.Single(overlayPresenter.Messages);
            Assert.Equal(OverlayDeviceKind.Error, kind);
            Assert.Equal("Routine output/input failed", header);
            Assert.Equal("Desk", deviceName);
        }
        else Assert.Empty(overlayPresenter.Messages);

        string logText = logScope.DisposeAndReadLogText();
        AssertRoutineExecutionOutputThenInputLogOrder(logText);
        Assert.Contains($"routineId={LogPrivacy.Id("routine-dual")}", logText, StringComparison.Ordinal);
        Assert.Contains($"routineName={LogPrivacy.Label("Desk")}", logText, StringComparison.Ordinal);
        Assert.Contains($"source={source}", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Bluetooth Headset", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Bluetooth Microphone", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteRoutineAsync_Output_WhenCanceledDuringPostReconnectDelay_PropagatesCancellation()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = false };
        using var harness = CreateHarness(fakeReconnectService, Logger.Instance);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-output-cancel",
            Name = "Routine Output Cancel",
            OutputDeviceId = "missing-output-device",
            OutputDeviceName = "Bluetooth Headset",
        };

        using var cancellationTokenSource = new CancellationTokenSource();
        Func<int, CancellationToken, Task> originalDelay = AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests;
        AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests = (_, cancellationToken) =>
        {
            cancellationTokenSource.Cancel();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };

        try
        {
            Exception? exception = await Record.ExceptionAsync(() =>
                viewModel.ExecuteRoutineAsync(routine, showOverlay: false, cancellationToken: cancellationTokenSource.Token));
            Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
        }
        finally
        {
            AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests = originalDelay;
        }

        Assert.Equal(1, fakeReconnectService.Calls);
    }

    [Fact]
    public async Task ExecuteDeviceChangeTriggeredRoutinesAsync_WhenCanceledDuringReconnectDelay_PropagatesCancellation()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = false };
        using var harness = CreateHarness(fakeReconnectService, Logger.Instance);
        AppViewModel viewModel = harness.ViewModel;
        AudioRoutine routine = new()
        {
            Id = "routine-device-change-cancel",
            Name = "Routine Device Change Cancel",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.DeviceChange,
            OutputDeviceId = "missing-output-device",
            OutputDeviceName = "Bluetooth Headset",
        };

        Settings cachedSettings = new()
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                BluetoothReconnectEnabled = true
            },
            Routines = new RoutinesSettings
            {
                Items = [routine.Clone()]
            }
        };
        TestPrivateAccess.SetField(viewModel, "_cachedSettings", cachedSettings);

        using var cancellationTokenSource = new CancellationTokenSource();
        Func<int, CancellationToken, Task> originalDelay = AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests;
        AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests = (_, cancellationToken) =>
        {
            cancellationTokenSource.Cancel();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        };

        try
        {
            Exception? exception = await Record.ExceptionAsync(() =>
                viewModel.ExecuteDeviceChangeTriggeredRoutinesAsync(cancellationTokenSource.Token));
            Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
        }
        finally
        {
            AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests = originalDelay;
        }

        Assert.Equal(1, fakeReconnectService.Calls);
    }

    [Fact]
    public void ResetTestHooks_RestoresRoutineReconnectDelayAndClipboardHooks()
    {
        AppViewModel.ResetTestHooks();
        Func<string, bool> defaultClipboard = AppViewModel.RoutineClipboardTextWriter;

        try
        {
            AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests = static (_, _) => Task.CompletedTask;
            AppViewModel.RoutineClipboardTextWriter = static _ => false;

            AppViewModel.ResetTestHooks();

            Assert.Equal((Func<int, CancellationToken, Task>)Task.Delay, AppViewModel.RoutineReconnectPostAttemptDelayAsyncForTests);
            Assert.Equal(defaultClipboard, AppViewModel.RoutineClipboardTextWriter);
        }
        finally
        {
            AppViewModel.ResetTestHooks();
        }
    }

    public void Dispose()
    {
        _audio.Dispose();
    }

    private AppViewModelHarnessBuilder.RoutineReconnectHarness CreateHarness(
        FakeBluetoothReconnectService fakeReconnectService,
        Logger logger,
        RecordingOverlayPresenter? overlayPresenter = null)
    {
        return AppViewModelHarnessBuilder.CreateRoutineReconnectHarness(_audio, fakeReconnectService, logger, overlayPresenter);
    }

    private static void AssertLogOrder(string logText, params string[] markers)
    {
        int searchStart = 0;
        foreach (string marker in markers)
        {
            int markerIndex = logText.IndexOf(marker, searchStart, StringComparison.Ordinal);
            Assert.True(markerIndex >= 0, $"Expected log marker '{marker}' was not found.\nLog text:\n{logText}");
            searchStart = markerIndex + marker.Length;
        }
    }

    private static void AssertRoutineOutputSwitchLogOrder(string logText)
    {
        if (logText.Contains("routine-output-switch-failed", StringComparison.Ordinal))
        {
            AssertLogOrder(
                logText,
                "routine-target-reconnect-started",
                "routine-target-reconnect-completed",
                "routine-output-switch-failed");
            return;
        }

        AssertLogOrder(
            logText,
            "routine-target-reconnect-started",
            "routine-target-reconnect-completed",
            "routine-output-switch-started",
            "routine-output-switch-completed");
    }

    private static void AssertRoutineExecutionOutputThenInputLogOrder(string logText)
    {
        if (logText.Contains("routine-output-switch-failed", StringComparison.Ordinal))
        {
            AssertLogOrder(
                logText,
                "routine-execution-started",
                "routine-target-reconnect-started",
                "routine-target-reconnect-completed",
                "routine-output-switch-failed",
                "routine-input-switch-started",
                "routine-input-switch-completed",
                "routine-execution-failed");
            return;
        }

        AssertLogOrder(
            logText,
            "routine-execution-started",
            "routine-target-reconnect-started",
            "routine-target-reconnect-completed",
            "routine-output-switch-started",
            "routine-output-switch-completed",
            "routine-input-switch-started",
            "routine-input-switch-completed",
            "routine-execution-failed");
    }

}
