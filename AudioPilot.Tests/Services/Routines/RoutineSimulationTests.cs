using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineSimulationTests
{
    [Fact]
    public async Task RouteOnlyPreviewReadsTheAppPreferenceWithoutScanningSessions()
    {
        const string path = @"C:\Apps\Chat.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, path, StartTimeUtcTicks: 5));
        int routeReads = 0;
        var service = new RoutineReadinessService(new(_ => [new() { Id = "headset", Name = "Private device" }])
        {
            Simulation = new()
            {
                GetRoute = (pid, playback) => { routeReads++; return new(pid == 42 && playback, false, null); },
                GetSessions = (_, _) => throw new InvalidOperationException(),
            },
        }, processes);
        var result = await service.CheckAsync(new()
        {
            AppAudioRules =
            [
                new() { AppPath = path, Output = new() { Id = "headset" } },
                new() { AppPath = @"C:\Apps\Absent.exe", Output = new() { Id = "missing" } },
            ],
        }, TestContext.Current.CancellationToken);
        Assert.True(result.Ready);
        Assert.Equal(1, routeReads);
        Assert.Collection(result.Changes, route =>
        {
            Assert.True(route.WasDefault);
            Assert.Equal("Private device", route.After);
            Assert.Equal("<redacted>", route.Redact().After);
            Assert.Equal("<redacted>", route.Redact().Target);
        }, closed => Assert.Equal("skipped", closed.Status));
    }

    [Fact]
    public async Task CombinedPreviewSharesRouteReadsButOnlyScansSessionsForLevelRules()
    {
        const string music = @"C:\Apps\Music.exe";
        const string chat = @"C:\Apps\Chat.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music, StartTimeUtcTicks: 1));
        processes.CaptureAllSnapshots.Add(new(43, chat, StartTimeUtcTicks: 2));
        List<uint> requested = [];
        int routes = 0;
        var service = new RoutineReadinessService(new(_ => [new() { Id = "out", Name = "Output" }])
        {
            Simulation = new()
            {
                GetRoute = (_, _) => { routes++; return new(true, false, null); },
                GetSessions = (pids, _) => { requested.AddRange(pids); return [new(42, "music", 80m, false)]; },
            },
        }, processes);
        var devices = new AudioRoutine
        {
            AppAudioRules =
            [
                new() { AppPath = music, Output = new() { Id = "out" } },
                new() { AppPath = chat, Output = new() { Id = "out" } },
            ],
        };
        var combined = devices.Clone();
        combined.AppAudioRules![0].VolumePercent = 25m;

        var results = await service.CheckAllAsync([devices, combined], TestContext.Current.CancellationToken);

        Assert.Equal(1, processes.CaptureAllCallCount);
        Assert.Equal(2, routes);
        Assert.Equal(42u, Assert.Single(requested));
        Assert.Equal(2, results[0].Result.Changes.Count);
        Assert.Equal(3, results[1].Result.Changes.Count);
        Assert.Contains(results[1].Result.Changes, c => c.Before is 80m && c.After is 25m);
    }

    [Theory]
    [InlineData(null, true, false, "unknown")]
    [InlineData(5L, false, false, "unknown")]
    [InlineData(5L, true, true, "blocked")]
    public async Task RoutePreviewRejectsUnsafeProcessOrPreference(long? startTime, bool available, bool mixed, string expected)
    {
        const string path = @"C:\Private\Chat.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, path, StartTimeUtcTicks: startTime));
        int reads = 0;
        var service = new RoutineReadinessService(new(_ => [new() { Id = "mic" }])
        {
            Simulation = new() { GetRoute = (_, playback) => { reads++; return new(available && !playback, mixed, null); } },
        }, processes);
        var routine = new AudioRoutine
        {
            AppAudioRules = [new() { AppPath = path, Input = new() { Id = "mic", Playback = false } }],
        };
        var result = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.False(result.Ready);
        Assert.Equal(expected, Assert.Single(result.Checks, item => item.Area == "app-route").Status);
        Assert.Equal(startTime == null ? 0 : 1, reads);
        Assert.Empty(result.Changes);
        Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineCheck(routine, result, true, true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResolvesTheActualTargetAndReusesRoleAndLevelReadsAcrossABatch()
    {
        int roles = 0, levels = 0;
        List<string> devices = [];
        var reads = new RoutineReadOperations(_ => [new() { Id = "new", Name = "Private headset", StableId = "stable" }])
        {
            Simulation = new()
            {
                GetRole = (_, _) => { roles++; return new() { Id = "old", Name = "Private speakers" }; },
                GetLevel = (_, id) => { levels++; devices.Add(id); return new(65m, true, 40m); },
            },
        };
        AudioRoutine routine = new()
        {
            Name = "Private routine",
            OutputDeviceId = "obsolete",
            OutputDeviceStableId = "stable",
            OutputVolumePercent = 85m,
            OutputMuteAction = RoutineMuteAction.Mute,
        };
        var service = new RoutineReadinessService(reads, new FakeRoutineProcessSnapshotProvider());
        var results = await service.CheckAllAsync([routine, routine.Clone()], TestContext.Current.CancellationToken);

        Assert.Equal(2, roles);
        Assert.Equal(1, levels);
        Assert.Equal("new", Assert.Single(devices));
        Assert.Equal("obsolete", routine.OutputDeviceId);
        Assert.Null(routine.LastRunUtc);
        foreach (var (_, result) in results)
        {
            Assert.True(result.Ready);
            Assert.Collection(result.Changes,
                device => { Assert.Equal("Private speakers", device.Before); Assert.Equal("Private headset", device.After); },
                volume => { Assert.Equal(65m, volume.Before); Assert.Equal(40m, volume.After); },
                mute => Assert.Equal("unchanged", mute.Status));
            Assert.Contains("65% → 40%", result.FormatForUi(new LocalizationService("es")), StringComparison.Ordinal);
            Assert.Contains("Cambios previstos", result.FormatForUi(new LocalizationService("es")), StringComparison.Ordinal);
        }
        var payload = JsonNode.Parse(CliOutputFormatter.FormatRoutineChecks(results, true, false))!;
        Assert.Equal(40m, payload["data"]!["results"]![0]!["changes"]![1]!["after"]!.GetValue<decimal>());
        foreach (bool json in new[] { true, false })
            Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineChecks(results, json, true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SplitRolesMonitoringAndUnknownLevelsStayDistinct()
    {
        var service = new RoutineReadinessService(new(_ => [new() { Id = "mic", Name = "USB mic" }])
        {
            Simulation = new()
            {
                GetRole = (_, role) => role == Role.Console ? new() { Id = "mic", Name = "USB mic" } : new() { Id = "other", Name = "Webcam" },
                GetMonitoring = id => new(true, id != "mic", null, false, null, null),
                GetLevel = (_, _) => throw new IOException("Private endpoint"),
            },
        }, new FakeRoutineProcessSnapshotProvider());
        var result = await service.CheckAsync(new()
        {
            InputDeviceId = "mic",
            InputVolumePercent = 33.5m,
            InputMonitoringAction = RoutineInputMonitoringAction.Disable,
        }, TestContext.Current.CancellationToken);
        Assert.True(result.Ready);
        Assert.Collection(result.Changes,
            first => { Assert.Equal("console", first.Role); Assert.Equal("unchanged", first.Status); },
            second => { Assert.Equal("multimedia", second.Role); Assert.Equal("change", second.Status); },
            volume => { Assert.Null(volume.Before); Assert.Equal("unknown", volume.Status); Assert.Equal(33.5m, volume.After); },
            monitor => { Assert.Equal(false, monitor.After); Assert.Equal("unchanged", monitor.Status); });
    }

    [Fact]
    public async Task MonitoringCanChangeOutputEvenWhenAlreadyEnabled()
    {
        CycleDevice target = new() { Id = "new", Name = "Headphones" };
        var service = new RoutineReadinessService(new(_ => [new() { Id = "old", Name = "Speakers" }, target])
        {
            GetDefaultDevice = _ => new() { Id = "mic", Name = "Microphone" },
            GetListenMonitorOutput = () => target,
            Simulation = new() { GetMonitoring = _ => new(true, true, null, true, "old", null) },
        }, new FakeRoutineProcessSnapshotProvider());
        var result = await service.CheckAsync(new() { InputMonitoringAction = RoutineInputMonitoringAction.Enable }, TestContext.Current.CancellationToken);
        Assert.Collection(result.Changes,
            toggle => Assert.Equal("unchanged", toggle.Status),
            route => { Assert.Equal("Speakers", route.Before); Assert.Equal("Headphones", route.After); Assert.Equal("change", route.Status); });
    }

    [Fact]
    public async Task MonitoringPreviewShowsTheMoveFromAPinnedEndpointToTheSystemDefault()
    {
        CycleDevice output = new() { Id = "headphones", Name = "Private headset" };
        var service = new RoutineReadinessService(new(_ => [output])
        {
            GetDefaultDevice = playback => playback ? output : new() { Id = "mic", Name = "Private mic" },
            GetListenMonitorOutput = () => null,
            Simulation = new() { GetMonitoring = _ => new(true, true, null, true, output.Id, null) },
        }, new FakeRoutineProcessSnapshotProvider());
        AudioRoutine routine = new() { InputMonitoringAction = RoutineInputMonitoringAction.Enable };
        var result = await service.CheckAsync(routine, TestContext.Current.CancellationToken);

        Assert.True(result.Ready);
        Assert.Collection(result.Changes,
            toggle => Assert.Equal("unchanged", toggle.Status),
            route =>
            {
                Assert.Equal("input-monitoring-output", route.Area);
                Assert.Equal("change", route.Status);
                Assert.True(route.UsesDefault);
                Assert.Equal(output.Name, route.Before);
                Assert.Null(route.After);
                Assert.Contains("Private headset → Predeterminado del sistema", route.Format(new LocalizationService("es")), StringComparison.Ordinal);
                Assert.Contains("من Private headset إلى جهاز النظام الافتراضي", route.Format(new LocalizationService("ar")), StringComparison.Ordinal);
            });
        string json = CliOutputFormatter.FormatRoutineCheck(routine, result, true, true);
        Assert.DoesNotContain("Private", json, StringComparison.Ordinal);
        var changes = JsonNode.Parse(json)!["data"]!["changes"]!;
        Assert.Null(changes[0]!["usesDefault"]);
        Assert.True(changes[1]!["usesDefault"]!.GetValue<bool>());
        Assert.Contains("→ System default", CliOutputFormatter.FormatRoutineCheck(routine, result, false, true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingPinnedOutputNameDoesNotDiscardTheMonitoringPreview()
    {
        var service = new RoutineReadinessService(new(_ => throw new IOException("Private endpoint"))
        {
            GetDefaultDevice = playback => new() { Id = playback ? "speaker" : "mic", Name = playback ? "Speaker" : "Mic" },
            Simulation = new() { GetMonitoring = _ => new(true, false, null, true, "unavailable", null) },
        }, new FakeRoutineProcessSnapshotProvider());
        var result = await service.CheckAsync(new() { InputMonitoringAction = RoutineInputMonitoringAction.Enable }, TestContext.Current.CancellationToken);
        Assert.True(result.Ready);
        Assert.Collection(result.Changes,
            toggle => Assert.Equal("change", toggle.Status),
            route => { Assert.True(route.UsesDefault); Assert.Equal("unknown", route.Status); });
    }

    [Fact]
    public async Task MonitorLookupFailureStaysLocalToAffectedRoutinesAndIsCachedPerBatch()
    {
        int lookups = 0;
        var service = new RoutineReadinessService(new(_ => [])
        {
            GetDefaultDevice = playback => playback ? null : new() { Id = "mic", Name = "Microphone" },
            GetListenMonitorOutput = () => { lookups++; throw new IOException("Private output name"); },
            Simulation = new() { GetMonitoring = _ => new(true, true, null, false, null, null) },
        }, new FakeRoutineProcessSnapshotProvider());
        var enable = new AudioRoutine { InputMonitoringAction = RoutineInputMonitoringAction.Enable };
        var disable = new AudioRoutine { InputMonitoringAction = RoutineInputMonitoringAction.Disable };

        var results = await service.CheckAllAsync([enable, enable.Clone(), disable], TestContext.Current.CancellationToken);

        Assert.Equal(1, lookups);
        Assert.All(results.Take(2), entry =>
        {
            Assert.True(entry.Result.Unavailable);
            Assert.False(entry.Result.Ready);
            Assert.Empty(entry.Result.Changes);
            Assert.DoesNotContain(entry.Result.Checks, check => check.Area == "output");
        });
        Assert.True(results[2].Result.Ready);
        Assert.Equal(false, Assert.Single(results[2].Result.Changes).After);
        Assert.DoesNotContain("Private output name", CliOutputFormatter.FormatRoutineChecks(results, true, false));
    }

    [Fact]
    public async Task BatchSessionReadsExcludeApplicationsOnlyTargetedByBlockedRoutines()
    {
        const string music = @"C:\Apps\Music.exe";
        const string other = @"C:\Apps\Other.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music));
        processes.CaptureAllSnapshots.Add(new(43, other));
        List<uint> requested = [];
        var service = new RoutineReadinessService(new(_ => [])
        {
            Simulation = new()
            {
                GetSessions = (pids, _) => { requested.AddRange(pids); return []; },
            },
        }, processes);
        var ready = new AudioRoutine { AppAudioRules = [new() { AppPath = music, VolumePercent = 50m }] };
        var blocked = new AudioRoutine { OutputDeviceId = "missing", AppAudioRules = [new() { AppPath = other, VolumePercent = 25m }] };

        var results = await service.CheckAllAsync([ready, blocked], TestContext.Current.CancellationToken);

        Assert.Equal(42u, Assert.Single(requested));
        Assert.Equal("waiting", Assert.Single(results[0].Result.Changes).Status);
        Assert.False(results[1].Result.Ready);
        Assert.Empty(results[1].Result.Changes);
    }

    [Fact]
    public async Task LowerOnlyPreviewKeepsQuieterAndUnknownLevelsAndAppliesOutputCap()
    {
        const string music = @"C:\Apps\Music.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music));
        var service = new RoutineReadinessService(new(_ => [])
        {
            GetDefaultDevice = _ => new() { Id = "speakers", Name = "Output" },
            Simulation = new()
            {
                GetLevel = (_, _) => new(70m, true, 15m),
                GetSessions = (_, _) => [new(42, "quiet", 12m, false), new(42, "loud", 70m, true), new(42, "unknown", null, false)],
            },
        }, processes);
        var routine = new AudioRoutine
        {
            OutputVolumePercent = 25m,
            OutputVolumeLowerOnly = true,
            AppAudioRules = [new() { AppPath = music, VolumePercent = 25m, LowerOnly = true, FadeMilliseconds = 300 }],
        };
        var result = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.Collection(result.Changes,
            output => { Assert.Equal(15m, output.After); Assert.Equal(15m, output.MaximumPercent); },
            quiet => { Assert.Equal(12m, quiet.After); Assert.Equal("unchanged", quiet.Status); Assert.Equal(0, quiet.FadeMilliseconds); },
            loud => { Assert.Equal(25m, loud.After); Assert.Equal(300, loud.FadeMilliseconds); },
            unknown => { Assert.Null(unknown.After); Assert.Equal("unknown", unknown.Status); });
        Assert.Contains("Lower to at most 25%", CliOutputFormatter.FormatRoutineCheck(routine, result, false, true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FadesAreOnlyShownForSessionsThatExecutionWillRamp()
    {
        const string music = @"C:\Apps\Music.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music));
        var service = new RoutineReadinessService(new(_ => [])
        {
            Simulation = new()
            {
                GetSessions = (_, _) => [new(42, "quiet", 1m, false), new(42, "loud", 80m, false)],
            },
        }, processes);
        var result = await service.CheckAsync(new()
        {
            AppAudioRules = [new() { AppPath = music, VolumePercent = 25m, Duck = true, FadeMilliseconds = 300 }],
        }, TestContext.Current.CancellationToken);
        Assert.Collection(result.Changes,
            quiet => { Assert.Equal(.75m, quiet.After); Assert.Equal(0, quiet.FadeMilliseconds); },
            loud => { Assert.Equal(60m, loud.After); Assert.Equal(300, loud.FadeMilliseconds); });
    }

    [Fact]
    public async Task BlockedChecksDoNotReadPlaybackLevelsOrSuggestChanges()
    {
        int calls = 0;
        var service = new RoutineReadinessService(new(_ => [])
        {
            GetDefaultDevice = _ => new() { Id = "mic", Name = "Microphone" },
            GetMuteBlockReason = (_, _) => "Blocked",
            Simulation = new() { GetLevel = (_, _) => { calls++; return new(65m, false); } },
        }, new FakeRoutineProcessSnapshotProvider());
        var result = await service.CheckAsync(new() { InputMuteAction = RoutineMuteAction.Unmute }, TestContext.Current.CancellationToken);
        Assert.False(result.Ready);
        Assert.Empty(result.Changes);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task RulesUseIndividualSessionVolumesAndReportInactiveAndMissingSessions()
    {
        const string music = @"C:\Apps\PrivateMusic.exe";
        const string silent = @"C:\Apps\Silent.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music));
        processes.CaptureAllSnapshots.Add(new(43, silent));
        int reads = 0;
        var service = new RoutineReadinessService(new(_ => [])
        {
            Simulation = new()
            {
                GetSessions = (_, _) =>
                {
                    reads++;
                    return [new(42, "one", 80m, true), new(42, "two", 40m, false)];
                },
            },
        }, processes);
        AudioRoutine routine = new()
        {
            AppAudioRules =
            [
                new() { AppPath = music, VolumePercent = 75m, Duck = true, FadeMilliseconds = 300 },
                new() { AppPath = silent, MuteAction = RoutineMuteAction.Mute },
                new() { AppPath = @"C:\Apps\Stopped.exe", VolumePercent = 50m },
            ],
        };
        var results = await service.CheckAllAsync([routine, routine.Clone()], TestContext.Current.CancellationToken);

        Assert.Equal(1, reads);
        foreach (var (_, result) in results)
        {
            Assert.Collection(result.Changes,
                first => { Assert.Equal(20m, first.After); Assert.Equal(300, first.FadeMilliseconds); },
                second => Assert.Equal(10m, second.After),
                waiting => Assert.Equal("waiting", waiting.Status),
                skipped => Assert.Equal("skipped", skipped.Status));
            Assert.DoesNotContain("PrivateMusic", CliOutputFormatter.FormatRoutineCheck(routine, result, true, true), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task InaccessibleProcessOrSessionIsNotReportedAsStopped()
    {
        const string music = @"C:\Apps\Music.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, music));
        processes.CaptureAllSnapshots.Add(new(43, "", IdentityUnavailable: true));
        var service = new RoutineReadinessService(new(_ => [])
        {
            Simulation = new() { GetSessions = (_, _) => throw new IOException("Private session") },
        }, processes);
        var result = await service.CheckAsync(new()
        {
            AppAudioRules =
            [
                new() { AppPath = music, VolumePercent = 75m },
                new() { AppPath = @"C:\Apps\Other.exe", VolumePercent = 50m },
            ],
        }, TestContext.Current.CancellationToken);
        Assert.True(result.Ready);
        Assert.Equal(2, result.Changes.Count);
        Assert.All(result.Changes, change => Assert.Equal("unknown", change.Status));
    }

    [Fact]
    public async Task RoutedApplicationReadsTheAppPreferenceAndOnlyTheTargetOutput()
    {
        const string app = @"C:\Apps\PrivateMusic.exe";
        var processes = new FakeRoutineProcessSnapshotProvider();
        processes.CaptureAllSnapshots.Add(new(42, app));
        string? selected = null;
        var service = new RoutineReadinessService(new(_ => [new() { Id = "first", Name = "Private speakers" }, new() { Id = "second", Name = "USB" }])
        {
            Simulation = new()
            {
                GetRoute = (pid, playback) => new(pid == 42 && playback, false, "first"),
                GetSessions = (_, id) => { selected = id; return [new(42, "music", 80m, true)]; },
            },
        }, processes);
        var routine = new AudioRoutine { RouteToApplication = true, TargetAppPath = app, OutputDeviceId = "second", AppVolumePercent = 30m };
        var result = await service.CheckAsync(routine, TestContext.Current.CancellationToken);
        Assert.True(result.Ready);
        Assert.Equal("second", selected);
        Assert.Collection(result.Changes,
            route => { Assert.Equal("Private speakers", route.Before); Assert.Equal("USB", route.After); },
            volume => { Assert.Equal(80m, volume.Before); Assert.Equal(30m, volume.After); });
        Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineCheck(routine, result, false, true), StringComparison.Ordinal);
    }
}
