using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class AppViewModelRoutineConflictHelperTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisjointSchedulesCanStillOverlapThroughASeparateActivityTrigger(bool reverse)
    {
        var morning = new AudioRoutine
        {
            Id = "morning",
            MasterVolumePercent = 20,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0), EndTime = new(9, 0) }]
        };
        var evening = new AudioRoutine
        {
            Id = "evening",
            MasterVolumePercent = 80,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(18, 0), EndTime = new(20, 0) }]
        };
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries([morning, evening]));
        morning.Triggers.Add(new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() });
        if (reverse) morning.Triggers.Reverse();
        var saved = AppViewModelRoutineConflictHelper.BuildConflictSummaries([morning, evening]);
        Assert.Equal(AppViewModelRoutineConflictHelper.OverlapWarning, saved[morning.Id]);
        Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(evening, [morning]));
        Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(morning, [evening]));
    }

    [Theory]
    [InlineData(NetworkTriggerDirection.Connect)]
    [InlineData(NetworkTriggerDirection.Disconnect)]
    [InlineData(NetworkTriggerDirection.Both)]
    public void NetworkConflictWarnings_KeepCaseDistinctNetworksSeparate(NetworkTriggerDirection direction)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            OutputDeviceId = "speakers",
            Triggers = [new() { Kind = RoutineTriggerKind.Network, NetworkName = "Office", NetworkDirection = direction }]
        };
        var second = first.Clone();
        second.Id = "two";
        second.OutputDeviceId = "headphones";
        second.TriggerNetworkName = "office";
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]));
        second.TriggerNetworkName = "Office";
        var summaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second], static () => DateTime.UtcNow, new("es"));
        Assert.Equal(2, summaries.Count);
        Assert.Contains("red «Office»", summaries["one"]);
        Assert.Contains("destinos de salida", summaries["one"]);
        Assert.All(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings([first, second], new("es")),
            warning => Assert.Contains("rutina habilitada", warning));
        Assert.Contains("output targets", AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second])["one"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ConflictsPreserveStableIdCaseButIgnoreEndpointIdCase(bool communications, bool stableIdentity)
    {
        var first = new AudioRoutine { Id = "one", TriggerKind = RoutineTriggerKind.AudioPilotStartup };
        var second = first.Clone(); second.Id = "two";
        if (communications)
        {
            first.CommunicationsOutput = new() { Id = stableIdentity ? "one" : "Endpoint", StableId = stableIdentity ? "Opaque" : null };
            second.CommunicationsOutput = new() { Id = stableIdentity ? "two" : "endpoint", StableId = stableIdentity ? "opaque" : null };
        }
        else
        {
            first.OutputDeviceId = stableIdentity ? "one" : "Endpoint"; first.OutputDeviceStableId = stableIdentity ? "Opaque" : null; first.MasterVolumePercent = 20;
            second.OutputDeviceId = stableIdentity ? "two" : "endpoint"; second.OutputDeviceStableId = stableIdentity ? "opaque" : null; second.MasterVolumePercent = 40;
        }
        var warnings = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]);
        Assert.Equal(communications && !stableIdentity ? 0 : 2, warnings.Count);
        Assert.Equal(!communications && !stableIdentity, warnings.Values.Any(static warning => warning.Contains("different output volume levels", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.Connected)]
    [InlineData(DeviceAvailabilityTransition.Disconnected)]
    public void DifferentOpaqueAvailabilityTargetsDoNotProduceConflicts(DeviceAvailabilityTransition transition)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            TriggerKind = RoutineTriggerKind.DeviceAvailability,
            TriggerDevice = new() { Id = "one", StableId = "Opaque" },
            DeviceTransition = transition,
            MasterVolumePercent = 20
        };
        var second = first.Clone(); second.Id = "two";
        second.TriggerDevice = new() { Id = "two", StableId = "opaque" };
        second.MasterVolumePercent = 40;
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]));
    }

    [Theory]
    [InlineData(NetworkTriggerDirection.Disconnect, true)]
    [InlineData(NetworkTriggerDirection.Both, true)]
    [InlineData(NetworkTriggerDirection.Connect, false)]
    public void DisconnectAnyWarningsIncludeNamedDisconnectionsWithoutMatchingConnections(NetworkTriggerDirection direction, bool conflict)
    {
        var first = new AudioRoutine
        {
            Id = "all",
            TriggerKind = RoutineTriggerKind.Network,
            NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
            MasterVolumePercent = 20
        };
        var second = first.Clone(); second.Id = "specific";
        second.TriggerNetworkName = "Office"; second.NetworkTriggerDirection = direction; second.MasterVolumePercent = 40;
        Assert.Equal(conflict ? 2 : 0, AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]).Count);
    }

    [Theory]
    [InlineData(ApplicationTriggerMode.AppLaunch, 0)]
    [InlineData(ApplicationTriggerMode.ProcessFocus, 0)]
    [InlineData(ApplicationTriggerMode.AppExit, 2)]
    public void ExitConflicts_AreComparedWithOtherExitActions(ApplicationTriggerMode otherMode, int warnings)
    {
        var exit = new AudioRoutine
        {
            Id = "exit",
            MasterVolumePercent = 30,
            TriggerKind = RoutineTriggerKind.Application,
            ApplicationTriggerMode = ApplicationTriggerMode.AppExit,
            TriggerAppPath = @"C:\Apps\Player.exe"
        };
        var other = exit.Clone();
        other.Id = "other";
        other.ApplicationTriggerMode = otherMode;
        other.MasterVolumePercent = 60;
        Assert.Equal(warnings, AppViewModelRoutineConflictHelper.BuildConflictSummaries([exit, other]).Count);
    }

    [Theory]
    [InlineData("Gaming", null, false)]
    [InlineData("OFFICE", null, true)]
    [InlineData("Gaming", "Other", false)]
    [InlineData("Gaming", "office", true)]
    [InlineData("Gaming", "", true)]
    public void FocusConflicts_CompareAllExactTitleAlternatives(string title, string? alternative, bool conflict)
    {
        static RoutineTrigger Focus(string pattern) => new()
        {
            Kind = RoutineTriggerKind.Application,
            ApplicationMode = ApplicationTriggerMode.ProcessFocus,
            AppPath = @"C:\Apps\Browser.exe",
            TitleMatchMode = ApplicationTriggerTitleMatchMode.Exact,
            TitlePattern = pattern,
        };
        var first = new AudioRoutine
        {
            Id = "first",
            OutputDeviceId = "speakers",
            MasterVolumePercent = 20,
            Triggers = [Focus("Office")],
        };
        var second = new AudioRoutine
        {
            Id = "second",
            OutputDeviceId = "headphones",
            MasterVolumePercent = 80,
            Triggers = alternative == null ? [Focus(title)] : [Focus(title), Focus(alternative)],
        };

        AudioRoutine[] routines = [first, second];
        Assert.Equal(conflict ? 2 : 0, AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines).Count);
        var warnings = AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings(routines);
        var peers = AppViewModelRoutineConflictHelper.FindConflictPeers(first, [second]);

        // With the same physical endpoint, differing levels must still be detected even
        // when only the second projection has a matching title.
        second.OutputDeviceId = first.OutputDeviceId;
        var volumePeers = AppViewModelRoutineConflictHelper.FindConflictPeers(second, [first]);
        if (!conflict)
        {
            Assert.Empty(warnings);
            Assert.Empty(peers);
            Assert.Empty(volumePeers);
            return;
        }
        Assert.NotEmpty(warnings);
        var peer = Assert.Single(peers);
        Assert.Contains("Routine_ConflictOutput", peer.ReasonKeys);
        var volumePeer = Assert.Single(volumePeers);
        Assert.Contains("Routine_ConflictOutputVolume", volumePeer.ReasonKeys);
    }

    [Theory]
    [InlineData(RoutineTriggerKind.AudioPilotStartup, false, false)]
    [InlineData(RoutineTriggerKind.AudioPilotStartup, true, true)]
    [InlineData(RoutineTriggerKind.Scheduled, true, false)]
    [InlineData(RoutineTriggerKind.Scheduled, false, true)]
    [InlineData(RoutineTriggerKind.DeviceAvailability, false, false)]
    [InlineData(RoutineTriggerKind.DeviceAvailability, true, true)]
    public void EndpointOnlyActions_WarnForCompetingLevelsOrMute(RoutineTriggerKind trigger, bool microphone, bool mute)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            TriggerKind = trigger,
            ScheduleTimeZoneId = "UTC",
            TriggerDevice = trigger == RoutineTriggerKind.DeviceAvailability ? new() { Id = "dock", Name = "Dock" } : null
        };
        var second = first.Clone();
        second.Id = "two";
        if (mute)
        {
            if (microphone) { first.InputMuteAction = RoutineMuteAction.Mute; second.InputMuteAction = RoutineMuteAction.Unmute; }
            else { first.OutputMuteAction = RoutineMuteAction.Mute; second.OutputMuteAction = RoutineMuteAction.Unmute; }
        }
        else if (microphone) { first.MicVolumePercent = 30; second.MicVolumePercent = 70; }
        else { first.MasterVolumePercent = 30; second.MasterVolumePercent = 70; }
        var summaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]);
        Assert.Equal(2, summaries.Count);
        Assert.All(summaries.Values, text => Assert.Contains($"different {(microphone ? "microphone" : "output")} {(mute ? "mute actions" : "volume levels")}", text));
    }

    [Theory]
    [InlineData("same", false)]
    [InlineData("unchanged", false)]
    [InlineData("disabled", false)]
    [InlineData("no-action", false)]
    [InlineData("different-app-same-endpoint", true)]
    [InlineData("different-app-different-endpoint", false)]
    public void EndpointActionWarnings_RespectAssignmentsAndPhysicalTargets(string variation, bool warning)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
            MasterVolumePercent = 30,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\one.exe",
            OutputDeviceId = "out-one",
            OutputDeviceStableId = "physical-one"
        };
        var second = first.Clone();
        second.Id = "two";
        second.MasterVolumePercent = variation == "same" ? 30 : variation == "unchanged" ? null : 70;
        second.TargetAppPath = @"C:\Apps\two.exe";
        if (variation == "disabled") second.Enabled = false;
        if (variation == "no-action")
        {
            second.OutputDeviceId = string.Empty;
            second.OutputDeviceStableId = null;
            second.MasterVolumePercent = null;
        }
        if (variation == "different-app-same-endpoint") second.OutputDeviceId = "replacement-id";
        if (variation == "different-app-different-endpoint") { second.OutputDeviceId = "out-two"; second.OutputDeviceStableId = "physical-two"; }
        Assert.Equal(warning ? 2 : 0, AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]).Count);
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.Connected, true, true)]
    [InlineData(DeviceAvailabilityTransition.Disconnected, true, false)]
    [InlineData(DeviceAvailabilityTransition.Both, true, true)]
    [InlineData(DeviceAvailabilityTransition.Both, false, false)]
    public void DeviceAvailabilityWarnings_RespectTransitionAndFlow(DeviceAvailabilityTransition transition, bool playback, bool warning)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            TriggerKind = RoutineTriggerKind.DeviceAvailability,
            TriggerDevice = new() { Id = "old", StableId = "dock", Name = "Dock", Playback = true },
            OutputDeviceId = "speakers"
        };
        var second = first.Clone();
        second.Id = "two";
        second.TriggerDevice = first.TriggerDevice with { Id = "replacement", Playback = playback };
        second.DeviceTransition = transition;
        second.OutputDeviceId = "headset";
        Assert.Equal(warning ? 2 : 0, AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]).Count);
    }

    [Fact]
    public void AppRoutesConflictOnlyForTheSameAppAndDirection()
    {
        var first = new AudioRoutine
        {
            Id = "first",
            Triggers = [new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Call.exe" }],
            AppAudioRules = [new() { AppPath = @"C:\Apps\Chat.exe", Output = new() { Id = "headset" } }],
        };
        var other = first.Clone();
        other.Id = "other";
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [other]));
        var rule = other.AppAudioRules![0];
        rule.Output = new() { Id = "speakers" };
        Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [other]));
        rule.Output = null;
        rule.Input = new() { Id = "mic", Playback = false };
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [other]));
    }

    [Theory]
    [InlineData(DeviceChangeScope.Output, DeviceAvailabilityTransition.Both, true)]
    [InlineData(DeviceChangeScope.Input, DeviceAvailabilityTransition.Connected, false)]
    [InlineData(DeviceChangeScope.Any, DeviceAvailabilityTransition.Disconnected, false)]
    [InlineData(DeviceChangeScope.Any, DeviceAvailabilityTransition.Connected, true)]
    public void DeviceFiltersOnlyWarnForOverlappingChanges(DeviceChangeScope scope, DeviceAvailabilityTransition transition, bool warning)
    {
        var first = new AudioRoutine
        {
            Id = "one",
            MasterVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(scope, transition) }]
        };
        var second = new AudioRoutine { Id = "two", MasterVolumePercent = 70 };
        foreach (var trigger in new RoutineTrigger[]
        {
            new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new(DeviceChangeScope.Output, DeviceAvailabilityTransition.Connected) },
            new() { Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { Id = "out" } }
        })
        {
            second.Triggers = [trigger];
            Assert.Equal(warning ? 2 : 0, AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]).Count);
        }
    }

    [Fact]
    public void DeviceAvailabilityWarnings_IncludeGenericDeviceChangeAndIgnoreOwnOrTriggers()
    {
        var first = new AudioRoutine
        {
            Id = "one",
            TriggerKind = RoutineTriggerKind.DeviceAvailability,
            TriggerDevice = new() { Id = "dock", Name = "Dock" },
            MasterVolumePercent = 30
        };
        first.Triggers.Add(new() { Kind = RoutineTriggerKind.DeviceChange });
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries([first]));
        var second = new AudioRoutine { Id = "two", TriggerKind = RoutineTriggerKind.DeviceChange, MasterVolumePercent = 70 };
        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]).Count);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "")]
    public void ScheduledCommunicationsTargets_ReportConflictingRoles(bool playback, string? stableId)
    {
        var left = new AudioRoutine { Id = "one", Enabled = true, TriggerKind = RoutineTriggerKind.Scheduled, ScheduleTimeZoneId = "UTC", ScheduleTime = new TimeOnly(12, 0) };
        var right = left.Clone(); right.Id = "two";
        if (playback)
        {
            left.CommunicationsOutput = new() { Id = "out-one", StableId = stableId };
            right.CommunicationsOutput = new() { Id = "out-two", StableId = stableId };
        }
        else
        {
            left.CommunicationsInput = new() { Id = "in-one", StableId = stableId, Playback = false };
            right.CommunicationsInput = new() { Id = "in-two", StableId = stableId, Playback = false };
        }
        var warnings = AppViewModelRoutineConflictHelper.BuildConflictSummaries([left, right], () => new DateTime(2026, 9, 26, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings.Values, warning => Assert.Contains(playback ? "different output targets" : "different input targets", warning, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RoutineTriggerKind.Application, "same", true)]
    [InlineData(RoutineTriggerKind.Application, "different", false)]
    [InlineData(RoutineTriggerKind.Application, "system", false)]
    [InlineData(RoutineTriggerKind.Scheduled, "same", true)]
    [InlineData(RoutineTriggerKind.Scheduled, "different", false)]
    [InlineData(RoutineTriggerKind.Scheduled, "system", false)]
    public void ConflictWarnings_CompareOnlyRoutinesWithTheSameRoutingScope(RoutineTriggerKind trigger, string scope, bool conflict)
    {
        var left = new AudioRoutine { Id = "one", Enabled = true, TriggerKind = trigger, TriggerAppPath = @"C:\Apps\Trigger.exe", RouteToApplication = true, TargetAppPath = @"C:\Apps\Target.exe", OutputDeviceId = "out-1" };
        var right = left.Clone();
        right.Id = "two";
        right.OutputDeviceId = "out-2";
        if (scope == "different") right.TargetAppPath = @"C:\Apps\Other.exe";
        if (scope == "system") right.RouteToApplication = false;
        var warnings = AppViewModelRoutineConflictHelper.BuildConflictSummaries([left, right], () => new DateTime(2026, 9, 25, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(conflict ? 2 : 0, warnings.Count);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsAppStartRoutines_WhenSameAppTargetsDifferentOutputs()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("different output targets", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("Application trigger for Spotify", result["routine-1"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_DoesNotFlagComplementaryAppStartRoutines()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Mic",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                InputDeviceId = "in-1",
                InputDeviceName = "Microphone",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Empty(result);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsDeviceChangeRoutines_WhenOutputsDiffer()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsAudioPilotStartupRoutines_WhenOutputsDiffer()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("AudioPilot startup", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("different output targets", result["routine-2"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsSteamBigPictureRoutines_WhenOutputsDiffer()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.SteamBigPicture,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.SteamBigPicture,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("Steam Big Picture", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("different output targets", result["routine-2"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsScheduledRoutines_WhenSameTimeAndSameDayOverlap()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("Scheduled conflicts with 1 other enabled routine: different output targets.", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains($"Scheduled time overlap with 1 other enabled routine: {new TimeOnly(9, 0):t} on Monday.", result["routine-1"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsScheduledRoutines_WhenDailyAndSpecificDayOverlap()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Daily",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [],
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Monday",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("Monday", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("Monday", result["routine-2"], StringComparison.Ordinal);
        Assert.DoesNotContain("daily.", result["routine-1"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_DoesNotFlagScheduledRoutines_WhenLocalTimesDifferByTimeZone()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-pacific",
                Name = "Pacific Nine",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                ScheduleTimeZoneId = "Pacific Standard Time",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-eastern",
                Name = "Eastern Nine",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                ScheduleTimeZoneId = "Eastern Standard Time",
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(
            routines,
            () => new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc));

        Assert.Empty(result);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsScheduledRoutines_WhenDifferentLocalTimesOverlapInUtc()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-pacific",
                Name = "Pacific Nine",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(9, 0),
                ScheduleDays = [DayOfWeek.Monday],
                ScheduleTimeZoneId = "Pacific Standard Time",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-eastern",
                Name = "Eastern Noon",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Scheduled,
                ScheduleTime = new TimeOnly(12, 0),
                ScheduleDays = [DayOfWeek.Monday],
                ScheduleTimeZoneId = "Eastern Standard Time",
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(
            routines,
            () => new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(2, result.Count);
        Assert.Contains("Scheduled conflicts with 1 other enabled routine: different output targets.", result["routine-pacific"], StringComparison.Ordinal);
        Assert.Contains($"{new TimeOnly(9, 0):t} on Monday", result["routine-pacific"], StringComparison.Ordinal);
        Assert.Contains($"{new TimeOnly(12, 0):t} on Monday", result["routine-eastern"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsWifiRoutines_WhenSameSsidTargetsDiffer()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Office Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Network,
                TriggerNetworkName = "Office WiFi",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Office Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Network,
                TriggerNetworkName = "Office WiFi",
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("Network connect 'Office WiFi'", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("different output targets", result["routine-2"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsDisconnectAnyNetworkRoutines_WhenTargetsDiffer()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Disconnect Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Network,
                NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Name = "Disconnect Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Network,
                NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("Network disconnect", result["routine-1"], StringComparison.Ordinal);
        Assert.Contains("different output targets", result["routine-2"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_FlagsSystemGlobalCommunicationsConflictAcrossRoutingScopes()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-system",
                Name = "System Routine",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                CommunicationsOutput = new() { Id = "comm-1", Name = "Headset", Playback = true },
            },
            new()
            {
                Id = "routine-per-app",
                Name = "Per-App Routine",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                RouteToApplication = true,
                TargetAppPath = @"C:\Apps\Spotify.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                CommunicationsOutput = new() { Id = "comm-2", Name = "Desk DAC", Playback = true },
            }
        ];

        IReadOnlyDictionary<string, string> result = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);

        Assert.Equal(2, result.Count);
        Assert.Contains("different output targets", result["routine-system"], StringComparison.Ordinal);
        Assert.Contains("different output targets", result["routine-per-app"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildConflictSummaries_MutuallyExclusiveConditions_SuppressFalseConflictWarnings()
    {
        List<AudioRoutine> networkDisjoint =
        [
            new()
            {
                Id = "r-office",
                Name = "Office",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Office Dock",
                Conditions = new RoutineConditions
                {
                    ConnectedNetwork = "CorpWiFi",
                    NetworkMustBeConnected = true,
                },
            },
            new()
            {
                Id = "r-away",
                Name = "Away",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Laptop Speakers",
                Conditions = new RoutineConditions
                {
                    ConnectedNetwork = "CorpWiFi",
                    NetworkMustBeConnected = false,
                },
            },
        ];

        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries(networkDisjoint));

        List<AudioRoutine> timeWindowDisjoint =
        [
            new()
            {
                Id = "r-day",
                Name = "Day",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(9, 0),
                        End = new TimeOnly(17, 0),
                        Days = [DayOfWeek.Monday],
                        TimeZoneId = "UTC",
                    },
                },
            },
            new()
            {
                Id = "r-night",
                Name = "Night",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headphones",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(22, 0),
                        End = new TimeOnly(6, 0),
                        Days = [DayOfWeek.Monday],
                        TimeZoneId = "UTC",
                    },
                },
            },
        ];

        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries(timeWindowDisjoint));

        List<AudioRoutine> timeWindowOverlapping =
        [
            timeWindowDisjoint[0],
            new()
            {
                Id = "r-afternoon",
                Name = "Afternoon",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headphones",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(16, 0),
                        End = new TimeOnly(20, 0),
                        Days = [DayOfWeek.Monday],
                        TimeZoneId = "UTC",
                    },
                },
            },
        ];

        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries(timeWindowOverlapping).Count);
    }

    [Fact]
    public void BuildConflictSummaries_MixedStableAndLegacyDeviceIdsAndEqualStartEndTimeWindows_DoNotSuppressRealConflicts()
    {
        List<AudioRoutine> mixedIds =
        [
            new()
            {
                Id = "r-1",
                Name = "R1",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                Conditions = new RoutineConditions
                {
                    Device = new RoutineDeviceReference { Id = "legacy-id", Name = "Speakers", Playback = true },
                    DeviceMustBeDefault = true,
                },
            },
            new()
            {
                Id = "r-2",
                Name = "R2",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
                Conditions = new RoutineConditions
                {
                    Device = new RoutineDeviceReference { Id = "", StableId = "stable-id", Name = "Speakers", Playback = true },
                    DeviceMustBeDefault = true,
                },
            },
        ];

        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries(mixedIds).Count);

        List<AudioRoutine> fullDayViaEqualStartEnd =
        [
            new()
            {
                Id = "r-full",
                Name = "FullDay",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(9, 0),
                        End = new TimeOnly(9, 0),
                        Days = [DayOfWeek.Monday],
                        TimeZoneId = "UTC",
                    },
                },
            },
            new()
            {
                Id = "r-evening",
                Name = "Evening",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(18, 0),
                        End = new TimeOnly(20, 0),
                        Days = [DayOfWeek.Monday],
                        TimeZoneId = "UTC",
                    },
                },
            },
        ];

        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries(fullDayViaEqualStartEnd).Count);

        List<AudioRoutine> overnightEqualStartEndNextDay =
        [
            fullDayViaEqualStartEnd[0],
            new()
            {
                Id = "r-tuesday-early",
                Name = "TuesdayEarly",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
                Conditions = new RoutineConditions
                {
                    TimeWindow = new RoutineTimeWindow
                    {
                        Start = new TimeOnly(2, 0),
                        End = new TimeOnly(4, 0),
                        Days = [DayOfWeek.Tuesday],
                        TimeZoneId = "UTC",
                    },
                },
            },
        ];

        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries(overnightEqualStartEndNextDay).Count);
    }

    [Fact]
    public void StatefulDraftWarnsAboutConcurrentChangesWithoutAddingASavePrompt()
    {
        var call = new AudioRoutine
        {
            Id = "call",
            Name = "Call",
            MasterVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Call.exe", ApplicationMode = ApplicationTriggerMode.CaptureActive }],
            RestorePreviousAudioOnDeactivate = true
        };
        var game = new AudioRoutine { Id = "game", Name = "Game", MasterVolumePercent = 80, TriggerKind = RoutineTriggerKind.SteamBigPicture };
        var disabled = game.Clone();
        disabled.Id = "off";
        disabled.Enabled = false;

        AudioRoutine[] routines = [call, game, disabled];
        var warnings = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);
        Assert.Equal(2, warnings.Count);
        Assert.Equal(AppViewModelRoutineConflictHelper.OverlapWarning, warnings[call.Id]);
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings(routines));
        var peer = Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(call.Clone(), routines));
        Assert.Same(game, peer.Routine);
        Assert.Contains("Routine_ConflictOutputVolume", peer.ReasonKeys);

        call.Conditions = new() { ConnectedNetwork = "Office", NetworkMustBeConnected = true };
        game.Conditions = new() { ConnectedNetwork = "Office", NetworkMustBeConnected = false };
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(call, routines));
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines));
    }

    [Fact]
    public void EqualReductionsCanCompoundButIdenticalAbsoluteLevelsAndExclusiveForegroundTriggersDoNotConflict()
    {
        var call = new AudioRoutine
        {
            Id = "call",
            AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", VolumePercent = 50, Duck = true }],
            Triggers = [new() { Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Call.exe", ApplicationMode = ApplicationTriggerMode.CaptureActive }]
        };
        var game = call.Clone();
        game.Id = "game";
        game.TriggerAppPath = @"C:\Apps\Game.exe";
        game.ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus;
        var peer = Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(call, [game]));
        Assert.Contains("Routine_ConflictDuck", peer.ReasonKeys);

        game.TriggerAppPath = call.TriggerAppPath;
        Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(call, [game]));
        game.TriggerAppPath = @"C:\Apps\Game.exe";
        call.ApplicationTriggerMode = ApplicationTriggerMode.ProcessFocus;
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(call, [game]));
        call.ApplicationTriggerMode = ApplicationTriggerMode.CaptureActive;
        call.AppAudioRules![0].Duck = game.AppAudioRules![0].Duck = false;
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(call, [game]));
    }

    [Theory]
    [InlineData(50, 50, true, true)]
    [InlineData(100, 0, false, false)]
    [InlineData(0, 40, false, false)]
    [InlineData(100, 100, true, false)]
    public void OneShotReductionsReflectTheirActualEffect(int reduction, int level, bool secondDucks, bool stacks)
    {
        var first = new AudioRoutine
        {
            Id = "first",
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", VolumePercent = reduction, Duck = true }],
        };
        var second = first.Clone();
        second.Id = "second";
        var rule = Assert.Single(second.AppAudioRules!);
        rule.VolumePercent = level;
        rule.Duck = secondDucks;

        Assert.Empty(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings([first, second]));
        var saved = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]);
        var peers = AppViewModelRoutineConflictHelper.FindConflictPeers(first, [first, second]);
        if (stacks)
        {
            Assert.Equal(AppViewModelRoutineConflictHelper.OverlapWarning, saved[first.Id]);
            Assert.Equal(AppViewModelRoutineConflictHelper.OverlapWarning, saved[second.Id]);
            Assert.Contains("Routine_ConflictDuck", Assert.Single(peers).ReasonKeys);
        }
        else
        {
            Assert.Empty(saved);
            Assert.Empty(peers);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MonitoringUsesDefaultMicrophoneOnlyWhenRoutingToAnApplication(bool routeToApp)
    {
        var first = new AudioRoutine
        {
            Id = "first",
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
            InputDeviceId = "mic-a",
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
            RouteToApplication = routeToApp,
            TargetAppPath = routeToApp ? @"C:\Apps\Call.exe" : "",
        };
        var second = new AudioRoutine
        {
            Id = "second",
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
            InputDeviceId = "mic-b",
            InputMonitoringAction = RoutineInputMonitoringAction.Disable,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Game.exe",
        };
        var peers = AppViewModelRoutineConflictHelper.FindConflictPeers(first, [second]);
        if (routeToApp)
            Assert.Contains("Routine_ConflictMonitoring", Assert.Single(peers).ReasonKeys);
        else
            Assert.Empty(peers);
    }

    [Fact]
    public void ScheduledReductionsCanStackAcrossDifferentRoutingScopes()
    {
        var first = new AudioRoutine
        {
            Id = "first",
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(9, 0),
            OutputDeviceId = "speakers",
            AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", VolumePercent = 30, Duck = true }],
        };
        var second = first.Clone();
        second.Id = "second";
        second.RouteToApplication = true;
        second.TargetAppPath = @"C:\Apps\Other.exe";
        var peer = Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [second]));
        Assert.Contains("Routine_ConflictDuck", peer.ReasonKeys);
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings([first, second]));
    }

    [Fact]
    public void SchedulePreviewKeepsEachExpandedTriggerSeparateWhenCompositeKeysCoincide()
    {
        var first = new AudioRoutine
        {
            Id = "first",
            MasterVolumePercent = 10,
            Triggers = [new() { Id = "one/two", Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(9, 0), TimeZoneId = "UTC" }]
        };
        var second = new AudioRoutine
        {
            Id = "first/one",
            MasterVolumePercent = 50,
            Triggers = [new() { Id = "two", Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(10, 0), TimeZoneId = "UTC" }]
        };
        Assert.Empty(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [second]));
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]));

        second.ScheduleTime = first.ScheduleTime;
        var peer = Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(first, [second]));
        Assert.Contains("Routine_ConflictSchedule", peer.ReasonKeys);
        Assert.Contains("Routine_ConflictOutputVolume", peer.ReasonKeys);
    }

    [Fact]
    public void FocusedComparisonIncludesSecondaryTriggersButIgnoresUnrelatedPairs()
    {
        var draft = new AudioRoutine
        {
            Id = "draft",
            OutputDeviceId = "headphones",
            Triggers = [new() { Kind = RoutineTriggerKind.SessionLock }, new() { Kind = RoutineTriggerKind.AudioPilotStartup }]
        };
        var match = new AudioRoutine { Id = "one", OutputDeviceId = "speakers", TriggerKind = RoutineTriggerKind.AudioPilotStartup };
        var unrelated = new AudioRoutine { Id = "two", OutputDeviceId = "speakers", TriggerKind = RoutineTriggerKind.SessionUnlock };
        var another = new AudioRoutine { Id = "three", OutputDeviceId = "headphones", TriggerKind = RoutineTriggerKind.SessionUnlock };
        var peer = Assert.Single(AppViewModelRoutineConflictHelper.FindConflictPeers(draft, [unrelated, match, another]));
        Assert.Same(match, peer.Routine);
        Assert.Contains("Routine_ConflictOutput", peer.ReasonKeys);
    }
}
