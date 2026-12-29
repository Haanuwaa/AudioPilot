using System.Security.Authentication;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Obs;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class ObsObserverTests
{
    private static ObsSnapshot Event(ObsSnapshot before, string kind, string state)
    {
        var body = JsonSerializer.SerializeToElement(new
        {
            eventType = kind + "StateChanged",
            eventData = new { outputState = "OBS_WEBSOCKET_OUTPUT_" + state, outputActive = false },
        });
        return ObsProtocol.Transition(before, body);
    }

    [Fact]
    public void RejectsUnauthenticatedServerAndUnsupportedProtocol()
    {
        var server = JsonSerializer.SerializeToElement(new { rpcVersion = 1 });
        Assert.Throws<AuthenticationException>(() => ObsProtocol.Identify(server, "test"));
        var old = JsonSerializer.SerializeToElement(new { rpcVersion = 0 });
        Assert.Throws<NotSupportedException>(() => ObsProtocol.Identify(old, "test"));
    }

    [Fact]
    public void AuthenticationUsesUtf8ForNonAsciiPasswords()
    {
        Assert.Equal("Mjl4YksH/ipylWDeT/RpK16LNT72TpuaLuEZFXyW/N8=",
            ObsProtocol.Authenticate("test-\u00e9\U0001f31f", "salt", "challenge"));
    }

    [Fact]
    public void ServerRejectionIsDifferentFromAnInterruptedTransport()
    {
        Assert.IsType<AuthenticationException>(ObsProtocol.CloseError(4009));
        Assert.IsType<NotSupportedException>(ObsProtocol.CloseError(4010));
        Assert.IsType<ObsProtocol.SessionInvalidatedException>(ObsProtocol.CloseError(4011));
        Assert.IsType<NotSupportedException>(ObsProtocol.CloseError(4012));
        Assert.IsType<EndOfStreamException>(ObsProtocol.CloseError(1001));
        Assert.IsType<EndOfStreamException>(ObsProtocol.CloseError(null));
        Assert.False(new ObsSnapshot(ObsStatus.AuthenticationFailed).CanRetryOnWake);
        Assert.False(new ObsSnapshot(ObsStatus.Incompatible).CanRetryOnWake);
        Assert.True(new ObsSnapshot(ObsStatus.Unavailable).CanRetryOnWake);
        Assert.True(new ObsSnapshot(ObsStatus.Connected).CanRetryOnWake);
    }

    [Fact]
    public async Task RevokedSessionWaitsForItsOwnProcessAndCanBeCancelled()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var waiting = ObsProcess.WaitForExitAsync(Environment.ProcessId, stop.Token);
        Assert.False(waiting.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        // The process may already have gone away when we receive the close frame.
        await ObsProcess.WaitForExitAsync(int.MaxValue, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void KickDoesNotImplyThatALiveOutputStopped()
    {
        var kicked = new ObsSnapshot(ObsStatus.SessionInvalidated);
        var exited = kicked with { ProcessExitConfirmed = true };
        Assert.False(kicked.CanRetryOnWake);
        Assert.False(exited.CanRetryOnWake);
        foreach (var activity in Enum.GetValues<ObsActivity>())
        {
            Assert.Null(kicked.IsActive(activity));
            Assert.False(exited.IsActive(activity));
        }
        Assert.Null(exited.Meets(ObsRequirement.Idle));
        Assert.Equal("{\"Status\":\"SessionInvalidated\"}", JsonSerializer.Serialize(CliOutputFormatter.FormatObsStatus(exited, false)));
    }

    [Fact]
    public void OnlyConfirmedStartsAndStopsChangeTheLastClaim()
    {
        var idle = new ObsSnapshot(ObsStatus.Connected);
        Assert.Same(idle, Event(idle, "Record", "STARTING"));
        Assert.Same(idle, Event(idle, "Stream", "STARTING"));
        Assert.Same(idle, Event(idle, "ReplayBuffer", "STARTED"));
        var stream = Event(idle, "Stream", "STARTED");
        var both = Event(stream, "Record", "STARTED");
        var held = Event(Event(both, "Stream", "RECONNECTING"), "Record", "PAUSED");
        Assert.True(held.Reconnecting && held.Paused);
        foreach (var activity in Enum.GetValues<ObsActivity>()) Assert.True(held.IsActive(activity));
        Assert.False(held.Meets(ObsRequirement.Idle));
        Assert.False(held.Meets(ObsRequirement.NotRecording));
        Assert.False(held.Meets(ObsRequirement.NotStreaming));
        Assert.Equal(both, Event(Event(held, "Record", "RESUMED"), "Stream", "RECONNECTED"));
        var paused = Event(held, "Stream", "STOPPED");
        Assert.True(paused.IsActive(ObsActivity.Either));
        Assert.True(paused.Meets(ObsRequirement.NotStreaming));
        Assert.Same(paused, Event(paused, "Record", "STOPPING"));
        Assert.Equal(idle, Event(paused, "Record", "STOPPED"));
        Assert.Throws<InvalidDataException>(() => Event(stream, "Stream", "NEW_STATE"));
    }

    [Fact]
    public void OfflineNeverGrantsConditionsOrReportsFalseIdleToCli()
    {
        foreach (var status in Enum.GetValues<ObsStatus>())
        {
            var snapshot = new ObsSnapshot(status);
            Assert.Null(CliOutputFormatter.FormatObsStatus(snapshot, true));
            if (status == ObsStatus.Connected) continue;
            bool definitive = status is ObsStatus.Disabled or ObsStatus.Closed;
            Assert.Equal(definitive ? false : (bool?)null, snapshot.IsActive(ObsActivity.Either));
            var formatted = CliOutputFormatter.FormatObsStatus(snapshot, false);
            if (status == ObsStatus.Disabled) Assert.Null(formatted);
            else Assert.DoesNotContain("Streaming", JsonSerializer.Serialize(formatted), StringComparison.Ordinal);
            foreach (var requirement in Enum.GetValues<ObsRequirement>())
            {
                var reads = new RoutineReadOperations(_ => []) { ReadObs = () => snapshot };
                Assert.Equal("routine-condition-unavailable", RoutineConditionEvaluator.Evaluate(
                    new() { Obs = requirement }, reads, TestContext.Current.CancellationToken)?.Code);
            }
        }
    }

    [Fact]
    public async Task CheckAllReadsOnceAndDistinguishesMismatchFromUnavailable()
    {
        int calls = 0;
        var reads = new RoutineReadOperations(_ => [])
        {
            ReadObs = () => ++calls == 1
                ? new(ObsStatus.Connected, Recording: true, Paused: true)
                : new(ObsStatus.Unavailable),
        };
        var service = new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider());
        AudioRoutine[] routines = [new() { Id = "paused", OutputVolumePercent = 35, Conditions = new() { Obs = ObsRequirement.Recording } },
            new() { Id = "idle", OutputVolumePercent = 35, Conditions = new() { Obs = ObsRequirement.Idle } }];
        var results = await service.CheckAllAsync(routines, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
        Assert.Contains(results[0].Result.Checks, check => check.Area == "required-obs" && check.Status == "ready");
        Assert.Contains(results[1].Result.Checks, check => check.Code == "routine-condition-obs" && check.Status == "blocked");
        var unknown = await service.CheckAllAsync(routines, TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
        Assert.All(unknown, pair => Assert.True(pair.Result.Unavailable));
    }
}
