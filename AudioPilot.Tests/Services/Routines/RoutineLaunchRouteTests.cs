using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineLaunchRouteTests
{
    private const string App = @"C:\Apps\Voice.exe";
    private readonly RoutineLifetimeService _lifetime = new();
    private readonly FakeRoutineProcessSnapshotProvider _processes = new();
    private readonly List<string> _writes = [];

    private RoutineStatefulSession Activate(string output = "out", bool input = true, string app = App)
    {
        var rule = new RoutineAppAudioRule
        {
            AppPath = app,
            Output = new() { Id = output },
            Input = input ? new() { Id = "mic", Playback = false } : null,
            RouteOnLaunch = true,
        };
        var routine = new AudioRoutine
        {
            Id = output,
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            AppAudioRules = [rule],
        };
        return _lifetime.Register(routine, null, null, null, null, null, launchRoutes: [new(rule, null, null)],
            cancellationToken: TestContext.Current.CancellationToken);
    }

    private Task<int> Launch(RoutineProcessSnapshot process, bool current = true) =>
        _lifetime.ApplyLaunchRoutesAsync(process, null, _processes,
            playback => playback ? [new() { Id = "out" }, new() { Id = "other" }] : [new() { Id = "mic" }],
            (_, _, target, _) => { _writes.Add(target); return new(true, Applied: true); },
            () => current, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(true, "ready")]
    [InlineData(false, "ready")]
    [InlineData(true, "manual")]
    [InlineData(true, "reused")]
    [InlineData(false, "exit")]
    [InlineData(false, "failure")]
    public async Task OnlyDeferredDirectionsCanResumeForTheSameLaunch(bool output, string outcome)
    {
        Activate();
        RoutineProcessSnapshot app = new(42, App, StartTimeUtcTicks: 11);
        _processes.CaptureAllSnapshots.Add(app);
        int attempts = 0;
        RoutineAppAudioApplicationResult Apply(RoutineProcessSnapshot process, bool playback, string target, bool restore)
        {
            if (output == playback)
            {
                attempts++;
                if (attempts <= 2) return new(false, DeferredNoAudio: true);
                if (outcome == "failure") return new(false);
            }
            _writes.Add(target);
            return new(true, Applied: true);
        }

        Task<int> Run(RoutineProcessSnapshot? started = null) =>
            _lifetime.ApplyLaunchRoutesAsync(started, null, _processes,
                playback => [new() { Id = playback ? "out" : "mic" }], Apply,
                () => true, TestContext.Current.CancellationToken);

        Assert.Equal(0, await Run(app));
        Assert.Equal(0, await Run(app));
        Assert.Equal(1, attempts);
        Assert.Equal((output, !output), _lifetime.PendingLaunchDirections(42));
        Assert.Equal((false, false), _lifetime.PendingLaunchDirections(43));
        if (outcome != "exit") _processes.SetTryCaptureResult(app);
        Assert.Equal(0, await Run());
        if (outcome == "reused") _processes.SetTryCaptureResult(app with { StartTimeUtcTicks = 13 });
        if (outcome == "manual") _lifetime.MarkManualRouting(42, output, [app]);
        Assert.Equal(outcome == "failure" ? 1 : 0, await Run());
        Assert.Equal(0, await Run());
        Assert.Equal((false, false), _lifetime.PendingLaunchDirections());
        Assert.Equal(outcome == "exit" ? 1 : outcome is "manual" or "reused" ? 2 : 3, attempts);
        Assert.Equal(outcome == "ready" ? 2 : 1, _writes.Count);
        Assert.Equal(output ? "mic" : "out", _writes[0]);
        Assert.Equal(2, _processes.CaptureAllCallCount);
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    public async Task NewerSettledRouteBlocksPendingWriteOnlyForSameProcessIdentity(long started, bool shouldApply)
    {
        var waiting = Assert.Single(Activate(input: false).AppAudioRuleTracker.LaunchRoutes!);
        var newer = Assert.Single(Activate("other", input: false).AppAudioRuleTracker.LaunchRoutes!);
        RoutineProcessSnapshot oldApp = new(42, App, StartTimeUtcTicks: 11);
        var current = oldApp with { StartTimeUtcTicks = started };
        Assert.True(newer.Begin(oldApp, [oldApp]));
        Assert.True(waiting.Begin(current, [current]));
        waiting.SetPending(true, true);
        _processes.SetTryCaptureResult(current);
        await _lifetime.ApplyLaunchRoutesAsync(null, null, _processes, _ => [new() { Id = "out" }],
            (_, _, target, _) => { _writes.Add(target); return new(true, Applied: true); },
            () => true, TestContext.Current.CancellationToken);
        Assert.Equal(shouldApply ? 1 : 0, _writes.Count);
        Assert.False(waiting.Pending);
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(false, "original", false)]
    [InlineData(false, null, true)]
    public void ExactRestartsRestoreOriginalRouteWithoutRewritingInheritedDevice(bool playback, string? original, bool packaged)
    {
        const string package = "Voice_123456789abcd!Voice";
        var owners = new RoutineRouteOwnership();
        List<IRoutineAudioChange> changes = [];
        RoutineProcessSnapshot first = new(42, App, AppUserModelId: packaged ? package : null, StartTimeUtcTicks: 10);
        var rule = new RoutineAppAudioRule
        {
            AppPath = packaged ? package : App,
            Output = playback ? new() { Id = "target" } : null,
            Input = playback ? null : new() { Id = "target", Playback = false },
            RouteOnLaunch = true,
        };
        var route = new RoutineLaunchRoute(rule, first, changes);
        string? device = original;
        int writes = 0;
        long active = 10;
        for (long started = 10; started <= 16; started++)
        {
            long instance = active = started;
            var process = first with { ProcessId = 42 + (int)(started % 2), StartTimeUtcTicks = started };
            if (started > 10) Assert.True(route.Begin(process, [process]));
            var result = owners.Apply((uint)process.ProcessId, playback, "target", true, () => instance == active,
                () => new(true, false, device), id => { device = id; writes++; return true; });
            route.Own(playback, result.Change!);
            Assert.Equal(1, writes);
        }
        var report = new RoutineRestoreReport();
        Assert.Single(changes).Restore(report);
        Assert.Equal(original, device);
        Assert.Equal(2, writes);
        var release = AppViewModel.CreateRoutineReleaseEntry(Activate(), true, report);
        Assert.Equal("routine-restore-complete", release.DiagCode);
        Assert.Equal("0", release.Details!["changedSinceApply"]);
    }

    [Theory]
    [InlineData(true, "exit", "original")]
    [InlineData(false, "exit", "original")]
    [InlineData(true, "fast-restart", "original")]
    [InlineData(false, "changed", "different")]
    [InlineData(true, "failed", "target")]
    [InlineData(true, "end", "target")]
    public async Task RestartAfterAnIdleInstanceChecksInheritedPreferenceAgain(bool playback, string scenario, string expected)
    {
        var rule = new RoutineAppAudioRule
        {
            AppPath = App,
            Output = playback ? new() { Id = "target" } : null,
            Input = playback ? null : new() { Id = "target", Playback = false },
            RouteOnLaunch = true,
        };
        var routine = new AudioRoutine { Id = "restart", TriggerKind = RoutineTriggerKind.SteamBigPicture, AppAudioRules = [rule] };
        var owners = new RoutineRouteOwnership();
        List<IRoutineAudioChange> changes = [];
        _lifetime.Register(routine, null, null, null, null, null, launchRoutes: [new(rule, null, changes)],
            cancellationToken: TestContext.Current.CancellationToken);
        string? device = "original";
        int active = 0;
        RoutineAppAudioApplicationResult Apply(RoutineProcessSnapshot app, bool output, string target, bool restore)
        {
            Assert.Equal(playback, output);
            if (app.ProcessId == 43) return new(false, DeferredNoAudio: scenario != "failed");
            return owners.Apply((uint)app.ProcessId, output, target, restore, () => app.ProcessId == active,
                () => new(true, false, device), id => { device = id; return true; });
        }

        Task<int> Run(int pid)
        {
            active = pid;
            var all = _processes.CaptureAllSnapshots;
            all.Clear();
            if (pid != 0) all.Add(new(pid, App, StartTimeUtcTicks: pid));
            return _lifetime.ApplyLaunchRoutesAsync(pid == 0 ? null : all[0], null, _processes,
                _ => [new() { Id = "target" }], Apply, () => true, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, await Run(42));
        Assert.Equal("target", device);
        Assert.Equal(scenario == "failed" ? 1 : 0, await Run(43));
        if (scenario != "fast-restart")
        {
            Assert.Equal(0, await Run(0));
            Assert.Equal((false, false), _lifetime.PendingLaunchDirections());
        }
        if (scenario == "changed") device = "different";
        if (scenario != "end") Assert.Equal(0, await Run(44));
        var report = new RoutineRestoreReport();
        Assert.Single(changes).Restore(report);
        Assert.Equal(expected, device);
        Assert.Equal(scenario == "end" ? 1 : 0, report.Unavailable);
    }

    [Theory]
    [InlineData("override", "user")]
    [InlineData("released", "target")]
    [InlineData("launcher", "target")]
    [InlineData("external", "external")]
    [InlineData("newer", "target")]
    public void RestartDoesNotReclaimSupersededOrAmbiguousPreferences(string scenario, string expected)
    {
        var owners = new RoutineRouteOwnership();
        List<IRoutineAudioChange> changes = [];
        string path = scenario == "launcher" ? @"C:\Steam\steam.exe" : App;
        RoutineProcessSnapshot first = new(42, path, StartTimeUtcTicks: 10);
        var route = new RoutineLaunchRoute(new() { AppPath = path, Output = new() { Id = "target" } }, first, changes);
        string? device = null;
        bool firstRunning = true;
        IRoutineAudioChange Apply(uint pid) => owners.Apply(pid, true, "target", true, () => pid != 42 || firstRunning,
            () => new(true, false, device), id => { device = id; return true; }).Change!;

        route.Own(true, Apply(42));
        using var newer = scenario == "newer" ? Apply(42) : null;
        if (scenario == "released") owners.Forget(42, true);
        firstRunning = false;
        if (scenario == "override") device = "user";
        RoutineProcessSnapshot next = new(43, scenario == "launcher" ? @"C:\Steam\bin\steamwebhelper.exe" : path, StartTimeUtcTicks: 11);
        Assert.True(route.Begin(next, [next]));
        route.Own(true, Apply(43));
        if (scenario == "external") device = "external";
        Assert.Single(changes).Restore();
        Assert.Equal(expected, device);
    }

    [Fact]
    public async Task ManualOverrideBeforeNotificationProtectsOnlyTheEditedDirectionUntilEnd()
    {
        Activate();
        RoutineProcessSnapshot app = new(42, App, StartTimeUtcTicks: 11);
        var all = _processes.CaptureAllSnapshots;
        all.Add(app);
        _lifetime.MarkManualRouting(42, true, all);
        await Launch(app);
        all[0] = new(55, App, StartTimeUtcTicks: 12);
        await Launch(all[0]);
        Assert.Equal(["mic", "mic"], _writes);
        _lifetime.MarkAllRoutingManuallyOverridden();
        Assert.Null(_lifetime.LaunchCaptureOptions);
        all[0] = new(56, App, StartTimeUtcTicks: 13);
        await Launch(all[0]);
        Assert.Equal(2, _writes.Count);
    }

    [Fact]
    public async Task InvalidatedPausedAndUnverifiableStartsNeverWrite()
    {
        Activate();
        RoutineProcessSnapshot app = new(42, App, StartTimeUtcTicks: 11);
        _processes.CaptureAllSnapshots.Add(app);
        await Launch(app, current: false);
        _lifetime.SetAutomaticPaused(true);
        await Launch(app);
        _lifetime.SetAutomaticPaused(false);
        await Launch(app with { IdentityUnavailable = true });
        await Launch(app with { StartTimeUtcTicks = null });
        await Launch(app with { StartTimeUtcTicks = 10 });
        Assert.Empty(_writes);
        await Launch(app);
        Assert.Equal(["out", "mic"], _writes);
    }

    [Fact]
    public async Task RemovingConfigurationStopsLaunchRoutingEvenBeforeDeferredTeardown()
    {
        Activate();
        RoutineProcessSnapshot app = new(42, App, StartTimeUtcTicks: 11);
        _processes.CaptureAllSnapshots.Add(app);
        Assert.Single(_lifetime.Synchronize([], []));
        Assert.Null(_lifetime.LaunchCaptureOptions);
        await Launch(app);
        Assert.Empty(_writes);
        Assert.Equal(0, _processes.CaptureAllCallCount);
    }

    [Fact]
    public async Task NewestRuleWinsPerDirectionAndHelperCannotReplayIt()
    {
        Activate();
        Activate("other", input: false);
        RoutineProcessSnapshot root = new(42, App, StartTimeUtcTicks: 11);
        RoutineProcessSnapshot child = new(43, App, ParentProcessId: 42, StartTimeUtcTicks: 12);
        _processes.CaptureAllSnapshots.AddRange([root, child]);
        await Launch(child);
        Assert.Empty(_writes);
        await Task.WhenAll(Launch(root), Launch(root));
        await Launch(child);
        Assert.Equal(["other", "mic"], _writes);
    }

    [Fact]
    public async Task MissingEndpointDoesNotBlockInputOrRetryOnDuplicateSignals()
    {
        Activate("missing");
        RoutineProcessSnapshot app = new(42, App, StartTimeUtcTicks: 11);
        _processes.CaptureAllSnapshots.Add(app);
        Assert.Equal(1, await Launch(app));
        Assert.Equal(0, await Launch(app));
        Assert.Equal(["mic"], _writes);
    }

    [Fact]
    public async Task PackagedRuleRequestsAppIdentityAndRejectsAnotherPackage()
    {
        const string aumid = "Voice_123456789abcd!Voice";
        Activate(app: aumid);
        Assert.Equal(RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId, _lifetime.LaunchCaptureOptions);
        RoutineProcessSnapshot app = new(42, App, AppUserModelId: aumid, StartTimeUtcTicks: 11);
        _processes.CaptureAllSnapshots.Add(app);
        await Launch(app with { AppUserModelId = "Other_123456789abcd!Other" });
        Assert.Empty(_writes);
        await Launch(app);
        Assert.Equal(["out", "mic"], _writes);
        Assert.Equal(RoutineProcessSnapshotCaptureOptions.Full, Assert.Single(_processes.CaptureAllOptionsHistory));
    }
}
