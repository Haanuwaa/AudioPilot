using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.ViewModels;

public sealed class AppViewModelRoutineAppStartTests
{
    [Fact]
    public void GetAudioPilotStartupTriggeredRoutinesForExecution_ReturnsOnlyEnabledMatchingRoutines()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-2",
                Enabled = false,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            },
            new()
            {
                Id = "routine-3",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Hotkey,
                OutputDeviceId = "out-3",
                OutputDeviceName = "Desk",
            },
            new()
            {
                Id = "routine-4",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputVolumePercent = 35,
            },
            new()
            {
                Id = "blocked",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                OutputVolumePercent = 40,
                Conditions = System.Text.Json.JsonSerializer.Deserialize<RoutineConditions>(
                    """{"Unknown":true}""", SettingsJson.Options)!,
            }
        ];

        List<AudioRoutine> result = AppViewModel.GetAudioPilotStartupTriggeredRoutinesForExecution(routines);

        Assert.Equal(["routine-1", "routine-4"], [.. result.Select(static routine => routine.Id)]);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesExactPathProcess()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Spotify",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(21, @"C:\Apps\Spotify\Spotify.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        RoutineAppStartMatch matched = Assert.Single(result);
        Assert.Equal("routine-1", matched.Routine.Id);
        Assert.Equal(21, matched.ProcessId);
        Assert.Same(watchedRoutines[0], matched.Routine);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_IgnoresNonMatchingProcess()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Spotify",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(21, @"C:\Apps\Discord\Discord.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        Assert.Empty(result);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesMultipleRoutinesForSameExecutable()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            },
            new AudioRoutine
            {
                Id = "routine-2",
                Name = "Mic",
                Enabled = true,
                InputDeviceId = "in-1",
                InputDeviceName = "Studio Mic",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(30, @"C:\Apps\Spotify\Spotify.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        Assert.Equal(["routine-1", "routine-2"], [.. result.Select(static match => match.Routine.Id)]);
        Assert.All(result, static match => Assert.Equal(30, match.ProcessId));
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesPackagedAppByAumid()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Spotify",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(
            21,
            @"C:\Windows\System32\ApplicationFrameHost.exe",
            1,
            "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        RoutineAppStartMatch matched = Assert.Single(result);
        Assert.Equal("routine-1", matched.Routine.Id);
        Assert.Equal(21, matched.ProcessId);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesPackagedAppByWindowsAppsExecutablePath_WhenAumidIsUnavailable()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Notepad",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(
            21,
            @"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2512.29.0_x64__8wekyb3d8bbwe\Notepad\Notepad.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        RoutineAppStartMatch matched = Assert.Single(result);
        Assert.Equal("routine-1", matched.Routine.Id);
        Assert.Equal(21, matched.ProcessId);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesSteamWebHelper_WhenTargetIsSteamExe()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Steam",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Program Files (x86)\Steam\steam.exe",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(
            6672,
            @"C:\Program Files (x86)\Steam\bin\cef\cef.win7x64\steamwebhelper.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        RoutineAppStartMatch matched = Assert.Single(result);
        Assert.Equal("routine-1", matched.Routine.Id);
        Assert.Equal(6672, matched.ProcessId);
    }

    [Fact]
    public void EvaluateRoutineAppStartMatchesForProcess_MatchesSquirrelAppExe_WhenTargetIsUpdateExe()
    {
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Discord",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Users\ExampleUser\AppData\Local\Discord\Update.exe",
            }
        ];
        var snapshot = new RoutineProcessSnapshot(
            3528,
            @"C:\Users\ExampleUser\AppData\Local\Discord\app-1.0.9236\Discord.exe");

        IReadOnlyList<RoutineAppStartMatch> result = RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(watchedRoutines, snapshot);

        RoutineAppStartMatch matched = Assert.Single(result);
        Assert.Equal("routine-1", matched.Routine.Id);
        Assert.Equal(3528, matched.ProcessId);
    }

    [Fact]
    public void ShouldCaptureProcessSnapshotsForStartedMatches_ReturnsFalse_WhenNoPerAppRoutingMatches()
    {
        List<RoutineAppStartMatch> matches =
        [
            new(
                new AudioRoutine
                {
                    Id = "routine-1",
                    Enabled = true,
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                    OutputDeviceId = "out-1",
                    RouteToApplication = false,
                },
                100)
        ];

        bool result = RoutineApplicationRouting.ShouldCaptureProcessSnapshotsForStartedMatches(matches, activeLeaseCount: 1);

        Assert.False(result);
    }

    [Fact]
    public void ShouldCaptureProcessSnapshotsForStartedMatches_ReturnsFalse_WhenPerAppRoutingMatchesExistButNoActiveLeases()
    {
        List<RoutineAppStartMatch> matches =
        [
            new(
                new AudioRoutine
                {
                    Id = "routine-1",
                    Enabled = true,
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                    OutputDeviceId = "out-1",
                    RouteToApplication = true,
                },
                100)
        ];

        bool result = RoutineApplicationRouting.ShouldCaptureProcessSnapshotsForStartedMatches(matches, activeLeaseCount: 0);

        Assert.False(result);
    }

    [Fact]
    public void ShouldCaptureProcessSnapshotsForStartedMatches_ReturnsTrue_WhenPerAppRoutingMatchesExistAndActiveLeasesRemain()
    {
        List<RoutineAppStartMatch> matches =
        [
            new(
                new AudioRoutine
                {
                    Id = "routine-1",
                    Enabled = true,
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                    OutputDeviceId = "out-1",
                    RouteToApplication = true,
                },
                100)
        ];

        bool result = RoutineApplicationRouting.ShouldCaptureProcessSnapshotsForStartedMatches(matches, activeLeaseCount: 1);

        Assert.True(result);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(0, 1, true)]
    [InlineData(2, 3, true)]
    public void ShouldCaptureProcessSnapshotsForStoppedProcess_ReturnsExpectedValue(
        int activeLeaseCount,
        int activeAppStartStatefulSessionCount,
        bool expected)
    {
        bool result = RoutineApplicationRouting.ShouldCaptureProcessSnapshotsForStoppedProcess(activeLeaseCount, activeAppStartStatefulSessionCount);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void CollectRoutineAppOutputCandidateProcessIds_IncludesExactPathDescendantsAndSessionProcesses()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(101, @"C:\Apps\Spotify\Spotify.exe", 100),
            new(102, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
            new(200, @"C:\Apps\Discord\Discord.exe", 1),
        ];
        List<AudioSessionSnapshot> sessionSnapshots =
        [
            new("Spotify", 80f, "Speakers", "Spotify", null, 102),
            new("Discord", 65f, "Headset", "Discord", null, 200),
        ];

        IReadOnlyList<uint> result = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            snapshots,
            sessionSnapshots);

        Assert.Equal([100u, 101u, 102u], result);
    }

    [Fact]
    public void CollectRoutineAppOutputCandidateProcessIds_IncludesPackagedMatchesDescendantsAndSessionProcesses()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(101, @"C:\Windows\System32\WWAHost.exe", 100),
            new(102, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(200, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        ];
        List<AudioSessionSnapshot> sessionSnapshots =
        [
            new("Spotify", 80f, "Speakers", "Spotify", null, 101),
            new("Spotify", 75f, "Speakers", "Spotify", null, 102),
            new("Calculator", 65f, "Speakers", "Calculator", null, 200),
        ];

        IReadOnlyList<uint> result = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
            100,
            "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            snapshots,
            sessionSnapshots);

        Assert.Equal([100u, 101u], result);
    }

    [Fact]
    public void FindRunningRoutineTriggerProcessId_ReturnsLowestMatchingProcessId()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
        };
        List<RoutineProcessSnapshot> snapshots =
        [
            new(205, @"C:\Apps\Discord\Discord.exe", 1),
            new(120, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(140, @"C:\Apps\Spotify\Spotify.exe", 1),
        ];

        int? result = RoutineApplicationRouting.FindRunningRoutineTriggerProcessId(routine, snapshots);

        Assert.Equal(120, result);
    }

    [Fact]
    public void FindRunningRoutineTriggerProcessId_ReturnsMatchingPackagedAppProcessId()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
        };
        List<RoutineProcessSnapshot> snapshots =
        [
            new(205, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            new(120, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(140, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
        ];

        int? result = RoutineApplicationRouting.FindRunningRoutineTriggerProcessId(routine, snapshots);

        Assert.Equal(120, result);
    }

    [Fact]
    public void FindRunningRoutineTriggerProcessId_NormalizesFileUriExecutableTarget()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = "file:///C:/Apps/Spotify/Spotify.exe",
        };
        List<RoutineProcessSnapshot> snapshots =
        [
            new(205, @"C:\Apps\Discord\Discord.exe", 1),
            new(120, @"C:\Apps\Spotify\Spotify.exe", 1),
        ];

        int? result = RoutineApplicationRouting.FindRunningRoutineTriggerProcessId(routine, snapshots);

        Assert.Equal(120, result);
    }

    [Fact]
    public void FindRunningProcessIdsForTriggerTarget_ReturnsMatchingPackagedAppProcessIdsInOrder()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(205, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            new(140, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(120, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(300, @"C:\Windows\System32\WWAHost.exe", 120),
        ];

        IReadOnlyList<int> result = RoutineApplicationRouting.FindRunningProcessIdsForTriggerTarget(
            "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            snapshots);

        Assert.Equal([120, 140], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_FindsWindow_WhenSteamWindowTitleAndClassMatchBigPicture()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steam.exe", 1),
            new(140, @"C:\Program Files (x86)\Steam\steamwebhelper.exe", 120),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 140, "Steam Big Picture Mode", "SDL_app"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Equal([(nint)10], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_RejectsWindow_WhenBigPictureTitleUsesUnexpectedClass()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steam.exe", 1),
            new(140, @"C:\Program Files (x86)\Steam\steamwebhelper.exe", 120),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 140, "A Big Picture announcement", "Chrome_WidgetWin_1"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Empty(result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_FindsWindow_WhenSteamHelperWindowMatchesSteamFallbackSignature()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steamui.exe", 1),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 120, "Steam", "CUIEngineWin32"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Equal([(nint)10], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_RejectsWindow_WhenRootSteamWindowOnlyMatchesLegacyFallbackSignature()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steam.exe", 1),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 120, "Steam", "CUIEngineWin32"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Empty(result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_FindsWindow_WhenSteamWindowMatchesSpFallbackSignature()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steamui.exe", 1),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 120, "SP", "SDL_app"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Equal([(nint)10], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_ReturnsMatchingHandles()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steam.exe", 1),
            new(140, @"C:\Program Files (x86)\Steam\steamwebhelper.exe", 120),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 140, "Steam Big Picture Mode", "SDL_app"),
            new((nint)11, 120, "Steam", "Chrome_WidgetWin_1"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Equal([(nint)10], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_ToleratesDuplicateProcessSnapshots()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(140, @"C:\Program Files (x86)\Steam\steamwebhelper.exe", 120),
            new(140, @"C:\Program Files (x86)\Steam\steamwebhelper.exe", 120),
        ];
        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 140, "Steam Big Picture Mode", "SDL_app"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Equal([(nint)10], result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_RejectsWindow_WhenMatchingWindowBelongsToNonSteamProcess()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files\Discord\Discord.exe", 1),
        ];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 120, "Steam Big Picture Mode", "SDL_app"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, trace: null);

        Assert.Empty(result);
    }

    [Fact]
    public void GetSteamBigPictureWindowHandles_EmitsTraceDiagnostics_WhenSteamWindowIsRejected()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(120, @"C:\Program Files (x86)\Steam\steam.exe", 1),
        ];
        List<string> traces = [];

        IReadOnlyList<AudioDeviceHelper.VisibleWindowHandleMetadata> visibleWindows =
        [
            new((nint)10, 120, "Steam", "Chrome_WidgetWin_1"),
        ];

        IReadOnlyList<nint> result = AppViewModel.GetSteamBigPictureWindowHandles(snapshots, visibleWindows, traces.Add);

        Assert.Empty(result);
        Assert.Contains(traces, static trace => trace.Contains("steam-big-picture-window-rejected", StringComparison.Ordinal));
        Assert.Contains(traces, static trace => trace.Contains("processId=id[len=3 hash=", StringComparison.Ordinal));
        Assert.DoesNotContain(traces, static trace => trace.Contains("processId=120", StringComparison.Ordinal));
        Assert.Contains(traces, static trace => trace.Contains("result=inactive", StringComparison.Ordinal));
    }

    [Fact]
    public void GetDeviceChangeTriggeredRoutinesForExecution_OrdersByDisplayOrder_WhenMultipleRoutinesTargetSameFlow()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-2",
                Name = "Speakers Later",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 2,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            },
            new()
            {
                Id = "routine-1",
                Name = "Speakers First",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-3",
                Name = "Disabled",
                Enabled = false,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 3,
                OutputDeviceId = "out-3",
                OutputDeviceName = "Monitor",
            }
        ];

        List<AudioRoutine> result = AppViewModel.GetDeviceChangeTriggeredRoutinesForExecution(routines);

        Assert.Equal(["routine-1", "routine-2"], [.. result.Select(static routine => routine.Id)]);
    }

    [Fact]
    public void GetDeviceChangeTriggeredRoutinesForExecution_FiltersOutDisabledWrongTriggerAndTargetlessRoutines()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "eligible-output",
                Name = "Eligible Output",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "eligible-input",
                Name = "Eligible Input",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 2,
                InputDeviceId = "in-1",
                InputDeviceName = "Mic",
            },
            new()
            {
                Id = "eligible-volume",
                Name = "Eligible Volume",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 3,
                OutputVolumePercent = 40,
            },
            new()
            {
                Id = "disabled",
                Name = "Disabled",
                Enabled = false,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 4,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            },
            new()
            {
                Id = "wrong-trigger",
                Name = "Wrong Trigger",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Hotkey,
                DisplayOrder = 5,
                OutputDeviceId = "out-3",
                OutputDeviceName = "Monitor",
            },
            new()
            {
                Id = "no-targets",
                Name = "No Targets",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 6,
            }
        ];

        List<AudioRoutine> result = AppViewModel.GetDeviceChangeTriggeredRoutinesForExecution(routines);

        Assert.Equal(["eligible-output", "eligible-input", "eligible-volume"], [.. result.Select(static routine => routine.Id)]);
        Assert.All(result, routine => Assert.NotSame(routine, routines.First(candidate => candidate.Id == routine.Id)));
    }

    [Fact]
    public void GetDeviceChangeTriggeredRoutinesForExecution_OrdersByNameWhenDisplayOrderMatches()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-z",
                Name = "Zulu",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 5,
                OutputDeviceId = "out-z",
                OutputDeviceName = "Headset",
            },
            new()
            {
                Id = "routine-a",
                Name = "Alpha",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 5,
                OutputDeviceId = "out-a",
                OutputDeviceName = "Speakers",
            },
            new()
            {
                Id = "routine-m",
                Name = "Mike",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                DisplayOrder = 5,
                InputDeviceId = "in-m",
                InputDeviceName = "Mic",
            }
        ];

        List<AudioRoutine> result = AppViewModel.GetDeviceChangeTriggeredRoutinesForExecution(routines);

        Assert.Equal(["routine-a", "routine-m", "routine-z"], [.. result.Select(static routine => routine.Id)]);
    }

    [Fact]
    public async Task DeactivateRoutineStatefulSessionAsync_RemovesOlderSessionWithoutAffectingLatest()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        var activeSessions = viewModel.GetActiveRoutineStatefulSessionsForTests();
        activeSessions["application-launch:routine-old:100"] = new RoutineStatefulSession(
            "application-launch:routine-old:100",
            "routine-old",
            "Old",
            RoutineTriggerKind.Application,
            activationSequence: 1,
            restorePreviousAudioOnDeactivate: true,
            restoreSnapshot: null,
            rootProcessId: 100);
        activeSessions["application-launch:routine-new:200"] = new RoutineStatefulSession(
            "application-launch:routine-new:200",
            "routine-new",
            "New",
            RoutineTriggerKind.Application,
            activationSequence: 2,
            restorePreviousAudioOnDeactivate: true,
            restoreSnapshot: null,
            rootProcessId: 200);

        await viewModel.DeactivateRoutineStatefulSessionForTestsAsync("application-launch:routine-old:100");

        Assert.DoesNotContain("application-launch:routine-old:100", activeSessions.Keys);
        Assert.Contains("application-launch:routine-new:200", activeSessions.Keys);
    }

    [Fact]
    public async Task DeactivateRoutineStatefulSessionAsync_RemovesLatestSession_WhenRestoreSnapshotIsMissing()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        var activeSessions = viewModel.GetActiveRoutineStatefulSessionsForTests();
        activeSessions["steam-big-picture:routine-steam"] = new RoutineStatefulSession(
            "steam-big-picture:routine-steam",
            "routine-steam",
            "Steam",
            RoutineTriggerKind.SteamBigPicture,
            activationSequence: 4,
            restorePreviousAudioOnDeactivate: true,
            restoreSnapshot: null,
            rootProcessId: null);

        await viewModel.DeactivateRoutineStatefulSessionForTestsAsync("steam-big-picture:routine-steam");

        Assert.Empty(activeSessions);
    }

    [Fact]
    public async Task DeactivateRoutineStatefulSessionAsync_ClearsWaitingForAppAudio_WhenAppExitsBeforeAudioAppears()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var harness = CreateStatefulHarness();
            AppViewModel viewModel = harness.ViewModel;
            viewModel.ApplyRoutinesFromSettings(
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Notepad",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.Application,
                    TriggerAppPath = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers",
                    RouteToApplication = true,
                }
            ]);
            viewModel.SetRoutineLastRunStateForTests("routine-1", RoutineLastRunState.WaitingForApp);
            var activeSessions = viewModel.GetActiveRoutineStatefulSessionsForTests();
            activeSessions["application-launch:routine-1:100"] = new RoutineStatefulSession(
                "application-launch:routine-1:100",
                "routine-1",
                "Notepad",
                RoutineTriggerKind.Application,
                activationSequence: 1,
                restorePreviousAudioOnDeactivate: false,
                restoreSnapshot: null,
                rootProcessId: 100);

            await viewModel.DeactivateRoutineStatefulSessionForTestsAsync("application-launch:routine-1:100");

            AudioRoutine routine = Assert.Single(viewModel.Routines);
            Assert.Equal(RoutineLastRunState.Skipped, routine.LastRunState);
            Assert.Equal("App closed before audio appeared", routine.LastRunDetail);
            Assert.Contains("App closed before audio appeared", routine.LastRunStatusText, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task DeactivateRoutineStatefulSessionAsync_KeepsWaitingForAppAudio_WhenAnotherSameRoutineSessionRemains()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            using var harness = CreateStatefulHarness();
            AppViewModel viewModel = harness.ViewModel;
            viewModel.ApplyRoutinesFromSettings(
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Notepad",
                    Enabled = true,
                    TriggerKind = RoutineTriggerKind.Application,
                    TriggerAppPath = "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App",
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers",
                    RouteToApplication = true,
                }
            ]);
            viewModel.SetRoutineLastRunStateForTests("routine-1", RoutineLastRunState.WaitingForApp);
            var activeSessions = viewModel.GetActiveRoutineStatefulSessionsForTests();
            activeSessions["application-launch:routine-1:100"] = new RoutineStatefulSession(
                "application-launch:routine-1:100",
                "routine-1",
                "Notepad",
                RoutineTriggerKind.Application,
                activationSequence: 1,
                restorePreviousAudioOnDeactivate: false,
                restoreSnapshot: null,
                rootProcessId: 100);
            activeSessions["application-launch:routine-1:200"] = new RoutineStatefulSession(
                "application-launch:routine-1:200",
                "routine-1",
                "Notepad",
                RoutineTriggerKind.Application,
                activationSequence: 2,
                restorePreviousAudioOnDeactivate: false,
                restoreSnapshot: null,
                rootProcessId: 200);

            await viewModel.DeactivateRoutineStatefulSessionForTestsAsync("application-launch:routine-1:100");

            AudioRoutine routine = Assert.Single(viewModel.Routines);
            Assert.Equal(RoutineLastRunState.WaitingForApp, routine.LastRunState);
            Assert.Contains("application-launch:routine-1:200", activeSessions.Keys);
        });
    }

    [Fact]
    public void CompletePendingAppAudioWaitForRemovedLeases_ClearsWaitingForAppAudio_WhenLaunchProcessExitsBeforeAudioAppears()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        viewModel.ApplyRoutinesFromSettings(
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Discord",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                RouteToApplication = true,
            }
        ]);
        viewModel.SetRoutineLastRunStateForTests("routine-1", RoutineLastRunState.WaitingForApp);

        viewModel.CompletePendingAppAudioWaitForRemovedLeasesForTests(
        [
            new RoutineAppOutputLease(
                "routine-1:100",
                "routine-1",
                "Discord",
                100,
                @"C:\Apps\Discord\Discord.exe",
                "out-1",
                "Speakers")
        ]);

        AudioRoutine routine = Assert.Single(viewModel.Routines);
        Assert.Equal(RoutineLastRunState.Skipped, routine.LastRunState);
        Assert.Equal("App closed before audio appeared", routine.LastRunDetail);
        var loc = new LocalizationService("es");
        Assert.Contains(loc["History_AudioEnded"], viewModel.GetRoutineHistory(routine.Id)(loc));
        Assert.Contains(loc["History_AudioEnded"], routine.LastRunPresentation(loc));
    }

    [Fact]
    public void CompletePendingAppAudioWaitForRemovedLeases_KeepsWaiting_WhenAnotherLeaseForRoutineRemains()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        viewModel.ApplyRoutinesFromSettings(
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Discord",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                RouteToApplication = true,
            }
        ]);
        viewModel.SetRoutineLastRunStateForTests("routine-1", RoutineLastRunState.WaitingForApp);
        viewModel.GetActiveRoutineAppOutputLeasesForTests()["routine-1:200"] = new RoutineAppOutputLease(
            "routine-1:200",
            "routine-1",
            "Discord",
            200,
            @"C:\Apps\Discord\Discord.exe",
            "out-1",
            "Speakers");

        viewModel.CompletePendingAppAudioWaitForRemovedLeasesForTests(
        [
            new RoutineAppOutputLease(
                "routine-1:100",
                "routine-1",
                "Discord",
                100,
                @"C:\Apps\Discord\Discord.exe",
                "out-1",
                "Speakers")
        ]);

        AudioRoutine routine = Assert.Single(viewModel.Routines);
        Assert.Equal(RoutineLastRunState.WaitingForApp, routine.LastRunState);
    }

    [Fact]
    public void RegisterRoutineAppOutputLease_WhenSameProcessRerunsDeferred_ClearsCompletedOutputState()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Discord",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            RouteToApplication = true,
        };
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        var lease = new RoutineAppOutputLease(
            "routine-1:28776",
            "routine-1",
            "Discord",
            28776,
            @"C:\Apps\Discord\Discord.exe",
            "out-1",
            "Speakers")
        {
            CompletionOverlayShown = true,
        };
        lease.AppliedOutputProcessIds.UnionWith([28776u, 28800u, 28812u]);
        activeLeases[lease.LeaseKey] = lease;
        viewModel.RecalculateRoutineAppOutputLeasePendingCountsForTests();

        viewModel.RegisterRoutineAppOutputLeaseForTests(
            routine,
            rootProcessId: 28776,
            outputApplied: false,
            inputApplied: false,
            completionOverlayShown: false);

        RoutineAppOutputLease updatedLease = Assert.Single(activeLeases.Values);
        Assert.False(updatedLease.CompletionOverlayShown);
        Assert.Empty(updatedLease.AppliedOutputProcessIds);
    }

    [Fact]
    public void RegisterRoutineAppOutputLease_WhenSameProcessRerunsApplied_ReplacesCompletionState()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Discord",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            RouteToApplication = true,
        };
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        var lease = new RoutineAppOutputLease(
            "routine-1:28776",
            "routine-1",
            "Discord",
            28776,
            @"C:\Apps\Discord\Discord.exe",
            "out-1",
            "Speakers");
        activeLeases[lease.LeaseKey] = lease;
        viewModel.RecalculateRoutineAppOutputLeasePendingCountsForTests();

        viewModel.RegisterRoutineAppOutputLeaseForTests(
            routine,
            rootProcessId: 28776,
            outputApplied: true,
            inputApplied: false,
            completionOverlayShown: true);

        RoutineAppOutputLease updatedLease = Assert.Single(activeLeases.Values);
        Assert.True(updatedLease.CompletionOverlayShown);
        Assert.Equal([28776u], [.. updatedLease.AppliedOutputProcessIds]);
    }

    [Fact]
    public void UpdateRoutineAppStartMonitorState_AcquiresSessionMonitoring_ForPendingLeaseTargets()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        activeLeases["routine-1:100"] = new RoutineAppOutputLease(
            "routine-1:100",
            "routine-1",
            "Spotify",
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            "out-1",
            "Speakers");
        viewModel.RecalculateRoutineAppOutputLeasePendingCountsForTests();

        viewModel.UpdateRoutineAppStartMonitorStateForTests();

        Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
        Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Input));
    }

    [Fact]
    public void UpdateRoutineAppStartMonitorState_ReleasesSessionMonitoring_WhenPendingLeaseWorkCompletes()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        var lease = new RoutineAppOutputLease(
            "routine-1:100",
            "routine-1",
            "Spotify",
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            "out-1",
            "Speakers");
        activeLeases["routine-1:100"] = lease;
        viewModel.RecalculateRoutineAppOutputLeasePendingCountsForTests();

        viewModel.UpdateRoutineAppStartMonitorStateForTests();
        Assert.Equal(1, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));

        lease.AppliedOutputProcessIds.Add(100u);
        viewModel.RecalculateRoutineAppOutputLeasePendingCountsForTests();
        viewModel.UpdateRoutineAppStartMonitorStateForTests();

        Assert.Equal(0, harness.Audio.GetSessionMonitoringConsumerCountForTests(AudioMixerMode.Output));
    }

    [Fact]
    public void MarkRoutineAppOutputLeaseCompleted_PromotesWaitingRoutineToSucceeded()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        viewModel.ApplyRoutinesFromSettings(
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Spotify",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                RouteToApplication = true,
            }
        ]);
        viewModel.SetRoutineLastRunStateForTests("routine-1", RoutineLastRunState.WaitingForApp);

        var lease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Spotify", 100,
            @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers");
        viewModel.GetActiveRoutineAppOutputLeasesForTests()[lease.LeaseKey] = lease;
        viewModel.MarkRoutineAppOutputLeaseCompletedForTests(lease.Clone());
        viewModel.MarkRoutineAppOutputLeaseCompletedForTests(lease.Clone());

        AudioRoutine routine = Assert.Single(viewModel.Routines);
        Assert.Equal(RoutineLastRunState.Succeeded, routine.LastRunState);
        var history = TestPrivateAccess.GetField<Lazy<ExecutionHistoryService>>(viewModel, "_executionHistory").Value;
        Assert.Equal("routine-audio-applied", Assert.Single(history.GetEntries(routineId: routine.Id)).DiagCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PendingAppAudio_CannotEraseFailuresOrReportManualOverridesAsSuccess(bool failed)
    {
        using var harness = CreateStatefulHarness();
        var model = harness.ViewModel;
        model.ApplyRoutinesFromSettings([new() { Id = "one", Name = "Music", OutputVolumePercent = 30 }]);
        var routine = Assert.Single(model.Routines);
        TestPrivateAccess.InvokeNonPublic(model, "UpdateRoutineLastRunState", routine,
            new RoutineExecutionResult(!failed, AwaitingAppCompletion: true));
        var lease = new RoutineAppOutputLease("one:100", "one", "Music", 100, @"C:\Apps\Music.exe", "out", "Headset")
        {
            OutputManuallyOverridden = !failed,
        };
        model.GetActiveRoutineAppOutputLeasesForTests()[lease.LeaseKey] = lease;
        model.MarkRoutineAppOutputLeaseCompletedForTests(lease.Clone());
        Assert.Equal(failed ? RoutineLastRunState.Failed : RoutineLastRunState.Skipped, routine.LastRunState);
        var loc = new LocalizationService("es");
        string history = model.GetRoutineHistory(routine.Id)(loc);
        Assert.Contains(loc[failed ? "History_Empty" : "History_AudioOverridden"], history);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_RemovesLease_WhenRoutineNoLongerWatched()
    {
        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["routine-1:100"] = new("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers")
        };
        List<AudioRoutine> watchedRoutines = [];
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1)
        ];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots);

        Assert.Empty(result);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_UpdatesLeaseAndRetainsAppliedProcesses_WhenStillAlive()
    {
        var lease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers");
        lease.AppliedOutputProcessIds.Add(100u);

        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            [lease.LeaseKey] = lease
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                RouteToApplication = true,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(102, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100)
        ];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots);

        RoutineAppOutputLease updatedLease = Assert.Single(result.Values);
        Assert.Equal("out-2", updatedLease.OutputDeviceId);
        Assert.Equal("Headset", updatedLease.OutputDeviceName);
        Assert.Empty(updatedLease.AppliedOutputProcessIds);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_RetainsNewPendingLease_WhenRootSnapshotIsTemporarilyMissing()
    {
        DateTime nowUtc = new(2026, 6, 28, 12, 0, 0, DateTimeKind.Utc);
        var lease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Discord", 100, @"C:\Apps\Discord\Discord.exe", "out-1", "Speakers")
        {
            CreatedUtc = nowUtc,
        };
        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            [lease.LeaseKey] = lease
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                RouteToApplication = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            }
        ];
        List<RoutineProcessSnapshot> snapshots = [];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots, nowUtc);

        RoutineAppOutputLease retainedLease = Assert.Single(result.Values);
        Assert.Equal(lease.LeaseKey, retainedLease.LeaseKey);
        Assert.Equal(lease.CreatedUtc, retainedLease.CreatedUtc);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_RemovesOldPendingLease_WhenRootSnapshotIsMissing()
    {
        DateTime nowUtc = new(2026, 6, 28, 12, 0, 0, DateTimeKind.Utc);
        var lease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Discord", 100, @"C:\Apps\Discord\Discord.exe", "out-1", "Speakers")
        {
            CreatedUtc = nowUtc - TimeSpan.FromSeconds(10),
        };
        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            [lease.LeaseKey] = lease
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                RouteToApplication = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            }
        ];
        List<RoutineProcessSnapshot> snapshots = [];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots, nowUtc);

        Assert.Empty(result);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_RemovesCompletedLease_WhenRootSnapshotIsMissing()
    {
        var lease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Discord", 100, @"C:\Apps\Discord\Discord.exe", "out-1", "Speakers")
        {
            CreatedUtc = DateTime.UtcNow,
        };
        lease.AppliedOutputProcessIds.Add(100u);
        lease.CompletionOverlayShown = true;
        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            [lease.LeaseKey] = lease
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                RouteToApplication = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            }
        ];
        List<RoutineProcessSnapshot> snapshots = [];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots);

        Assert.Empty(result);
    }

    [Fact]
    public void ReconcileRoutineAppOutputLeases_RetainsMultipleRoots_ForSameRoutine()
    {
        var firstLease = new RoutineAppOutputLease("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers");
        var secondLease = new RoutineAppOutputLease("routine-1:200", "routine-1", "Spotify", 200, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers");

        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            [firstLease.LeaseKey] = firstLease,
            [secondLease.LeaseKey] = secondLease,
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                RouteToApplication = true,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            }
        ];
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(101, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
            new(200, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(201, @"C:\Apps\Spotify\SpotifyPlayer.exe", 200),
        ];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.ReconcileRoutineAppOutputLeases(currentLeases, watchedRoutines, snapshots);

        Assert.Equal(2, result.Count);
        Assert.Contains("routine-1:100", result.Keys);
        Assert.Contains("routine-1:200", result.Keys);
        Assert.All(result.Values, lease => Assert.Equal("out-2", lease.OutputDeviceId));
    }

    [Fact]
    public void SynchronizeRoutineAppOutputLeasesWithWatchedRoutines_KeepsInputOnlyLease()
    {
        Dictionary<string, RoutineAppOutputLease> currentLeases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["routine-1:100"] = new("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "", "", "in-1", "Microphone")
        };
        List<AudioRoutine> watchedRoutines =
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Spotify Mic",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                RouteToApplication = true,
                InputDeviceId = "in-2",
                InputDeviceName = "Studio Mic",
            }
        ];

        Dictionary<string, RoutineAppOutputLease> result = RoutineApplicationRouting.SynchronizeRoutineAppOutputLeasesWithWatchedRoutines(currentLeases, watchedRoutines);

        RoutineAppOutputLease updatedLease = Assert.Single(result.Values);
        Assert.Equal("in-2", updatedLease.InputDeviceId);
        Assert.Equal("Studio Mic", updatedLease.InputDeviceName);
    }

    [Fact]
    public void IsRoutineAppOutputLeaseAlive_ReturnsFalse_WhenOnlyUnrelatedSamePathProcessRemains()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(300, @"C:\Apps\Spotify\Spotify.exe", 1)
        ];

        bool alive = RoutineApplicationRouting.IsRoutineAppOutputLeaseAlive(100, @"C:\Apps\Spotify\Spotify.exe", snapshots);

        Assert.False(alive);
    }

    [Fact]
    public void IsRoutineAppOutputLeaseAlive_ReturnsFalse_WhenRootPidWasReusedByDifferentExecutable()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Discord\Discord.exe", 1),
            new(101, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
        ];

        bool alive = RoutineApplicationRouting.IsRoutineAppOutputLeaseAlive(100, @"C:\Apps\Spotify\Spotify.exe", snapshots);

        Assert.False(alive);
    }

    [Fact]
    public void IsRoutineAppOutputLeaseAlive_ReturnsTrue_WhenPackagedRootAndDescendantRemain()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify"),
            new(101, @"C:\Windows\System32\WWAHost.exe", 100),
            new(200, @"C:\Windows\System32\ApplicationFrameHost.exe", 1, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
        ];

        bool alive = RoutineApplicationRouting.IsRoutineAppOutputLeaseAlive(100, "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", snapshots);

        Assert.True(alive);
    }

    [Fact]
    public void CollectRoutineAppOutputCandidateProcessIds_DoesNotIncludeUnrelatedSiblingRoot()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(101, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
            new(200, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(201, @"C:\Apps\Spotify\SpotifyPlayer.exe", 200),
        ];
        List<AudioSessionSnapshot> sessionSnapshots =
        [
            new("Spotify Root One", 80f, "Speakers", "Spotify", null, 101),
            new("Spotify Root Two", 75f, "Speakers", "Spotify", null, 201),
        ];

        IReadOnlyList<uint> result = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            snapshots,
            sessionSnapshots);

        Assert.Equal([100u, 101u], result);
    }

    [Fact]
    public void CollectRoutineAppOutputCandidateProcessIds_DoesNotIncludeReusedRootProcessTree()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Discord\Discord.exe", 1),
            new(101, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
        ];
        List<AudioSessionSnapshot> sessionSnapshots =
        [
            new("Spotify", 80f, "Speakers", "Spotify", null, 101),
        ];

        IReadOnlyList<uint> result = RoutineApplicationRouting.CollectRoutineAppOutputCandidateProcessIds(
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            snapshots,
            sessionSnapshots);

        Assert.Empty(result);
    }

    [Fact]
    public void CreateRoutineAppStartSnapshotSet_UsesLastSnapshotForDuplicatePid()
    {
        List<RoutineProcessSnapshot> snapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(100, @"C:\Apps\Spotify\SpotifyPlayer.exe", 50),
        ];

        RoutineAppStartSnapshotSet snapshotSet = RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(snapshots);

        Assert.Equal(2, snapshotSet.Snapshots.Count);
        Assert.True(snapshotSet.SnapshotsByPid.TryGetValue(100, out RoutineProcessSnapshot snapshot));
        Assert.Equal(@"C:\Apps\Spotify\SpotifyPlayer.exe", snapshot.ExecutablePath);
        Assert.Equal(50, snapshot.ParentProcessId);
    }

    [Fact]
    public void CalculateTransition_ReturnsStartedAndStoppedProcessIds()
    {
        HashSet<int> previousProcessIds = [10, 20, 30];
        HashSet<int> currentProcessIds = [20, 30, 40, 50];

        ProcessLifecycleMonitorTransition result = PollingProcessLifecycleMonitor.CalculateTransition(previousProcessIds, currentProcessIds);

        Assert.Equal([40, 50], result.StartedProcessIds);
        Assert.Equal([10], result.StoppedProcessIds);
    }

    [Fact]
    public void ShouldSkipRoutineAppStartMatchForExistingLease_ReturnsTrue_ForDescendantOfExistingLease()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
        };
        RoutineAppStartMatch match = new(routine, 101);
        RoutineProcessSnapshot processSnapshot = new(101, @"C:\Apps\Spotify\Spotify.exe", 100);
        List<RoutineAppOutputLease> activeLeases =
        [
            new("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers")
        ];
        List<RoutineProcessSnapshot> processSnapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            processSnapshot,
        ];

        bool result = RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(match, processSnapshot, activeLeases, processSnapshots);

        Assert.True(result);
    }

    [Fact]
    public void ShouldSkipRoutineAppStartMatchForExistingLease_ReturnsFalse_ForSeparateRootOfSameRoutine()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
        };
        RoutineAppStartMatch match = new(routine, 200);
        RoutineProcessSnapshot processSnapshot = new(200, @"C:\Apps\Spotify\Spotify.exe", 1);
        List<RoutineAppOutputLease> activeLeases =
        [
            new("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers")
        ];
        List<RoutineProcessSnapshot> processSnapshots =
        [
            new(100, @"C:\Apps\Spotify\Spotify.exe", 1),
            new(101, @"C:\Apps\Spotify\SpotifyPlayer.exe", 100),
            processSnapshot,
        ];

        bool result = RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(match, processSnapshot, activeLeases, processSnapshots);

        Assert.False(result);
    }

    [Fact]
    public void ShouldSkipRoutineAppStartMatchForExistingLease_ReturnsFalse_WhenLeaseRootPidWasReused()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
        };
        RoutineAppStartMatch match = new(routine, 100);
        RoutineProcessSnapshot processSnapshot = new(100, @"C:\Apps\Spotify\Spotify.exe", 1);
        List<RoutineAppOutputLease> activeLeases =
        [
            new("routine-1:100", "routine-1", "Spotify", 100, @"C:\Apps\Spotify\Spotify.exe", "out-1", "Speakers")
        ];
        List<RoutineProcessSnapshot> processSnapshots =
        [
            new(100, @"C:\Apps\Discord\Discord.exe", 1),
        ];

        bool result = RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(match, processSnapshot, activeLeases, processSnapshots);

        Assert.False(result);
    }

    [Fact]
    public void TryClaimRoutineAppStartMatch_RemovesStaleReusedPidLease_AndAllowsClaim()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        activeLeases["routine-1:100"] = new RoutineAppOutputLease(
            "routine-1:100",
            "routine-1",
            "Spotify",
            100,
            @"C:\Apps\Discord\Discord.exe",
            "out-1",
            "Speakers");

        bool claimed = viewModel.TryClaimRoutineAppStartMatchForTests("routine-1", new RoutineProcessSnapshot(100, @"C:\Apps\Spotify\Spotify.exe", 1));

        Assert.True(claimed);
        Assert.DoesNotContain("routine-1:100", activeLeases.Keys);
    }

    [Fact]
    public void TryClaimRoutineAppStartMatch_ReturnsFalse_WhenMatchingLeaseAlreadyExists()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();
        activeLeases["routine-1:100"] = new RoutineAppOutputLease(
            "routine-1:100",
            "routine-1",
            "Spotify",
            100,
            @"C:\Apps\Spotify\Spotify.exe",
            "out-1",
            "Speakers");

        bool claimed = viewModel.TryClaimRoutineAppStartMatchForTests("routine-1", new RoutineProcessSnapshot(100, @"C:\Apps\Spotify\Spotify.exe", 1));

        Assert.False(claimed);
        Assert.Contains("routine-1:100", activeLeases.Keys);
    }

    [Fact]
    public void ShouldSkipRoutineAppStartMatchForExistingLease_ReturnsFalse_WhenNoActiveLeasesExist()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Enabled = true,
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
        };
        RoutineAppStartMatch match = new(routine, 101);
        RoutineProcessSnapshot processSnapshot = new(101, @"C:\Apps\Spotify\Spotify.exe", 100);

        bool result = RoutineApplicationRouting.ShouldSkipRoutineAppStartMatchForExistingLease(match, processSnapshot, [], []);

        Assert.False(result);
    }

    [Theory]
    [InlineData(1, 10, true)]
    [InlineData(2, 10, false)]
    [InlineData(10, 10, true)]
    [InlineData(11, 10, false)]
    public void ShouldLogEveryNthOccurrence_ReturnsExpectedValue(int occurrence, int every, bool expected)
    {
        bool result = AudioPilot.Services.Audio.AudioDeviceService.ShouldLogEveryNthOccurrence(occurrence, every);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void BuildRoutineExecutionLogContext_IncludesStableExecutionFields()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Desk Speakers",
            TriggerKind = RoutineTriggerKind.Hotkey,
            OutputDeviceId = "out-1",
            RouteToApplication = false,
        };

        string context = AppViewModel.BuildRoutineExecutionLogContext(routine, "hotkey", showOverlay: true, applicationProcessId: null);

        Assert.Contains($"routineId={LogPrivacy.Id("routine-1")}", context);
        Assert.Contains($"routineName={LogPrivacy.Label("Desk Speakers")}", context);
        Assert.Contains("source=hotkey", context);
        Assert.Contains("triggerKind=Hotkey", context);
        Assert.Contains("showOverlay=True", context);
        Assert.Contains("applicationProcessId=none", context);
        Assert.Contains("hasOutputTarget=True", context);
        Assert.Contains("hasInputTarget=False", context);
        Assert.Contains("hasOutputVolumeTarget=False", context);
        Assert.Contains("hasInputVolumeTarget=False", context);
    }

    [Fact]
    public void BuildRoutineExecutionLogContext_RedactsApplicationProcessId()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Desk Speakers",
            TriggerKind = RoutineTriggerKind.Hotkey,
            OutputDeviceId = "out-1",
            RouteToApplication = false,
        };
        string context = AppViewModel.BuildRoutineExecutionLogContext(routine, "application-launch", showOverlay: true, applicationProcessId: 321);
        Assert.Contains("applicationProcessId=id[len=3 hash=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("applicationProcessId=321", context, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildRoutineExecutionResultLogContext_IncludesExecutionResultFields()
    {
        var result = new RoutineExecutionResult(
            Success: true,
            Output: new(Succeeded: true, DeviceName: "Desk Speakers", FailureDetail: "Output switch threw InvalidOperationException.", AppRouteApplied: true),
            Input: new(FailureDetail: "Per-app input routing is pending until the application produces audio."),
            Volume: new(OutputSucceeded: true),
            AwaitingAppCompletion: true);

        string context = AppViewModel.BuildRoutineExecutionResultLogContext(result);

        Assert.Contains("success=True", context);
        Assert.Contains("awaitingAppCompletion=True", context);
        Assert.Contains("appOutputApplied=True", context);
        Assert.Contains("appInputApplied=False", context);
        Assert.Contains("outputSucceeded=True", context);
        Assert.Contains("inputSucceeded=none", context);
        Assert.Contains("outputVolumeSucceeded=True", context);
        Assert.Contains("inputVolumeSucceeded=none", context);
        Assert.Contains($"outputDevice={LogPrivacy.Device("Desk Speakers")}", context);
        Assert.Contains("inputDevice=none", context);
        Assert.Contains("outputFailureDetail=Output switch threw InvalidOperationException.", context);
        Assert.Contains("inputFailureDetail=Per-app input routing is pending until the application produces audio.", context);
    }

    [Fact]
    public void BuildRoutineAppOutputLeaseLogContext_IncludesLeaseIdentityAndCounts()
    {
        var lease = new RoutineAppOutputLease(
            "routine-1:123",
            "routine-1",
            "Desk",
            123,
            @"C:\Apps\Spotify\Spotify.exe",
            "out-1",
            "Desk Speakers",
            "in-1",
            "Desk Mic")
        {
            CompletionOverlayShown = true,
        };
        lease.AppliedOutputProcessIds.Add(123);
        lease.AppliedInputProcessIds.Add(456);

        string context = AppViewModel.BuildRoutineAppOutputLeaseLogContext(lease);

        Assert.Contains($"leaseKey={LogPrivacy.Id("routine-1:123")}", context);
        Assert.Contains($"routineId={LogPrivacy.Id("routine-1")}", context);
        Assert.Contains($"routineName={LogPrivacy.Label("Desk")}", context);
        Assert.Contains("rootProcessId=id[len=3 hash=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("rootProcessId=123", context, StringComparison.Ordinal);
        Assert.Contains("hasOutputTarget=True", context);
        Assert.Contains("hasInputTarget=True", context);
        Assert.Contains("completionOverlayShown=True", context);
        Assert.Contains("appliedOutputProcessCount=1", context);
        Assert.Contains("appliedInputProcessCount=1", context);
    }

    [Fact]
    public void BuildRoutineStatefulSessionLogContext_IncludesRestoreDecision()
    {
        var session = new RoutineStatefulSession(
            "application-launch:routine-1:321",
            "routine-1",
            "Desk",
            RoutineTriggerKind.Application,
            activationSequence: 7,
            restorePreviousAudioOnDeactivate: true,
            restoreSnapshot: new RoutineAudioRestoreSnapshot("out-1", "Desk Speakers", "in-1", "Desk Mic"),
            rootProcessId: 321);

        string context = AppViewModel.BuildRoutineStatefulSessionLogContext(session, shouldRestore: true);

        Assert.Contains($"sessionKey={LogPrivacy.Session("application-launch:routine-1:321")}", context);
        Assert.Contains($"routineId={LogPrivacy.Id("routine-1")}", context);
        Assert.Contains($"routineName={LogPrivacy.Label("Desk")}", context);
        Assert.Contains("triggerKind=Application", context);
        Assert.Contains("activationSequence=7", context);
        Assert.Contains("rootProcessId=id[len=3 hash=", context, StringComparison.Ordinal);
        Assert.DoesNotContain("rootProcessId=321", context, StringComparison.Ordinal);
        Assert.Contains("restorePreviousAudioOnDeactivate=True", context);
        Assert.Contains("shouldRestore=True", context);
        Assert.Contains("hasRestoreSnapshot=True", context);
    }

    [Fact]
    public void BuildRoutineRestoreSnapshotLogContext_IncludesHashedSnapshotFields()
    {
        var snapshot = new RoutineAudioRestoreSnapshot(
            "out-1",
            "Desk Speakers",
            "in-1",
            "Desk Mic");

        string context = AppViewModel.BuildRoutineRestoreSnapshotLogContext(snapshot);

        Assert.Contains("hasOutputSnapshot=True", context);
        Assert.Contains($"outputDeviceId={LogPrivacy.Id("out-1")}", context);
        Assert.Contains($"outputDevice={LogPrivacy.Device("Desk Speakers")}", context);
        Assert.Contains("hasInputSnapshot=True", context);
        Assert.Contains($"inputDeviceId={LogPrivacy.Id("in-1")}", context);
        Assert.Contains($"inputDevice={LogPrivacy.Device("Desk Mic")}", context);
    }

    [Fact]
    public void LogRoutineAppStartMatchSkipped_IncludesCorrelatedOperationId()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppViewModelRoutineAppStartTests), "routine-app-start-skip.log", LogLevel.Info);
        using var harness = AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(Dispatcher.CurrentDispatcher, loggerScope.Logger);
        var match = new RoutineAppStartMatch(
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Desk Speakers",
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            },
            321);

        harness.ViewModel.LogRoutineAppStartMatchSkippedForTests(match, "claim-unavailable", "app-start-routine:321:abc");

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains("routine-application-trigger-match-skipped", logText, StringComparison.Ordinal);
        Assert.Contains("opId=app-start-routine:321:abc", logText, StringComparison.Ordinal);
        Assert.Contains("processId=id[len=3 hash=", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("processId=321", logText, StringComparison.Ordinal);
        Assert.Contains("applicationProcessId=id[len=3 hash=", logText, StringComparison.Ordinal);
        Assert.Contains($"routineId={LogPrivacy.Id("routine-1")}", logText, StringComparison.Ordinal);
        Assert.Contains($"routineName={LogPrivacy.Label("Desk")}", logText, StringComparison.Ordinal);
        Assert.DoesNotContain(AppConstants.Audio.LogEvents.ViewModel.App.RoutineApplicationTriggerBatch, logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyRoutineAppOutputLeasesAsync_WhenLiveLeasesAreAlreadyComplete_DoesNotAcquireSessionSnapshots()
    {
        using var harness = AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(
            Dispatcher.CurrentDispatcher,
            audioSessionServiceFactory: static _ => new AudioSessionService(new ThrowingAudioDeviceEnumerator()));
        AppViewModel viewModel = harness.ViewModel;
        string currentExecutablePath = Environment.ProcessPath!;
        int currentProcessId = Environment.ProcessId;
        Dictionary<string, RoutineAppOutputLease> activeLeases = viewModel.GetActiveRoutineAppOutputLeasesForTests();

        var lease = new RoutineAppOutputLease(
            $"routine-1:{currentProcessId}",
            "routine-1",
            "Current Process",
            currentProcessId,
            currentExecutablePath,
            "out-1",
            "Speakers");
        lease.AppliedOutputProcessIds.Add((uint)currentProcessId);
        activeLeases[lease.LeaseKey] = lease;

        viewModel.SetAppStartTriggeredRoutinesForTests(
        [
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Current Process",
                Enabled = true,
                UsesApplicationTrigger = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = currentExecutablePath,
                RouteToApplication = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            }
        ]);

        await viewModel.ApplyRoutineAppOutputLeasesForTestsAsync("app-start-lease-refresh:test", 1, CancellationToken.None);

        RoutineAppOutputLease refreshedLease = Assert.Single(activeLeases.Values);
        Assert.Equal(lease.LeaseKey, refreshedLease.LeaseKey);
        Assert.Equal([(uint)currentProcessId], [.. refreshedLease.AppliedOutputProcessIds]);
    }

    [Fact]
    public async Task SingleActiveRoutine_SkipsExistingAndJustAppliedSessionsWithoutPendingLeases()
    {
        using var harness = CreateStatefulHarness();
        var model = harness.ViewModel;
        var routine = new AudioRoutine
        {
            Id = "active",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Apps\Game.exe",
            AppAudioRules = [
                new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 25m },
                new() { AppPath = @"C:\Apps\Player.exe", VolumePercent = 30m },
            ],
        };
        var session = AudioPilot.Coordinators.AppRoutineStatefulCoordinator.CreateSession(routine, 100, 1, null);
        model.GetActiveRoutineStatefulSessionsForTests()[session.SessionKey] = session;
        session.RecordAppliedAppAudioRuleSessionKeys(["existing"]);
        List<(bool Existing, bool New)> observed = [];
        await model.ApplyActiveStatefulAppAudioRulesAsync("refresh", [session], pendingLeases: [],
            applyRuleOverride: (_, _, _, _, _, skip) =>
            {
                observed.Add((skip("EXISTING"), skip("new")));
                return new RoutineAppAudioApplicationResult(true, Applied: true, AppliedSessionKeys: ["new"]);
            }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal([(true, false), (true, true)], observed);
    }

    [Fact]
    public async Task ApplyActiveStatefulAppAudioRulesAsync_DeduplicatesOrSiblings_AppliesNewestFirst_AndRollsBackOnCompletedRestoration()
    {
        using var harness = CreateStatefulHarness();
        AppViewModel viewModel = harness.ViewModel;

        var olderRestoration = new RoutineAudioRestoration([], AudioPilot.Logging.Logger.Instance);
        var newerRestoration = new RoutineAudioRestoration([], AudioPilot.Logging.Logger.Instance);
        var olderRoutine = new AudioRoutine
        {
            Id = "older",
            Name = "Older",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Apps\GameA.exe",
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m }],
        };
        var newerRoutine = new AudioRoutine
        {
            Id = "newer",
            Name = "Newer",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Apps\GameB.exe",
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 50m }],
        };

        var sharedTracker = new RoutineAppAudioRuleSessionTracker();
        RoutineStatefulSession olderSession = AudioPilot.Coordinators.AppRoutineStatefulCoordinator.CreateSession(
            olderRoutine, 100, activationSequence: 1,
            new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: olderRestoration));
        RoutineStatefulSession newerSiblingA = AudioPilot.Coordinators.AppRoutineStatefulCoordinator.CreateSession(
            newerRoutine, 200, activationSequence: 2,
            new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: newerRestoration),
            appAudioRuleTracker: sharedTracker);
        RoutineStatefulSession newerSiblingB = AudioPilot.Coordinators.AppRoutineStatefulCoordinator.CreateSession(
            newerRoutine, 201, activationSequence: 2,
            new RoutineAudioRestoreSnapshot("", "", "", "", AudioRestoration: newerRestoration),
            appAudioRuleTracker: sharedTracker);

        Dictionary<string, RoutineStatefulSession> activeSessions = viewModel.GetActiveRoutineStatefulSessionsForTests();
        activeSessions[olderSession.SessionKey] = olderSession;
        activeSessions[newerSiblingA.SessionKey] = newerSiblingA;
        activeSessions[newerSiblingB.SessionKey] = newerSiblingB;

        List<decimal?> attemptedVolumes = [];
        List<RecordingAppRuleChange> createdChanges = [];
        RoutineAppAudioClaims claimed = new();
        await viewModel.ApplyActiveStatefulAppAudioRulesAsync(
            "test-op",
            ruleClaims: claimed,
            applyRuleOverride: (_, volumePercent, _, _, _, skipSession) =>
            {
                attemptedVolumes.Add(volumePercent);
                if (skipSession("spotify-1"))
                {
                    return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true);
                }

                var change = new RecordingAppRuleChange();
                createdChanges.Add(change);
                return new RoutineAppAudioApplicationResult(
                    true,
                    Applied: true,
                    Changed: true,
                    Change: change,
                    AppliedSessionKeys: ["spotify-1"]);
            },
            cancellationToken: TestContext.Current.CancellationToken);

        // Newest activation runs first (50%) once (OR siblings deduplicated); older activation (20%) sees spotify-1 in skipSessionKeys and skips.
        Assert.Equal([50m, 20m], attemptedVolumes);
        RecordingAppRuleChange appliedChange = Assert.Single(createdChanges);
        Assert.True(claimed.Contains("SPOTIFY-1", newerThan: 1));
        Assert.False(claimed.Contains("spotify-1", newerThan: 2));
        Assert.Contains("spotify-1", newerSiblingA.SnapshotAppliedAppAudioRuleSessionKeys());
        Assert.Contains("spotify-1", newerSiblingB.SnapshotAppliedAppAudioRuleSessionKeys());
        Assert.DoesNotContain("spotify-1", olderSession.SnapshotAppliedAppAudioRuleSessionKeys());

        // On refresh neither the winner nor an older activation may overwrite a manual adjustment.
        olderSession.RecordAppliedAppAudioRuleSessionKeys(["older-only"]);
        List<decimal?> skippedVolumes = [];
        List<decimal?> olderKeyVisibleTo = [];
        RoutineAppAudioClaims refreshed = new();
        await viewModel.ApplyActiveStatefulAppAudioRulesAsync(
            "test-op-refresh",
            ruleClaims: refreshed,
            applyRuleOverride: (_, volumePercent, _, _, _, skipSession) =>
            {
                if (skipSession("spotify-1")) skippedVolumes.Add(volumePercent);
                if (skipSession("older-only")) olderKeyVisibleTo.Add(volumePercent);
                return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true);
            },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal([50m, 20m], skippedVolumes);
        Assert.Equal([20m], olderKeyVisibleTo);
        Assert.True(refreshed.Contains("older-only", newerThan: 0));
        Assert.False(refreshed.Contains("older-only", newerThan: 1));
        Assert.DoesNotContain("older-only", newerSiblingA.SnapshotAppliedAppAudioRuleSessionKeys());
        Assert.True(refreshed.Contains("spotify-1", newerThan: 1));

        // Complete newerRestoration (simulating concurrent restoration close) and verify rollback does NOT record rolled-back key.
        newerRestoration.Complete(restore: true);
        Assert.Equal(1, appliedChange.Restores);

        RecordingAppRuleChange? rolledBackChange = null;
        await viewModel.ApplyActiveStatefulAppAudioRulesAsync(
            "test-op-rollback",
            applyRuleOverride: (_, volumePercent, _, _, _, skipSession) =>
            {
                if (volumePercent != 50m || skipSession("spotify-2"))
                {
                    return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true);
                }

                rolledBackChange = new RecordingAppRuleChange();
                return new RoutineAppAudioApplicationResult(
                    true,
                    Applied: true,
                    Changed: true,
                    Change: rolledBackChange,
                    AppliedSessionKeys: ["spotify-2"]);
            },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(rolledBackChange);
        Assert.Equal(1, rolledBackChange!.Restores);
        Assert.Equal(1, rolledBackChange.Disposals);
        Assert.DoesNotContain("spotify-2", newerSiblingA.SnapshotAppliedAppAudioRuleSessionKeys());
    }

    private sealed class RecordingAppRuleChange : IRoutineAudioChange
    {
        internal int Restores;
        internal int Disposals;
        public void Restore(RoutineRestoreReport? report = null) => Restores++;
        public void Dispose() => Disposals++;
    }

    [Fact]
    public void SpeechSessionIsPrivateAcrossMidiWatchAndCliState()
    {
        using var harness = CreateStatefulHarness();
        var vm = harness.ViewModel;
        var sessions = vm.GetActiveRoutineStatefulSessionsForTests();
        sessions["speech"] = new("speech", "private", "SpeechRoutine", RoutineTriggerKind.Application, 1, true, null, 0)
        {
            ActiveTrigger = new()
            {
                ApplicationMode = ApplicationTriggerMode.PlaybackActive,
                Speech = new() { Source = SpeechSource.Microphone },
            },
        };
        var indicator = new MidiIndicator("Desk", 1, 64, MidiIndicatorState.Routine, "private");
        Assert.False(vm.ReadMidiIndicator(indicator));
        Assert.Empty(vm.ActiveWatchRoutines(out var ducking));
        Assert.Empty(ducking);
        sessions["public"] = new("public", "ordinary", "MusicRoutine", RoutineTriggerKind.Application, 2, true, null, 42);
        Assert.True(vm.ReadMidiIndicator(indicator with { RoutineId = "ordinary" }));
        Assert.Equal("ordinary", Assert.Single(vm.ActiveWatchRoutines(out ducking)));
        Assert.Empty(ducking);
        foreach (bool json in new[] { false, true })
        {
            string text = vm.ExplainAudioFromCli(null, json, false).Output!;
            Assert.Contains("MusicRoutine", text);
            Assert.DoesNotContain("SpeechRoutine", text);
        }
    }

    [Fact]
    public void ExplainAudioUsesLiveChildRoutesAndRespectsOverridesActivationAndRedaction()
    {
        using var harness = CreateStatefulHarness();
        var vm = harness.ViewModel;
        var lease = new RoutineAppOutputLease("lease", "music", "Private routine", 99, "Private.exe", "opaque", "Private output")
        {
            AutomaticActivationSequence = 7,
        };
        vm.GetActiveRoutineStatefulSessionsForTests()["session"] = new("session", "music", "Private routine",
            RoutineTriggerKind.Application, 7, true, null, 99)
        { RoutingLease = lease.Clone() };
        vm.GetActiveRoutineAppOutputLeasesForTests()["lease"] = lease;
        lease.AppliedOutputProcessIds.Add(88221);
        lease.AppliedAppAudioProcessIds.Add(88221);
        lease.RestorableAppAudioSnapshots.Add(new(88221, "opaque-session", .8f, .2f, null, null));

        string Query(uint pid, bool redact = false) => vm.ExplainAudioFromCli(pid, true, redact).Output!;
        Assert.Equal("music", Assert.Single(vm.ActiveWatchRoutines(out var ducking)));
        Assert.Empty(ducking);
        string child = Query(88221);
        Assert.Contains("Private output", child);
        Assert.Contains("88221", child);
        Assert.DoesNotContain("opaque", child);
        Assert.DoesNotContain("Private routine", Query(99));
        string redacted = Query(88221, true);
        Assert.DoesNotContain("Private", redacted);
        Assert.DoesNotContain("88221", redacted);
        Assert.DoesNotContain("Private", vm.ExplainAudioFromCli(88221, false, true).Output);
        lease.OutputManuallyOverridden = true;
        Assert.DoesNotContain("Private output", Query(88221));
        Assert.Contains("Private routine", Query(88221));
        lease.AppAudioManuallyOverridden = true;
        Assert.DoesNotContain("Private routine", Query(88221));
        lease.OutputManuallyOverridden = false;
        lease.AutomaticActivationSequence = 8;
        Assert.DoesNotContain("Private routine", Query(88221));
    }

    private static AppViewModelHarnessBuilder.RoutineStatefulHarness CreateStatefulHarness()
    {
        return AppViewModelHarnessBuilder.CreateRoutineStatefulHarness(Dispatcher.CurrentDispatcher);
    }

    private sealed class ThrowingAudioDeviceEnumerator : IAudioDeviceEnumerator
    {
        public MMDeviceCollection GetActivePlaybackDevices() => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");

        public IReadOnlyList<MMDevice> GetPlaybackDevicesById(IReadOnlyCollection<string> deviceIds) => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");

        public MMDevice GetDefaultPlaybackDevice() => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");

        public MMDevice? GetDefaultRecordingDevice() => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");

        public List<MMDevice?> GetAllDefaultPlaybackDevices() => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");

        public List<MMDevice?> GetAllDefaultRecordingDevices() => throw new InvalidOperationException("Session snapshot acquisition should not be reached.");
    }

}
