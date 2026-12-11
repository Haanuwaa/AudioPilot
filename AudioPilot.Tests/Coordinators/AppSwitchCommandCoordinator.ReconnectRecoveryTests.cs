using System.Reflection;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Coordinators;

public sealed partial class AppSwitchCommandCoordinatorTests
{
    [Theory]
    [InlineData("already-ready")]
    [InlineData("notification")]
    [InlineData("missed-notification")]
    [InlineData("unrelated-endpoint")]
    public async Task RecheckReconnectAttempt_UsesImmediateReadNotificationsAndBoundedFallback(string scenario)
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var clock = new ManualTimeProvider();
        using MMDevice speakers = CreateStubMmDevice("speakers");
        using MMDevice headset = CreateStubMmDevice("headset");
        using MMDevice unrelated = CreateStubMmDevice("unrelated", "Different Endpoint");
        var coordinator = new AppSwitchReconnectRecoveryCoordinator(audio, Logger.Instance, clock);
        CycleDevice[] configured = [new() { Id = "speakers", Name = "Speakers" }, new() { Id = "headset", Name = "Headset" }];
        int ready = scenario == "already-ready" ? 1 : 0;
        int reads = 0;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<List<MMDevice>> recheck = coordinator.RecheckDevicesAfterReconnectAttemptAsync(
            "test", "output", configured, [], (ref devices) =>
            {
                reads++;
                devices.Clear();
                devices.Add(speakers);
                devices.Add(Volatile.Read(ref ready) != 0 ? headset : unrelated);
            }, () => token);

        Assert.Equal(1, reads);
        if (scenario == "already-ready") Assert.True(recheck.IsCompletedSuccessfully);
        else
        {
            await clock.WaitForTimerAsync();
            Assert.False(recheck.IsCompleted);
            if (scenario != "unrelated-endpoint") Volatile.Write(ref ready, 1);
            if (scenario == "notification") audio.RaiseDeviceStateChangedForTests();
            else
            {
                int quick = RuntimeTuningConfig.BluetoothReconnectPostAttemptQuickRecheckDelayMs;
                clock.Advance(TimeSpan.FromMilliseconds(quick));
                if (scenario == "unrelated-endpoint")
                {
                    await clock.WaitForTimerAsync();
                    Assert.False(recheck.IsCompleted);
                    clock.Advance(TimeSpan.FromMilliseconds(RuntimeTuningConfig.BluetoothReconnectPostAttemptRecheckDelayMs - quick));
                }
            }
        }

        List<MMDevice> result = await recheck.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(scenario == "unrelated-endpoint" ? [speakers, unrelated] : new[] { speakers, headset }, result);
        Assert.Equal(scenario switch { "already-ready" => 1, "unrelated-endpoint" => 3, _ => 2 }, reads);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public async Task RecheckReconnect_ExactTargetIsReadyOnFirstRead_AndCanReconnectAgainAfterDisconnect()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using MMDevice device = CreateStubMmDevice("ready-id");
        List<MMDevice> active = [];
        var recovery = new AppSwitchReconnectRecoveryCoordinator(audio, Logger.Instance);
        var service = new FakeBluetoothReconnectService { NextFallbackResult = true };
        using var clock = new ManualTimeProvider();
        var reconnect = new BluetoothReconnectCoordinator(service, Logger.Instance, clock);
        CycleDevice[] configured = [new() { Id = "ready-id", Name = "Ready Headset" }];
        var options = new BluetoothReconnectOptions(true, 1, 5000, 5000, false);
        CancellationToken token = TestContext.Current.CancellationToken;
        int reads = 0;

        BluetoothReconnectAttemptResult first = await reconnect.TryReconnectDetailedAsync(
            configured, [], BluetoothReconnectDeviceKind.Output, options, "first", cancellationToken: token);
        BluetoothReconnectAttemptResult shared = await reconnect.TryReconnectDetailedAsync(
            configured, [], BluetoothReconnectDeviceKind.Output, options, "shared", cancellationToken: token);
        Assert.True(first.RequestAccepted);
        Assert.True(shared.RequestAccepted);
        Assert.Equal(0, shared.Attempts);
        Assert.Equal(1, service.FallbackCalls);

        var recheck = recovery.RecheckDevicesAfterReconnectSuccessAsync(
            "test", "output", configured, "ready-id", "Ready Headset",
            active, (ref devices) =>
            {
                reads++;
                devices.Add(device);
            },
            (_, _) => throw new InvalidOperationException("The exact active endpoint already proves readiness."),
            () => token, () => false, shared);

        Assert.True(recheck.IsCompletedSuccessfully);
        Assert.Same(device, Assert.Single(await recheck));
        Assert.Equal(1, reads);

        BluetoothReconnectAttemptResult disconnectedAgain = await reconnect.TryReconnectDetailedAsync(
            configured, [], BluetoothReconnectDeviceKind.Output, options, "disconnected-again", cancellationToken: token);
        Assert.True(disconnectedAgain.RequestAccepted);
        Assert.Equal(1, disconnectedAgain.Attempts);
        Assert.Equal(2, service.FallbackCalls);

        first.MarkEndpointReady();
        BluetoothReconnectAttemptResult sharedAgain = await reconnect.TryReconnectDetailedAsync(
            configured, [], BluetoothReconnectDeviceKind.Output, options, "shared-again", cancellationToken: token);
        Assert.True(sharedAgain.RequestAccepted);
        Assert.Equal(0, sharedAgain.Attempts);
        Assert.Equal(2, service.FallbackCalls);
    }


    [Fact]
    public void TryResolveDeferredPendingTarget_ReturnsFalse_WhenPendingMissing()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "id-a", Name = "A" },
            new CycleDevice { Id = "id-b", Name = "B" },
        ];

        bool resolved = AppSwitchCycleStateResolver.TryResolveDeferredPendingTarget(
            pendingDeviceId: "id-z",
            pendingDeviceName: "Z",
            connectedCycle,
            out CycleDevice targetDevice);

        Assert.False(resolved);
        Assert.Equal(string.Empty, targetDevice.Id);
    }


    [Fact]
    public void TryResolveDeferredPendingTarget_ReturnsExactIdMatch_WhenPresent()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "id-a", Name = "A" },
            new CycleDevice { Id = "id-b", Name = "B" },
        ];

        bool resolved = AppSwitchCycleStateResolver.TryResolveDeferredPendingTarget(
            pendingDeviceId: "id-b",
            pendingDeviceName: "B",
            connectedCycle,
            out CycleDevice targetDevice);

        Assert.True(resolved);
        Assert.Equal("id-b", targetDevice.Id);
        Assert.Equal("B", targetDevice.Name);
    }


    [Fact]
    public void TryResolveDeferredPendingTarget_RemapsByName_WhenUniqueMatchExists()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "id-a", Name = "Laptop Speakers" },
            new CycleDevice { Id = "id-new", Name = "WH-1000XM4 Stereo" },
        ];

        bool resolved = AppSwitchCycleStateResolver.TryResolveDeferredPendingTarget(
            pendingDeviceId: "id-old",
            pendingDeviceName: "WH-1000XM4 Hands-Free AG Audio",
            connectedCycle,
            out CycleDevice targetDevice);

        Assert.True(resolved);
        Assert.Equal("id-new", targetDevice.Id);
        Assert.Equal("WH-1000XM4 Stereo", targetDevice.Name);
    }


    [Fact]
    public void TryResolveDeferredPendingTarget_ReturnsFalse_WhenNameMatchIsAmbiguous()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "id-a", Name = "Galaxy Buds2 Stereo" },
            new CycleDevice { Id = "id-b", Name = "Galaxy Buds2 Hands-Free AG Audio" },
        ];

        bool resolved = AppSwitchCycleStateResolver.TryResolveDeferredPendingTarget(
            pendingDeviceId: "id-old",
            pendingDeviceName: "Galaxy Buds2",
            connectedCycle,
            out CycleDevice targetDevice);

        Assert.False(resolved);
        Assert.Equal(string.Empty, targetDevice.Id);
    }


    [Fact]
    public void IsReconnectSuccessPendingTargetSatisfied_ReturnsTrue_WhenCurrentDefaultAlreadyMatchesPendingTarget()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
        ];

        bool satisfied = AppSwitchReconnectRecoveryCoordinator.IsReconnectSuccessPendingTargetSatisfied(
            connectedCycle,
            pendingIdSpecified: true,
            pendingDeviceId: "pending-id-old",
            pendingDeviceName: "WH-1000XM5 Stereo",
            confirmCurrentDefaultTarget: static (_, _) => (true, "WH-1000XM5 Stereo"),
            out bool defaultConfirmed);

        Assert.True(satisfied);
        Assert.True(defaultConfirmed);
    }


    [Fact]
    public void IsReconnectSuccessPendingTargetSatisfied_ReturnsFalse_WhenPendingTargetIsStillUnresolved()
    {
        List<CycleDevice> connectedCycle =
        [
            new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
        ];

        bool satisfied = AppSwitchReconnectRecoveryCoordinator.IsReconnectSuccessPendingTargetSatisfied(
            connectedCycle,
            pendingIdSpecified: true,
            pendingDeviceId: "pending-id-old",
            pendingDeviceName: "WH-1000XM5 Stereo",
            confirmCurrentDefaultTarget: static (_, _) => (false, string.Empty),
            out bool defaultConfirmed);

        Assert.False(satisfied);
        Assert.False(defaultConfirmed);
    }


    [Theory]
    [InlineData(2, 0, false, false, 0)]
    [InlineData(1, 1, true, true, 1)]
    [InlineData(1, 1, true, false, 2)]
    [InlineData(1, 1, false, false, 3)]
    [InlineData(1, 0, false, false, 3)]
    public void ResolveSingleConnectedCycleDecision_ReturnsExpectedAction(
        int connectedCount,
        int skippedCount,
        bool reconnectAttempted,
        bool reconnectSucceeded,
        int expected)
    {
        SingleConnectedCycleDecision actual = AppSwitchCycleStateResolver.ResolveSingleConnectedCycleDecision(
            connectedCount,
            skippedCount,
            reconnectAttempted,
            reconnectSucceeded);

        Assert.Equal((SingleConnectedCycleDecision)expected, actual);
    }


    [Fact]
    public void TryHandleSingleConnectedCycle_WhenReconnectSucceededAndDefaultIsConfirmed_ReportsConfirmedSuccess()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-reconnect-observed-confirmed.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        bool scheduledDeferred = false;
        bool confirmedSuccess = false;

        bool handled = InvokeTryHandleSingleConnectedCycle(
            coordinator,
            reconnectAttempted: true,
            reconnectSucceeded: true,
            tryConfirmCurrentDefaultTarget: static (_, _) => (true, "Resolved Speakers"),
            onReconnectPendingFailure: static _ => throw new InvalidOperationException("Reconnect-pending failure callback should not run during reconnect-confirmed coverage."),
            scheduleDeferredAutoSwitch: (_, _) => scheduledDeferred = true,
            onConfirmedSuccess: () => confirmedSuccess = true,
            out bool success);

        Assert.True(handled);
        Assert.True(success);
        Assert.True(confirmedSuccess);
        Assert.False(scheduledDeferred);
        Assert.Equal(1, presenter.ShowCount);
        var (kind, header, deviceName) = Assert.Single(presenter.Messages);
        Assert.Equal(OverlayDeviceKind.Output, kind);
        Assert.Equal("Switched output device", header);
        Assert.Equal("Resolved Speakers", deviceName);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("switch-success | opId=op-single-connected reason=reconnect-success-default-confirmed", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("reconnect-success-awaiting-observation", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void TryHandleSingleConnectedCycle_WhenReconnectSucceededButDefaultIsNotConfirmed_SchedulesDeferredObservation()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-reconnect-awaiting-observation.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        bool scheduledDeferred = false;
        bool confirmedSuccess = false;

        bool handled = InvokeTryHandleSingleConnectedCycle(
            coordinator,
            reconnectAttempted: true,
            reconnectSucceeded: true,
            tryConfirmCurrentDefaultTarget: static (_, _) => (false, string.Empty),
            onReconnectPendingFailure: static _ => throw new InvalidOperationException("Reconnect-pending failure callback should not run during awaiting-observation coverage."),
            scheduleDeferredAutoSwitch: (_, _) => scheduledDeferred = true,
            onConfirmedSuccess: () => confirmedSuccess = true,
            out bool success);

        Assert.True(handled);
        Assert.False(success);
        Assert.False(confirmedSuccess);
        Assert.True(scheduledDeferred);
        Assert.Equal(0, presenter.ShowCount);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("switch-skip | opId=op-single-connected reason=reconnect-success-awaiting-observation", logText, StringComparison.Ordinal);
        Assert.Contains("action=deferred-auto-switch", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("reconnect-success-default-confirmed", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void TryHandleSingleConnectedCycle_WhenNoAlternateConnected_ShowsFailureOverlay_AndLogsFailure()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-no-alternate-connected.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        bool scheduledDeferred = false;

        bool handled = InvokeTryHandleSingleConnectedCycle(
            coordinator,
            reconnectAttempted: false,
            reconnectSucceeded: false,
            tryConfirmCurrentDefaultTarget: static (_, _) => throw new InvalidOperationException("Default confirmation should not run during no-alternate-connected coverage."),
            onReconnectPendingFailure: static _ => throw new InvalidOperationException("Reconnect-pending failure callback should not run during no-alternate coverage."),
            scheduleDeferredAutoSwitch: (_, _) => scheduledDeferred = true,
            onConfirmedSuccess: static () => throw new InvalidOperationException("Confirmed-success callback should not run during no-alternate-connected coverage."),
            out bool success,
            connectedCycle:
            [
                new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
            ],
            skippedDevices: []);

        Assert.True(handled);
        Assert.False(success);
        Assert.False(scheduledDeferred);
        Assert.Equal(1, presenter.ShowCount);
        var (kind, header, deviceName) = Assert.Single(presenter.Messages);
        Assert.Equal(OverlayDeviceKind.Error, kind);
        Assert.Equal("Failed to switch output device", header);
        Assert.Equal("Connected Speakers", deviceName);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("switch-failed | opId=op-single-connected reason=no-alternate-connected", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("reconnect-pending", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("probe-disconnected-target-inactive", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void TryHandleSingleConnectedCycle_WhenReconnectIsStillPending_DoesNotScheduleDeferredSwitch()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-reconnect-pending.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        bool scheduledDeferred = false;
        string? reconnectPendingFailureDevice = null;

        bool handled = InvokeTryHandleSingleConnectedCycle(
            coordinator,
            reconnectAttempted: true,
            reconnectSucceeded: false,
            tryConfirmCurrentDefaultTarget: static (_, _) => throw new InvalidOperationException("Default confirmation should not run during reconnect-pending coverage."),
            onReconnectPendingFailure: deviceName => reconnectPendingFailureDevice = deviceName,
            scheduleDeferredAutoSwitch: (_, _) => scheduledDeferred = true,
            onConfirmedSuccess: static () => throw new InvalidOperationException("Confirmed-success callback should not run during reconnect-pending coverage."),
            out bool success,
            connectedCycle:
            [
                new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
            ],
            skippedDevices:
            [
                new CycleDevice { Id = "pending-id", Name = "Pending Headset" },
            ]);

        Assert.True(handled);
        Assert.False(success);
        Assert.False(scheduledDeferred);
        Assert.Equal("Pending Headset", reconnectPendingFailureDevice);
        Assert.Equal(0, presenter.ShowCount);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("switch-failed | opId=op-single-connected reason=reconnect-pending", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("no-alternate-connected", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void CreateOutputSwitchExecutionCallbacks_WhenReconnectPending_ShowsReconnectFailureOverlay()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-reconnect-pending-overlay.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        var method = typeof(AppSwitchCommandCoordinator).GetMethod(
            "CreateOutputSwitchExecutionCallbacks",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);

        var callbacks = (SwitchExecutionCallbacks)method!.Invoke(
            coordinator,
            [
                false,
                false,
                false,
                false,
                (Action<string>)(_ => { }),
                (Action)(() => { }),
                CancellationToken.None,
            ])!;

        callbacks.Feedback.OnReconnectPendingFailure("Pending Headset");

        Assert.Equal(1, presenter.ShowCount);
        var (kind, header, deviceName) = Assert.Single(presenter.Messages);
        Assert.Equal(OverlayDeviceKind.Error, kind);
        Assert.Equal("Failed to reconnect output device", header);
        Assert.Equal("Pending Headset", deviceName);
    }


    [Fact]
    public void TryHandleSingleConnectedCycle_WhenReconnectWasNotAttempted_ShowsSwitchFailureOverlay()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppSwitchCommandCoordinatorTests), "appswitch-no-reconnect-attempt.log");
        using var audio = new AudioDeviceService();
        var presenter = new RecordingOverlayPresenter();
        var overlay = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);
        var reconnectCoordinator = new BluetoothReconnectCoordinator(new NoopBluetoothReconnectService(), loggerScope.Logger);
        var coordinator = new AppSwitchCommandCoordinator(audio, overlay, loggerScope.Logger, reconnectCoordinator);

        bool handled = InvokeTryHandleSingleConnectedCycle(
            coordinator,
            reconnectAttempted: false,
            reconnectSucceeded: false,
            tryConfirmCurrentDefaultTarget: static (_, _) => throw new InvalidOperationException("Default confirmation should not run when reconnect was not attempted."),
            onReconnectPendingFailure: static _ => throw new InvalidOperationException("Reconnect-pending failure callback should not run when reconnect was not attempted."),
            scheduleDeferredAutoSwitch: static (_, _) => throw new InvalidOperationException("Deferred scheduling should not run when reconnect was not attempted."),
            onConfirmedSuccess: static () => throw new InvalidOperationException("Confirmed-success callback should not run when reconnect was not attempted."),
            out bool success,
            connectedCycle:
            [
                new CycleDevice { Id = "connected-id", Name = "USB Speakers" },
            ],
            skippedDevices:
            [
                new CycleDevice { Id = "pending-id", Name = "Line Out" },
            ]);

        Assert.True(handled);
        Assert.False(success);
        Assert.Equal(1, presenter.ShowCount);
        var (kind, header, deviceName) = Assert.Single(presenter.Messages);
        Assert.Equal(OverlayDeviceKind.Error, kind);
        Assert.Equal("Failed to switch output device", header);
        Assert.Equal("Line Out", deviceName);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("switch-failed | opId=op-single-connected reason=no-alternate-connected", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("reconnect-pending", logText, StringComparison.Ordinal);
    }


    [Fact]
    public void BuildCycleSnapshotState_WhenConfiguredDeviceRemapsByName_AddsRemappedDevice()
    {
        string remappedDeviceId = "remapped-output-id";
        string remappedDeviceName = "WH-1000XM4 Stereo";
        List<CycleDevice> configuredCycle =
        [
            new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
            new CycleDevice { Id = "stale-id", Name = remappedDeviceName },
        ];
        List<CycleDevice> activeDevices =
        [
            new CycleDevice { Id = "connected-id", Name = "Connected Speakers" },
            new CycleDevice { Id = remappedDeviceId, Name = remappedDeviceName },
        ];

        SwitchCycleSnapshotState state = AppSwitchCycleStateResolver.BuildCycleSnapshotState(configuredCycle, activeDevices);

        Assert.Empty(state.SkippedDevices);
        Assert.Equal(2, state.ConnectedCycle.Count);
        Assert.Equal(remappedDeviceId, state.ConnectedCycle[1].Id);
        Assert.Equal(remappedDeviceName, state.ConnectedCycle[1].Name);
    }


    [Theory]
    [InlineData("id-a", "id-a", true)]
    [InlineData("id-new", "id-old", false)]
    [InlineData("", "id-old", false)]
    public void DoesCurrentDefaultMatchPendingTarget_RequiresIdentity(string currentId, string pendingId, bool expected)
    {
        Assert.Equal(expected, AppSwitchReconnectRecoveryCoordinator.DoesCurrentDefaultMatchPendingTarget(currentId, pendingId));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void DoesCurrentDefaultMatchPendingTarget_AcceptsOnlyTheSamePhysicalContainer(bool sameContainer, bool expected)
    {
        Guid intended = Guid.NewGuid();
        Guid actual = sameContainer ? intended : Guid.NewGuid();
        Assert.Equal(expected, AppSwitchReconnectRecoveryCoordinator.DoesCurrentDefaultMatchPendingTarget(
            "new-id", "old-id", id => id == "old-id" ? intended : actual));
        Assert.False(AppSwitchReconnectRecoveryCoordinator.DoesCurrentDefaultMatchPendingTarget("new-id", "old-id", _ => Guid.Empty));
    }

    [Fact]
    public void ResolveReconnectConnectedOverlaySuppressMs_ReturnsAtLeastReconnectWindow()
    {
        int suppressMs = AppSwitchReconnectRecoveryCoordinator.ResolveReconnectConnectedOverlaySuppressMs(
            baseSuppressMs: 2200,
            stabilizeWindowMs: 12000,
            timeoutGraceMs: 2000,
            recheckIntervalMs: 500);

        Assert.Equal(14500, suppressMs);
    }


    [Fact]
    public void ResolveReconnectConnectedOverlaySuppressMs_PreservesLongerBaseSuppression()
    {
        int suppressMs = AppSwitchReconnectRecoveryCoordinator.ResolveReconnectConnectedOverlaySuppressMs(
            baseSuppressMs: 20000,
            stabilizeWindowMs: 12000,
            timeoutGraceMs: 2000,
            recheckIntervalMs: 500);

        Assert.Equal(20000, suppressMs);
    }


    [Theory]
    [InlineData(0, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckInitialIntervalMs)]
    [InlineData(1199, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckInitialIntervalMs)]
    [InlineData(1200, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckMidIntervalMs)]
    [InlineData(3999, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckMidIntervalMs)]
    [InlineData(4000, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckIntervalMs)]
    public void ResolveAdaptiveSuccessRecheckIntervalMs_ReturnsExpectedIntervals(int elapsedMs, int expectedDelayMs)
    {
        int actualDelayMs = AppSwitchReconnectRecoveryCoordinator.ResolveAdaptiveSuccessRecheckIntervalMs(elapsedMs);

        Assert.Equal(expectedDelayMs, actualDelayMs);
    }


    [Fact]
    public void ResolveSuccessObservedRecheckIntervalMs_ReturnsAdaptiveInterval_WhenPendingNotObserved()
    {
        int actualDelayMs = AppSwitchReconnectRecoveryCoordinator.ResolveSuccessObservedRecheckIntervalMs(
            elapsedMs: 5000,
            pendingObserved: false);

        Assert.Equal(AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessRecheckIntervalMs, actualDelayMs);
    }


    [Theory]
    [InlineData(0, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessObservedRecheckIntervalMs)]
    [InlineData(1500, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessObservedRecheckIntervalMs)]
    [InlineData(5000, AudioPilot.Constants.AppConstants.Timing.BluetoothReconnectSuccessObservedRecheckIntervalMs)]
    public void ResolveSuccessObservedRecheckIntervalMs_ClampsInterval_WhenPendingObserved(int elapsedMs, int expectedDelayMs)
    {
        int actualDelayMs = AppSwitchReconnectRecoveryCoordinator.ResolveSuccessObservedRecheckIntervalMs(
            elapsedMs,
            pendingObserved: true);

        Assert.Equal(expectedDelayMs, actualDelayMs);
    }


    [Fact]
    public void ResolveSuccessObservedRecheckIntervalMs_UsesRuntimeOverride_WhenPendingObserved()
    {
        int original = RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs;
        RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs = 75;

        try
        {
            int actualDelayMs = AppSwitchReconnectRecoveryCoordinator.ResolveSuccessObservedRecheckIntervalMs(
                elapsedMs: 5000,
                pendingObserved: true);

            Assert.Equal(75, actualDelayMs);
        }
        finally
        {
            RuntimeTuningConfig.BluetoothReconnectSuccessObservedRecheckIntervalMs = original;
        }
    }


    [Theory]
    [InlineData(1000, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void ShouldApplyReconnectSuccessTimeoutGrace_RequiresGraceToBeEnabled(int graceMs, bool expected)
    {
        bool applyGrace = AppSwitchReconnectRecoveryCoordinator.ShouldApplyReconnectSuccessTimeoutGrace(graceMs);

        Assert.Equal(expected, applyGrace);
    }

}
