using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineReadinessServiceTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PartialInventory_DoesNotConfirmAbsenceOrUniqueStableIdentity(bool requiredAvailable, bool requireDefault)
    {
        var known = new CycleDevice { Id = "new", Name = "Known endpoint", StableId = "stable" };
        var reads = new RoutineReadOperations(_ => new AudioDeviceInventory([known], false)) { GetDefaultDevice = _ => known };
        var condition = new RoutineConditions
        {
            Device = new() { Id = "old", StableId = "stable" },
            DeviceAvailable = requiredAvailable,
            DeviceMustBeDefault = requireDefault,
        };

        var result = RoutineConditionEvaluator.Evaluate(condition, reads, TestContext.Current.CancellationToken);

        Assert.Equal("routine-condition-unavailable", result?.Code);
    }

    [Fact]
    public async Task PartialInventory_IsRetainedAcrossBatchChecksWhileExactAndHealthyTargetsRemainUsable()
    {
        int reads = 0;
        var operations = new RoutineReadOperations(playback =>
        {
            reads++;
            return playback ? new AudioDeviceInventory([new() { Id = "known" }], false) : [new() { Id = "mic" }];
        });
        AudioRoutine[] routines = [new() { Id = "known", OutputDeviceId = "known", Conditions = new() { Device = new() { Id = "known" } } },
            new() { Id = "unknown", OutputDeviceId = "missing", Conditions = new() { Device = new() { Id = "missing" }, DeviceAvailable = false } },
            new() { Id = "healthy", InputDeviceId = "mic" }];

        var results = await new RoutineReadinessService(operations, new FakeRoutineProcessSnapshotProvider())
            .CheckAllAsync(routines, TestContext.Current.CancellationToken);

        Assert.True(results[0].Result.Ready);
        Assert.Equal(2, results[1].Result.Checks.Count(check => check.Status == "unknown"));
        Assert.True(results[2].Result.Ready);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData("Office", "Office", true, null)]
    [InlineData("Office", "office", true, "routine-condition-network-disconnected")]
    [InlineData("Office", "office", false, null)]
    [InlineData(" Office ", "Office", true, "routine-condition-network-disconnected")]
    public void NetworkRequirements_UseExactNames(string configured, string connected, bool requiredConnected, string? expectedCode)
    {
        var reads = new RoutineReadOperations(_ => []) { GetConnectedNetworks = () => [connected] };
        var result = RoutineConditionEvaluator.Evaluate(new() { ConnectedNetwork = configured, NetworkMustBeConnected = requiredConnected },
            reads, TestContext.Current.CancellationToken);
        Assert.Equal(expectedCode, result?.Code);
    }

    [Fact]
    public async Task FailedDeviceReadIsSharedWithinACheckAndRetriedOnTheNextCheck()
    {
        int reads = 0;
        bool fail = true;
        var service = new RoutineReadinessService(new(_ =>
        {
            reads++;
            if (fail) throw new IOException("Device inventory unavailable");
            return [new() { Id = "out" }, new() { Id = "required" }];
        }), new FakeRoutineProcessSnapshotProvider());
        var routine = new AudioRoutine { OutputDeviceId = "out", Conditions = new() { Device = new() { Id = "required" } } };
        RoutineReadinessResult unavailable = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.True(unavailable.Unavailable);
        Assert.Equal(2, unavailable.Checks.Count(check => check.Status == "unknown"));
        Assert.Equal(1, reads);
        fail = false;
        Assert.True((await service.CheckAsync(routine, TestContext.Current.CancellationToken)).Ready);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task AllChecksShareInventoryAndTimeWithoutChangingRoutines()
    {
        int devices = 0;
        int clocks = 0;
        AudioRoutine[] routines = [new() { Id = "one", Name = "Private one", OutputDeviceId = "out" }, new() { Id = "two", Name = "Private two", OutputDeviceId = "out" }];
        var reads = new RoutineReadOperations(_ => ++devices == 1 ? [new() { Id = "out" }] : [])
        {
            UtcNow = () => { clocks++; return new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero); },
        };
        var result = await CliRoutineCheckCoordinator.CheckAsync(routines, "--all",
            () => new(reads, new FakeRoutineProcessSnapshotProvider()), true, true, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, devices);
        Assert.Equal(1, clocks);
        Assert.DoesNotContain("Private", result.Output!, StringComparison.Ordinal);
        var data = System.Text.Json.Nodes.JsonNode.Parse(result.Output!)!["data"]!;
        Assert.Equal(2, data["count"]!.GetValue<int>());
        Assert.All(routines, routine => Assert.Null(routine.LastRunUtc));
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 3)]
    public async Task AllChecksKeepHealthyResultsWhenAnotherRoutineIsBlockedOrUnavailable(bool unavailable, int exitCode)
    {
        var reads = new RoutineReadOperations(playback => playback && unavailable ? throw new IOException() : [new() { Id = playback ? "out" : "in" }]);
        AudioRoutine[] routines = [new() { Id = "first", Enabled = unavailable, OutputDeviceId = "out" }, new() { Id = "second", InputDeviceId = "in" }];
        var result = await CliRoutineCheckCoordinator.CheckAsync(routines, "--all", () => new(reads, new FakeRoutineProcessSnapshotProvider()),
            true, false, TestContext.Current.CancellationToken);
        Assert.Equal(exitCode, result.ExitCode);
        var results = System.Text.Json.Nodes.JsonNode.Parse(result.Output!)!["data"]!["results"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.False(results[0]!["ready"]!.GetValue<bool>());
        Assert.True(results[1]!["ready"]!.GetValue<bool>());
    }

    [Fact]
    public async Task EmptyBatchDoesNotCreateNativeServicesAndCancellationIsHonored()
    {
        var result = await CliRoutineCheckCoordinator.CheckAsync([], "--all", () => throw new InvalidOperationException(), true, false, TestContext.Current.CancellationToken);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("\"count\": 0", result.Output!, StringComparison.Ordinal);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CliRoutineCheckCoordinator.CheckAsync([], "--all",
            () => throw new InvalidOperationException(), true, false, new CancellationToken(true)));
    }

    [Fact]
    public async Task CheckReportsAllUnmetRequirementsAndCachesDeviceDiscoveryWithoutEditingTheRoutine()
    {
        int reads = 0;
        var operations = new RoutineReadOperations(_ => { reads++; return []; })
        {
            UtcNow = () => new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero),
            IsApplicationRunning = _ => false,
            GetConnectedNetworks = () => [],
        };
        var routine = new AudioRoutine
        {
            Id = "routine-one",
            Name = "Private routine",
            OutputDeviceId = "missing",
            OutputDeviceName = "Private speakers",
            Conditions = new()
            {
                TimeWindow = new() { Start = new(22, 0), End = new(2, 0), TimeZoneId = "UTC" },
                Device = new() { Id = "required", Name = "Private device" },
                ApplicationPath = @"C:\Apps\ExamplePlayer.exe",
                ConnectedNetwork = "Private network",
            },
        };
        var result = await new RoutineReadinessService(operations, new FakeRoutineProcessSnapshotProvider()).CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.False(result.Ready);
        Assert.False(result.Unavailable);
        Assert.Equal(1, reads);
        Assert.Equal(5, result.Checks.Count(check => check.Status == "blocked"));
        Assert.Equal("missing", routine.OutputDeviceId);
        Assert.Null(routine.LastRunUtc);
        string output = CliOutputFormatter.FormatRoutineCheck(routine, result, true, true);
        foreach (string secret in new[] { "Private", "ExamplePlayer", "routine-one", @"C:\Apps" }) Assert.DoesNotContain(secret, output, StringComparison.Ordinal);
        Assert.Contains("routine-condition-network-disconnected", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("exact", true, "routine-target-available")]
    [InlineData("stable", true, "routine-target-available")]
    [InlineData("name", true, "routine-target-available")]
    [InlineData("ambiguous-stable", false, "routine-target-ambiguous")]
    [InlineData("ambiguous-name", false, "routine-target-ambiguous")]
    [InlineData("absent", false, "routine-target-unavailable")]
    public async Task TargetChecksUseTheExecutionResolver(string state, bool ready, string code)
    {
        CycleDevice[] devices = state switch
        {
            "exact" => [new() { Id = "saved", Name = "Renamed" }],
            "stable" => [new() { Id = "new", Name = "Renamed", StableId = "opaque " }],
            "name" => [new() { Id = "new", Name = "Speakers" }],
            "ambiguous-stable" => [new() { Id = "one", StableId = "opaque " }, new() { Id = "two", StableId = "opaque " }],
            "ambiguous-name" => [new() { Id = "one", Name = "Speakers" }, new() { Id = "two", Name = "Speakers" }],
            _ => [],
        };
        var routine = new AudioRoutine { OutputDeviceId = "saved", OutputDeviceName = "Speakers", OutputDeviceStableId = "opaque " };
        var result = await new RoutineReadinessService(new(_ => devices), new FakeRoutineProcessSnapshotProvider()).CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.Equal(ready, result.Ready);
        Assert.Equal(code, Assert.Single(result.Checks, check => check.Area == "output").Code);
        Assert.Equal("saved", routine.OutputDeviceId);
    }

    [Fact]
    public async Task UnavailableReadDoesNotHideTheOtherChecksOrExposeExceptionContent()
    {
        var operations = new RoutineReadOperations(_ => [new() { Id = "out" }])
        {
            GetConnectedNetworks = () => throw new InvalidOperationException("Private network and user path"),
        };
        var routine = new AudioRoutine { OutputDeviceId = "out", Conditions = new() { ConnectedNetwork = "Network" } };
        var result = await new RoutineReadinessService(operations, new FakeRoutineProcessSnapshotProvider()).CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.False(result.Ready);
        Assert.True(result.Unavailable);
        Assert.Equal("ready", Assert.Single(result.Checks, check => check.Area == "output").Status);
        Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineCheck(routine, result, true, false), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RoutingDistinguishesAMissingApplicationFromUnverifiedAudioAvailability()
    {
        var processes = new FakeRoutineProcessSnapshotProvider();
        var service = new RoutineReadinessService(new(_ => [new() { Id = "out" }]), processes);
        var routine = new AudioRoutine { OutputDeviceId = "out", RouteToApplication = true, TargetAppPath = @"C:\Apps\ExamplePlayer.exe" };
        var missing = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.False(missing.Ready);
        Assert.Equal("waiting-for-app", missing.RoutingState);
        processes.CaptureAllSnapshots.Add(new(42, routine.TargetAppPath));
        var present = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.True(present.Ready);
        Assert.Equal("app-running-audio-not-checked", present.RoutingState);
        Assert.Equal(0, processes.TryCaptureCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VolumeAndMuteOnlyActionsCheckTheDefaultEndpoint(bool present)
    {
        var reads = new RoutineReadOperations(_ => throw new InvalidOperationException("Unused discovery"))
        {
            GetDefaultDevice = _ => present ? new() { Id = "default", Name = "Microphone" } : null,
        };
        var result = await new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider()).CheckAsync(
            new() { InputVolumePercent = 40, InputMuteAction = RoutineMuteAction.Mute }, TestContext.Current.CancellationToken);
        Assert.Equal(present, result.Ready);
        Assert.Equal(present ? "routine-default-device-available" : "routine-default-device-missing", Assert.Single(result.Checks, check => check.Area == "input").Code);
    }

    [Fact]
    public async Task KnownMuteOwnershipBlockIsReportedWithoutChangingTheEndpoint()
    {
        var reads = new RoutineReadOperations(_ => [])
        {
            GetDefaultDevice = _ => new() { Id = "mic" },
            GetMuteBlockReason = (playback, _) => playback ? null : "Microphone mute is controlled by push-to-talk or a held microphone shortcut.",
        };
        var result = await new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider()).CheckAsync(
            new() { InputMuteAction = RoutineMuteAction.Unmute }, TestContext.Current.CancellationToken);
        Assert.False(result.Ready);
        Assert.Contains(result.Checks, check => check.Code == "routine-mute-blocked");
    }

    [Fact]
    public async Task CancellationStopsInspectionBeforeTheNextNativeRead()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int defaultReads = 0;
        var operations = new RoutineReadOperations(_ => { cancellation.Cancel(); return []; })
        {
            GetDefaultDevice = _ => { defaultReads++; return null; },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RoutineReadinessService(operations, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(new() { OutputDeviceId = "out", InputVolumePercent = 20 }, cancellation.Token));
        Assert.Equal(0, defaultReads);
    }

    [Fact]
    public async Task UnknownOrAmbiguousSelectorDoesNotConstructNativeServices()
    {
        int constructions = 0;
        RoutineReadinessService Create() { constructions++; throw new InvalidOperationException(); }
        foreach (var (routines, selector) in new[]
        {
            ((IReadOnlyList<AudioRoutine>)[], "missing"),
            ((IReadOnlyList<AudioRoutine>)[new() { Id = "one", Name = "Duplicate" }, new() { Id = "two", Name = "Duplicate" }], "Duplicate"),
        })
        {
            var result = await CliRoutineCheckCoordinator.CheckAsync(routines, selector, Create, true, true, TestContext.Current.CancellationToken);
            Assert.Equal(5, result.ExitCode);
        }
        Assert.Equal(0, constructions);
    }

    [Fact]
    public async Task Readiness_ChecksExplicitListenOutput_PerAppInputMonitoring_StableIdOnlyComms_AndInvalidTargetApp()
    {
        var reads = new RoutineReadOperations(playback => playback
            ? [new() { Id = "out-1", StableId = "stable-out", Name = "Headphones" }]
            : [new() { Id = "in-1", StableId = "stable-in", Name = "Mic" }])
        {
            GetDefaultDevice = _ => null,
            GetListenMonitorOutput = () => new CycleDevice { Id = "missing-monitor", Name = "Monitor Speakers" },
        };

        // Explicit listen monitor output is offline -> blocked even when OutputDeviceId is set.
        var listenRoutine = new AudioRoutine
        {
            OutputDeviceId = "out-1",
            OutputDeviceName = "Headphones",
            InputDeviceId = "in-1",
            InputDeviceName = "Mic",
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
        };
        var listenResult = await new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(listenRoutine, TestContext.Current.CancellationToken);
        Assert.False(listenResult.Ready);
        Assert.Contains(listenResult.Checks, check => check.Area == "input-monitoring-output" && check.Status == "blocked");

        // RouteToApplication + OutputDeviceId + InputMonitoringAction.Enable (no explicit monitor) checks default output.
        var perAppReads = reads with { GetListenMonitorOutput = () => null };
        var perAppRoutine = new AudioRoutine
        {
            RouteToApplication = true,
            TargetAppPath = "invalid-app",
            OutputDeviceId = "out-1",
            OutputDeviceName = "Headphones",
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
        };
        var perAppResult = await new RoutineReadinessService(perAppReads, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(perAppRoutine, TestContext.Current.CancellationToken);
        Assert.False(perAppResult.Ready);
        Assert.Equal("blocked", perAppResult.RoutingState);
        Assert.Contains(perAppResult.Checks, check => check.Area == "input-monitoring-default-output" && check.Status == "blocked");
        Assert.Contains(perAppResult.Checks, check => check.Area == "application-routing" && check.Code == "routine-target-app-invalid");

        // StableId-only communications target resolves cleanly against active inventory.
        var commsRoutine = new AudioRoutine
        {
            CommunicationsOutput = new() { Id = string.Empty, Name = "Headphones", StableId = "stable-out", Playback = true },
        };
        var commsResult = await new RoutineReadinessService(perAppReads, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(commsRoutine, TestContext.Current.CancellationToken);
        Assert.True(commsResult.Ready);
        Assert.Contains(commsResult.Checks, check => check.Area == "communications-output" && check.Status == "ready");
    }

    [Fact]
    public void SnapshotScope_ReusesSupersetAndProtectsCache_AndIncompleteConditionDiscoveryIsReportedAccurately()
    {
        var provider = new FakeRoutineProcessSnapshotProvider();
        provider.CaptureAllSnapshots.Add(new RoutineProcessSnapshot(10, @"C:\Apps\Demo.exe", ParentProcessId: 1, AppUserModelId: "Pkg!App"));
        var scope = new RoutineProcessSnapshotScope(provider, RoutineProcessSnapshotCaptureOptions.None);

        List<RoutineProcessSnapshot> full = scope.CaptureAll(RoutineProcessSnapshotCaptureOptions.Full);
        full.Clear();
        var readOnly = scope.ReadAll(RoutineProcessSnapshotCaptureOptions.Full);
        Assert.Same(readOnly, scope.ReadAll(RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId));
        Assert.Throws<NotSupportedException>(() => ((IList<RoutineProcessSnapshot>)readOnly).Clear());
        List<RoutineProcessSnapshot> subset = scope.CaptureAll(RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId);

        Assert.Equal(1, provider.CaptureAllCallCount);
        Assert.Single(subset);

        var incompleteReads = new RoutineReadOperations(_ => new AudioDeviceInventory([], false));
        var condition = new RoutineConditions { Device = new() { Id = "out-1", Name = "Speakers", Playback = true }, DeviceAvailable = true };
        var evaluation = RoutineConditionEvaluator.Evaluate(condition, incompleteReads, TestContext.Current.CancellationToken);
        Assert.NotNull(evaluation);
        Assert.Equal("routine-condition-unavailable", evaluation.Value.Code);
        Assert.Contains("checked reliably", evaluation.Value.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RouteToApplication_WithoutOutputInputOrAppAudioTarget_IsBlocked()
    {
        var routine = new AudioRoutine
        {
            Id = "app-only-missing-target",
            Name = "App-Only Missing Target",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            TargetAppPath = @"C:\Apps\Demo.exe",
            RouteToApplication = true,
        };

        var reads = new RoutineReadOperations(_ => []);
        RoutineReadinessResult result = await new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider())
            .CheckAsync(routine, TestContext.Current.CancellationToken);

        Assert.False(result.Ready);
        Assert.Contains(result.Checks, check => check.Status == "blocked" && check.Code == "routine-app-audio-only-missing-target");
    }
}
