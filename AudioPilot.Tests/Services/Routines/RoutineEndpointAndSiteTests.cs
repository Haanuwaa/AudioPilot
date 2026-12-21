using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineEndpointAndSiteTests
{
    private static string? Evaluate(RoutineConditions conditions, RoutineReadOperations reads) =>
        RoutineConditionEvaluator.Evaluate(conditions, reads, CancellationToken.None)?.Code;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MuteFollowsTheResolvedEndpointInTheRequiredRole(bool playback)
    {
        var condition = new RoutineConditions
        {
            Device = new() { Id = "old", StableId = "stable", Playback = playback },
            DeviceMustBeCommunicationsDefault = true,
            DeviceMuted = false,
        };
        var current = new CycleDevice { Id = "now", StableId = "stable" };
        var reads = new RoutineReadOperations(_ => [current])
        {
            GetDefaultDevice = _ => new() { Id = "ordinary" },
            GetCommunicationsDefaultDevice = output => output == playback ? current : null,
            GetDeviceMuted = (output, id) => output == playback && id == current.Id ? false : null,
        };

        Assert.Null(Evaluate(condition, reads));
        Assert.Null(Evaluate(condition with { DeviceMustBeCommunicationsDefault = false }, reads));
        Assert.Equal("routine-condition-device-mute", Evaluate(condition with { DeviceMuted = true }, reads));
        Assert.Equal("routine-condition-unavailable", Evaluate(condition, reads with { GetDeviceMuted = null }));
        Assert.Equal("routine-condition-unavailable", Evaluate(condition, reads with { GetCommunicationsDefaultDevice = null }));
        Assert.Equal("routine-condition-device-not-communications-default", Evaluate(condition, reads with { GetCommunicationsDefaultDevice = reads.GetDefaultDevice }));
        Assert.NotNull((condition with { DeviceMustBeDefault = true }).Validate());
        Assert.NotNull((condition with { DeviceAvailable = false }).Validate());
        Assert.NotNull((condition with { Device = null }).Validate());
    }

    [Fact]
    public void DefaultMuteChecksRequirePositiveEvidenceAndCannotContradictTheSpecificDevice()
    {
        var conditions = new RoutineConditions { DefaultInputMuted = true, DefaultOutputMuted = false };
        var reads = new RoutineReadOperations(_ => [])
        {
            GetDefaultDevice = output => new() { Id = output ? "out" : "in" },
            GetDeviceMuted = (_, id) => id == "in",
        };
        Assert.Null(Evaluate(conditions, reads));
        Assert.Equal("routine-condition-unavailable", Evaluate(conditions, reads with { GetDefaultDevice = null }));
        Assert.Equal("routine-condition-unavailable", Evaluate(conditions, reads with { GetDeviceMuted = (_, _) => null }));
        var conflict = conditions with
        {
            Device = new() { Playback = false, Id = "in" },
            DeviceMustBeDefault = true,
            DeviceMuted = false,
        };
        Assert.Equal("Message_RoutineMuteConflict", conflict.ValidateMessage()?.Key);
        Assert.Null((conflict with { DeviceMuted = true }).Validate());
    }

    [Fact]
    public void WebsiteSilenceNeedsSharedEvidenceAndCapacity()
    {
        const string site = "mix.example";
        BrowserTab live = new("one", site, "", true, true, false, 0, 0, false, 1);
        var muted = live with { Muted = true };
        var silent = live with { Audible = false };
        Assert.Null(BrowserHub.SharedSiteActivity(site, [], false));
        Assert.Null(BrowserHub.SharedSiteActivity(site, [live with { Site = "other.mix.example" }], false));
        Assert.Null(BrowserHub.SharedSiteActivity(site, [muted, silent], true));
        Assert.False(BrowserHub.SharedSiteActivity(site, [muted, silent], false));
        Assert.True(BrowserHub.SharedSiteActivity(site, [silent, live], true));

        var condition = new RoutineConditions { Website = site, WebsiteAudioRequired = false };
        var reads = new RoutineReadOperations(_ => []);
        Assert.Equal("routine-condition-unavailable", Evaluate(condition, reads));
        Assert.Null(Evaluate(condition, reads with { IsWebsitePlaying = host => host == site ? false : null }));
        Assert.Equal("routine-condition-website", Evaluate(condition, reads with { IsWebsitePlaying = _ => true }));
        Assert.NotNull((condition with { Website = "" }).Validate());
        Assert.NotNull((condition with { Website = "https://mix.example/" }).Validate());
    }

    [Fact]
    public async Task ReadinessCachesEndpointAndWebsiteReadsOnlyWithinEachBatch()
    {
        int roles = 0, mutes = 0, sites = 0;
        var reads = new RoutineReadOperations(_ => [])
        {
            GetCommunicationsDefaultDevice = _ => { roles++; return new() { Id = "speaker" }; },
            GetDeviceMuted = (_, _) => { mutes++; return false; },
            IsWebsitePlaying = _ => { sites++; return true; },
        };
        var service = new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider());
        var routine = new AudioRoutine
        {
            Name = "Music",
            MasterVolumePercent = 25,
            Conditions = new()
            {
                Device = new() { Id = "speaker" },
                DeviceMuted = false,
                DeviceMustBeCommunicationsDefault = true,
                Website = "mix.example",
            },
        };
        for (int batch = 1; batch <= 2; batch++)
        {
            var items = await service.CheckAllAsync([routine, routine.Clone()], CancellationToken.None);
            Assert.All(items, item => Assert.Contains(item.Result.Checks, check => check.Area == "required-website" && check.Status == "ready"));
            Assert.Equal((batch, batch, batch), (roles, mutes, sites));
        }
    }

    [Fact]
    public void DefaultTransitionCannotWriteTheRoleThatItMonitors()
    {
        var routine = new AudioRoutine
        {
            OutputDeviceId = "speaker",
            Triggers = [new()
            {
                Kind = RoutineTriggerKind.DeviceAvailability,
                Device = new() { Id = "headset" },
                DeviceTransition = DeviceAvailabilityTransition.BecomesDefault,
            }],
        };
        Assert.Equal("Routine_DefaultTransitionFeedback", routine.ValidateTriggersMessage()?.Key);
        routine.RouteToApplication = true;
        Assert.Null(routine.ValidateTriggers());
    }
}
