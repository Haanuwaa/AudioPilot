using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Routines;

public sealed class AppDeviceCycleServiceTests
{
    [Fact]
    public void MultipleProcessesRequireAnUnambiguousAudioOwnerAndVerifiedLifetime()
    {
        Dictionary<uint, long?> candidates = new() { [42] = 120, [43] = 130, [44] = null };
        HashSet<uint> active = [43];
        Assert.Equal((43u, 130L), AudioDeviceService.SelectCycleProcess(candidates, active).GetValueOrDefault());
        active.Add(42);
        Assert.Null(AudioDeviceService.SelectCycleProcess(candidates, active));
        active = [44];
        Assert.Null(AudioDeviceService.SelectCycleProcess(candidates, active));
        active.Clear();
        Assert.Null(AudioDeviceService.SelectCycleProcess(candidates, active));
    }

    private static AudioRoutine Member(string id, int order, bool output = true) => new()
    {
        Id = id,
        Name = id,
        HotkeyCycleGroup = "Desk",
        DisplayOrder = order,
        Hotkey = "Ctrl+Alt+R",
        RouteToApplication = true,
        TargetAppPath = @"C:\Music\Player.exe",
        OutputDeviceId = output ? id : "",
        InputDeviceId = output ? "" : id,
    };

    private static ApplicationRoutingCheck Check(string? id = "a", bool output = true) =>
        new(new(42, 123, "Player"), output,
            [new() { Id = "a", Name = "USB" }, new() { Id = "b", Name = "Headset" }, new() { Id = "c", Name = "Monitor" }],
            [new(Role.Console, "a", new(true, false, id)), new(Role.Multimedia, "a", new(true, false, id)),
                new(Role.Communications, "a", new(true, false, id))], ["a"], true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadsExternalPreferenceOnEachPressSkipsAbsentAndWrapsInSavedOrder(bool output)
    {
        AudioRoutine[] members = [Member("b", 3, output), Member("a", 1, output), Member("gone", 2, output), Member("c", 4, output)];
        var cycles = new RoutineHotkeyCycleService();
        List<string> writes = [];
        Task<RoutineCycleResult> Press(string? current) => cycles.RunAsync("Desk", members, (_, _) => throw new InvalidOperationException(),
            TestContext.Current.CancellationToken, (ordered, token) => AppDeviceCycle.ApplyAsync(ordered, Check(current, output), (id, _) =>
            {
                writes.Add(id);
                return Task.FromResult(new ApplicationRoutingChange(ProcessAudioRoutingResult.Applied, new(true, false, id)));
            }, token));

        Assert.Equal("b", (await Press(null)).Routine?.Id);
        Assert.Equal("a", (await Press("c")).Routine?.Id);
        members[0].Enabled = false;
        Assert.Equal("c", (await Press("a")).Routine?.Id);
        Assert.Equal(["b", "a", "c"], writes);
        Assert.False(HotkeyDescriptors.AllowsKeyboardRepeat(AppConstants.Hotkeys.RoutineHotkeyIdBase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedDeviceInEditedGroupDoesNotStrandOtherDevices(bool output)
    {
        var repeat = Member("a", 3, output);
        repeat.Id = "duplicate";
        AudioRoutine[] members = [Member("a", 1, output), Member("b", 2, output), repeat, Member("c", 4, output)];
        string current = "a";
        List<string> writes = [];
        for (int i = 0; i < 3; i++)
        {
            await AppDeviceCycle.ApplyAsync(members, Check(current, output), (id, _) =>
            {
                current = id;
                writes.Add(id);
                return Task.FromResult(new ApplicationRoutingChange(ProcessAudioRoutingResult.Applied, new(true, false, id)));
            }, TestContext.Current.CancellationToken);
        }
        Assert.Equal(["b", "c", "a"], writes);
    }

    [Fact]
    public async Task UncertainReadMixedRolesOrNoAlternativeNeverWrites()
    {
        AudioRoutine[] members = [Member("a", 1), Member("b", 2)];
        Task<RoutineCycleResult> Press(ApplicationRoutingCheck check) => AppDeviceCycle.ApplyAsync(members, check,
            (_, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken);
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(Check() with { ScanComplete = false })).Code);
        var partial = new AudioDeviceInventory([.. Check().Devices], isComplete: false);
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(Check() with { Devices = partial })).Code);
        var mixed = Check();
        mixed.Roles[1] = new(Role.Multimedia, "a", new(true, false, "b"));
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(mixed)).Code);
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(Check(null) with { ActiveIds = ["a", "b"] })).Code);
        members[1].OutputVolumePercent = 45;
        Assert.False(AppDeviceCycle.IsRouteGroup(members));
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(Check())).Code);
        members[1] = Member("absent", 2);
        members[1].OutputDeviceName = "Headset";
        Assert.Equal(AppDeviceCycle.NoAlternative, (await Press(Check())).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IdleAppNeedsAUniformDefaultUnlessItsRouteIsKnown(bool output)
    {
        AudioRoutine[] members = [Member("a", 1, output), Member("b", 2, output)];
        var idle = Check(null, output) with { ActiveIds = [] };
        List<string> writes = [];
        Task<RoutineCycleResult> Press(ApplicationRoutingCheck check) => AppDeviceCycle.ApplyAsync(members, check, (id, _) =>
        {
            writes.Add(id);
            return Task.FromResult(new ApplicationRoutingChange(ProcessAudioRoutingResult.Applied, new(true, false, id)));
        }, TestContext.Current.CancellationToken);

        idle.Roles[2] = idle.Roles[2] with { DefaultId = "b" };
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(idle)).Code);
        var missing = idle with { Roles = [.. idle.Roles.Select(role => role with { DefaultId = null })] };
        Assert.Equal(AppDeviceCycle.Unavailable, (await Press(missing)).Code);
        Assert.Empty(writes);

        await Press(Check(null, output) with { ActiveIds = [] });
        await Press(idle with { ActiveIds = ["b"] });
        await Press(idle with { Roles = [.. idle.Roles.Select(role => role with { Preference = new(true, false, "a") })] });
        Assert.Equal(["b", "a", "b"], writes);
    }

    [Fact]
    public async Task FailedDeferredOrUnverifiedWriteStopsAfterOneAttempt()
    {
        AudioRoutine[] members = [Member("a", 1), Member("b", 2), Member("c", 3)];
        foreach (var change in new ApplicationRoutingChange[]
        {
            new(ProcessAudioRoutingResult.Failed, default, MayHaveWritten: true),
            new(ProcessAudioRoutingResult.DeferredNoAudio, default),
            new(ProcessAudioRoutingResult.Applied, new(true, true, null)),
            new(ProcessAudioRoutingResult.Applied, new(true, false, "c")),
        })
        {
            int attempts = 0;
            var result = await AppDeviceCycle.ApplyAsync(members, Check(), (id, _) =>
            {
                Assert.Equal("b", id);
                attempts++;
                return Task.FromResult(change);
            }, TestContext.Current.CancellationToken);
            Assert.Equal("routine-cycle-failed", result.Code);
            Assert.False(result.Execution.Success);
            Assert.Equal(1, attempts);
        }
    }
}
