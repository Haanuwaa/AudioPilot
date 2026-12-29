using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineAppAudioRulesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnreadableSessionLevelIsNeverWrittenOrSavedForRestoration(bool duck)
    {
        var invalid = new FakeAppAudioSession(12, "invalid-level", float.NaN, false);
        int writes = 0;
        invalid.AfterWrite = () => writes++;
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [invalid], Logger.Instance, 25,
            RoutineMuteAction.Unchanged, true, "invalid", duck: duck);
        using var owner = result.Change;
        Assert.Equal(0, writes);
        Assert.False(result.Success);
        Assert.Null(owner);
    }

    [Fact]
    public void LowerOnlyChecksEachSessionOnceAndOwnsOnlyChanges()
    {
        var quiet = new FakeAppAudioSession(12, "night-quiet", .12f, false);
        var loud = new FakeAppAudioSession(12, "night-loud", .7f, true);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [quiet, loud], Logger.Instance, 25,
            RoutineMuteAction.Unchanged, true, "night", lowerOnly: true);
        using var owner = result.Change!;
        Assert.True(result.Success && result.Changed);
        Assert.Equal(.12f, quiet.Volume);
        Assert.Equal(.25f, loud.Volume);
        Assert.True(loud.Mute);
        Assert.Equal(2, result.AppliedSessionKeys!.Count);
        Assert.Equal("night-loud", Assert.Single(result.RestorableSnapshots!).SessionInstanceId);

        var overlap = RoutineAppSessionAudioService.ApplyToSessions(() => [quiet, loud], Logger.Instance, 35,
            RoutineMuteAction.Unchanged, true, "second", lowerOnly: true);
        Assert.True(overlap.Success && overlap.Applied);
        Assert.False(overlap.Changed);
        Assert.Null(overlap.Change);

        quiet.Volume = .5f;
        var late = new FakeAppAudioSession(12, "night-new", .6f, false);
        var catchUp = RoutineAppSessionAudioService.ApplyToSessions(() => [quiet, loud, late], Logger.Instance, 25,
            RoutineMuteAction.Unchanged, false, "late", skipSession: result.AppliedSessionKeys.Contains, lowerOnly: true);
        Assert.True(catchUp.Changed);
        Assert.Equal(.25f, late.Volume);
        owner.Restore();
        Assert.Equal(.5f, quiet.Volume);
        Assert.Equal(.7f, loud.Volume);
        Assert.True(loud.Mute);
    }

    [Fact]
    public void LowerOnlySkipsUnknownAudioAndRespectsManualChangeDuringFade()
    {
        var unknown = new FakeAppAudioSession(13, "night-unknown", float.NaN, false);
        var playing = new FakeAppAudioSession(13, "night-fade", .7f, false);
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [unknown, playing], Logger.Instance, 25,
            RoutineMuteAction.Unchanged, true, "night", fadeMilliseconds: 80, ramps: ramps, lowerOnly: true);
        using var change = result.Change!;
        Assert.False(result.Success);
        Assert.True(float.IsNaN(unknown.Volume));
        Assert.Equal("night-fade", Assert.Single(result.RestorableSnapshots!).SessionInstanceId);
        playing.Volume = .08f;
        Assert.True(ramps.Play(TestContext.Current.CancellationToken));
        change.Restore();
        Assert.Equal(.08f, playing.Volume);
    }

    [Fact]
    public void DeviceChangesAreValidatedFingerprintedAndRedacted()
    {
        var rule = new RoutineAppAudioRule
        {
            AppPath = @"C:\Private\PrivateApp.exe",
            Output = new() { Id = "private-id", Name = "Private device", StableId = "Private stable" },
        };
        var routine = new AudioRoutine { AppAudioRules = [rule] };
        var clone = routine.Clone();
        Assert.Equal("Devices", clone.TargetKindBadgeText);
        Assert.Contains("Private device", CliOutputFormatter.FormatRoutineDetails(clone, jsonOutput: false));
        foreach (bool json in new[] { true, false })
            Assert.DoesNotContain("Private", CliOutputFormatter.FormatRoutineDetails(clone, jsonOutput: json, redactOutput: true), StringComparison.OrdinalIgnoreCase);
        rule.RouteOnLaunch = true;
        Assert.True(rule.Normalize().RouteOnLaunch);
        Assert.True(JsonSerializer.Deserialize<RoutineAppAudioRule>(JsonSerializer.Serialize(rule))!.RouteOnLaunch);
        Assert.Contains("also on launch", CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: false, redactOutput: true));
        Assert.Contains("RouteOnLaunch", CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: true, redactOutput: true), StringComparison.OrdinalIgnoreCase);
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [clone]));
        Assert.NotEqual(AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine),
            AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(clone));
        rule.RouteOnLaunch = false;
        rule.Output = rule.Output with { Playback = false };
        Assert.False(RoutineValidator.ValidateAppAudioRules([rule], null).IsValid);
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [clone]));
        Assert.NotEqual(AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine),
            AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(clone));
        rule.Output = new();
        Assert.False(RoutineValidator.ValidateAppAudioRules([rule], null).IsValid);
    }

    [Theory]
    [InlineData(RoutineTriggerKind.SteamBigPicture, true)]
    [InlineData(RoutineTriggerKind.Hotkey, false)]
    public void SettingsLimitLaunchRoutingToStatefulRoutines(RoutineTriggerKind trigger, bool enabled)
    {
        var routine = new AudioRoutine
        {
            Name = "Studio",
            TriggerKind = trigger,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", RouteOnLaunch = true, Output = new() { Id = "out" } }],
        };
        var settings = new Settings { Routines = new() { Items = [routine] } };
        SettingsValidationService.Normalize(settings);
        var normalized = Assert.Single(Assert.Single(settings.Routines.Items).AppAudioRules!);
        Assert.Equal(enabled, normalized.RouteOnLaunch);
        Assert.Equal("out", normalized.Output!.Id);
        Assert.True(routine.AppAudioRules[0].RouteOnLaunch);
    }

    [Fact]
    public void AppAudioRules_SerializeSummarizeCloneAndFingerprintCleanly()
    {
        var routine = new AudioRoutine
        {
            Id = "gaming-mix",
            Name = "Gaming mix",
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = @"C:\Games\valorant.exe",
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m },
                new() { AppPath = @"C:\Apps\Chrome.exe", MuteAction = RoutineMuteAction.Mute },
            ],
        };

        Assert.True(routine.HasAppAudioRules);
        Assert.True(routine.HasAnyAppVolumeRule);
        Assert.True(routine.HasAnyAppMuteRule);
        Assert.True(routine.HasVolumeTarget);
        Assert.True(routine.HasExecutionTarget);
        Assert.Equal("Vol", routine.TargetKindBadgeText);
        Assert.Contains("Spotify: 20%", routine.TargetSummary, StringComparison.Ordinal);
        Assert.Contains("Chrome: Mute", routine.TargetSummary, StringComparison.Ordinal);

        string json = JsonSerializer.Serialize(routine, SettingsJson.Options);
        Assert.Contains("\"AppAudioRules\"", json, StringComparison.Ordinal);
        AudioRoutine? roundTripped = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.Options);
        Assert.NotNull(roundTripped);
        Assert.Equal(2, roundTripped.AppAudioRules!.Count);
        Assert.Equal(20m, roundTripped.AppAudioRules[0].VolumePercent);
        Assert.Equal(RoutineMuteAction.Mute, roundTripped.AppAudioRules[1].MuteAction);

        AudioRoutine cloned = routine.Clone();
        Assert.True(AppViewModel.AreRoutineListsEquivalent([routine], [cloned]));
        string beforeFingerprint = AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine);
        cloned.AppAudioRules![0].VolumePercent = 15m;
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [cloned]));
        Assert.NotEqual(beforeFingerprint, AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(cloned));

        string cliDetails = CliOutputFormatter.FormatRoutineDetails(routine, jsonOutput: false);
        Assert.Contains("Per-app audio rules:", cliDetails, StringComparison.Ordinal);
        Assert.Contains("Spotify (20%)", cliDetails, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RoutineExecutionService_AppliesMultiAppRulesRestoresOnDeactivateAndSkipsMissingApps()
    {
        var spotifySession = new FakeAppAudioSession(101, "spotify-1", 0.8f, false);
        var chromeSession = new FakeAppAudioSession(202, "chrome-1", 0.6f, false);

        var operations = new RoutineExecutionOperations(
            _ => [],
            (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException("No routing expected"),
            _ => new(true))
        {
            ApplyAppAudioRule = request =>
            {
                if (request.TargetAppPath.Contains("spotify", StringComparison.OrdinalIgnoreCase))
                {
                    return RoutineAppSessionAudioService.ApplyToSessions(
                        () => [spotifySession], Logger.Instance, request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId);
                }

                if (request.TargetAppPath.Contains("chrome", StringComparison.OrdinalIgnoreCase))
                {
                    return RoutineAppSessionAudioService.ApplyToSessions(
                        () => [chromeSession], Logger.Instance, request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId);
                }

                // Simulates an app that is not currently running: graceful skip.
                return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: false);
            },
        };

        var routine = new AudioRoutine
        {
            Name = "Focus",
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m },
                new() { AppPath = @"C:\Apps\Chrome.exe", MuteAction = RoutineMuteAction.Mute },
                new() { AppPath = @"C:\Apps\Discord.exe", VolumePercent = 50m },
            ],
        };

        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new RoutineExecutionOptions(CaptureAudioRestoration: true), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.False(result.AppAudio.Applied);
        Assert.True(result.AppAudio.RulesApplied);
        Assert.True(result.AudioChanged);
        Assert.Equal(0.2f, spotifySession.Volume, 3);
        Assert.True(chromeSession.Mute);
        Assert.NotNull(result.AudioRestoration);

        // User manually changes Chrome mute externally -> Spotify restores, Chrome respects external edit.
        chromeSession.Mute = false;
        result.AudioRestoration!.Complete(true);

        Assert.Equal(0.8f, spotifySession.Volume, 3);
        Assert.False(chromeSession.Mute);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task OverlappingProcessTreesApplyFirstMatchingRuleOnce(int fade)
    {
        var shared = new FakeAppAudioSession(101, "parent-child-shared", .8f, false);
        var childOnly = new FakeAppAudioSession(102, "child-only", .8f, false);
        var operations = new RoutineExecutionOperations(
            _ => [], (_, target) => target, (_, _, _, _, _) => throw new InvalidOperationException(),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException(), _ => new(true))
        {
            ApplyAppAudioRule = request => RoutineAppSessionAudioService.ApplyToSessions(
                () => request.TargetAppPath.EndsWith("Parent.exe", StringComparison.Ordinal) ? [shared] : [shared, childOnly],
                Logger.Instance, request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId,
                skipSession: request.SkipSessionKeys == null ? null : request.SkipSessionKeys.Contains, duck: request.Duck, fadeMilliseconds: request.FadeMilliseconds, ramps: request.Ramps),
        };
        var routine = new AudioRoutine
        {
            Name = "Shared",
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Parent.exe", VolumePercent = 50m, Duck = true, FadeMilliseconds = fade },
                new() { AppPath = @"C:\Apps\Child.exe", VolumePercent = 75m, Duck = true, FadeMilliseconds = fade },
            ],
        };
        var result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new RoutineExecutionOptions(CaptureAudioRestoration: true), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.Equal(.4f, shared.Volume, 3);
        Assert.Equal(.2f, childOnly.Volume, 3);
        result.AudioRestoration!.Complete(true);
        Assert.Equal(.8f, shared.Volume, 3);
        Assert.Equal(.8f, childOnly.Volume, 3);
    }

    [Fact]
    public void ValidationAndConflicts_DetectInvalidDuplicateAndCompetingAppAudioRules()
    {
        var invalidRoutine = new AudioRoutine
        {
            Id = "invalid-rules",
            Name = "Invalid rules",
            OutputVolumePercent = 50m,
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m },
                new() { AppPath = @"c:\apps\spotify.exe", MuteAction = RoutineMuteAction.Mute },
            ],
        };

        var settings = new Settings();
        settings.Routines.Items = [invalidRoutine];
        SettingsValidationService.Normalize(settings);
        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(settings, [], [], includeDeviceAvailability: false);
        Assert.Contains(diagnostics.Warnings, static warning => warning.Code.StartsWith("invalid-routine-app-audio-rule-duplicate-", StringComparison.Ordinal));
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);

        var routineA = new AudioRoutine
        {
            Id = "routine-a",
            Name = "Routine A",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Spotify.exe",
            AppVolumePercent = 20m,
        };
        var routineB = new AudioRoutine
        {
            Id = "routine-b",
            Name = "Routine B",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 60m }],
        };

        IReadOnlyDictionary<string, string> summaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries([routineA, routineB]);
        Assert.True(summaries.ContainsKey(routineA.Id));
        Assert.True(summaries.ContainsKey(routineB.Id));
    }

    [Fact]
    public async Task RoutineExecutionService_DoesNotConflatePrimaryDeferredAppAudioWithAppAudioRules()
    {
        var spotifySession = new FakeAppAudioSession(101, "spotify-1", 0.8f, false);
        var operations = new RoutineExecutionOperations(
            _ => [],
            (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException("No routing expected"),
            _ => new(true))
        {
            ApplyAppAudio = _ => new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true),
            ApplyAppAudioRule = request =>
                RoutineAppSessionAudioService.ApplyToSessions(() => [spotifySession], Logger.Instance, request.VolumePercent, request.MuteAction, request.CaptureRestoration, request.OperationId),
        };

        var routine = new AudioRoutine
        {
            Name = "Combined",
            RouteToApplication = true,
            TargetAppPath = @"C:\Games\game.exe",
            AppVolumePercent = 50m,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m }],
        };

        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new RoutineExecutionOptions(AllowDeferredRouting: true, CaptureAudioRestoration: true), processId: 42, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.True(result.AwaitingAppCompletion);
        Assert.False(result.AppAudio.Applied);
        Assert.True(result.AppAudio.RulesApplied);
        Assert.Equal(0.2f, spotifySession.Volume, 3);
        result.AudioRestoration?.Complete(true);
    }

    [Fact]
    public async Task RoutineReadinessService_AndCliRunFormatter_HandleAppAudioRules()
    {
        var invalidRoutine = new AudioRoutine
        {
            Id = "readiness-invalid",
            Name = "Invalid readiness",
            Enabled = true,
            OutputVolumePercent = 50m,
            AppAudioRules = [new() { AppPath = "spotify.exe", VolumePercent = 20m }],
        };

        var readiness = new RoutineReadinessService(new RoutineReadOperations(_ => []), new RoutineProcessSnapshotProvider(Logger.Instance));
        RoutineReadinessResult report = await readiness.CheckAsync(invalidRoutine, TestContext.Current.CancellationToken);
        Assert.False(report.Ready);
        Assert.Contains(report.Checks, static check => check.Code == "routine-invalid-app-audio-rules");

        var validRoutine = new AudioRoutine
        {
            Id = "run-format",
            Name = "Focus",
            Enabled = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m }],
        };
        string runText = CliOutputFormatter.FormatRoutineRunResult(validRoutine, null, null, jsonOutput: false);
        Assert.Contains("Spotify (20%)", runText, StringComparison.Ordinal);
        string runJson = CliOutputFormatter.FormatRoutineRunResult(validRoutine, null, null, jsonOutput: true);
        Assert.Contains("\"appAudioRules\"", runJson, StringComparison.Ordinal);
    }

    [Fact]
    public void RoutineEditorViewModel_AddsRemovesValidatesAndResetsAppAudioRules()
    {
        using var editor = new RoutineEditorViewModel([], [], existingRoutine: null, preloadNetworks: false)
        {
            Name = "Gaming mix",
            NewAppAudioRulePath = @"C:\Apps\Spotify.exe",
            NewAppAudioRuleVolumeText = "20",
            NewAppAudioRuleMuteAction = RoutineMuteAction.Unchanged,
        };

        Assert.True(editor.CanAddAppAudioRule);
        Assert.True(editor.AddAppAudioRule());
        Assert.True(editor.HasAppAudioRules);
        Assert.False(editor.HasConfiguredVolumeTargets);
        Assert.Equal("1 / 16", editor.AppAudioRuleCount);
        Assert.Equal(1, editor.ConfiguredActionsCount);
        Assert.Null(editor.Validate());

        // Duplicate target is rejected.
        editor.NewAppAudioRulePath = @"c:\apps\spotify.exe";
        editor.NewAppAudioRuleMuteAction = RoutineMuteAction.Mute;
        Assert.False(editor.CanAddAppAudioRule);
        Assert.True(editor.HasNewAppAudioRuleValidationMessage);
        Assert.True(editor.HasPendingAppAudioRuleDraft);
        Assert.NotNull(editor.Validate());

        // Add second app rule.
        editor.NewAppAudioRulePath = @"C:\Apps\Chrome.exe";
        editor.NewAppAudioRuleVolumeText = string.Empty;
        editor.NewAppAudioRuleMuteAction = RoutineMuteAction.Mute;
        Assert.True(editor.AddAppAudioRule());
        Assert.False(editor.HasPendingAppAudioRuleDraft);

        // Switching primary routing target to an already-ruled app fails editor validation.
        editor.RouteToApplication = true;
        editor.TargetAppPath = @"C:\Apps\Spotify.exe";
        editor.AppMuteAction = RoutineMuteAction.Unmute;
        Assert.NotNull(editor.Validate());
        editor.RouteToApplication = false;
        editor.TargetAppPath = string.Empty;
        editor.AppMuteAction = RoutineMuteAction.Unchanged;
        Assert.Null(editor.Validate());

        AudioRoutine built = editor.BuildRoutine();
        Assert.NotNull(built.AppAudioRules);
        Assert.Equal(2, built.AppAudioRules.Count);
        Assert.Equal(20m, built.AppAudioRules[0].VolumePercent);
        Assert.Equal(RoutineMuteAction.Mute, built.AppAudioRules[1].MuteAction);

        editor.RemoveAppAudioRule(editor.AppAudioRules[0]);
        Assert.Single(editor.AppAudioRules);

        editor.ResetToInitialState();
        Assert.Empty(editor.AppAudioRules);
    }

    [Fact]
    public void AudioRoutineClone_PreservesNullAppAudioRulesAndRawInvalidVolumeForValidationRejection()
    {
        var withNullRule = new AudioRoutine
        {
            Id = "null-rule",
            Name = "Malformed",
            Enabled = true,
            AppAudioRules = [null!, new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m }],
        };

        AudioRoutine cloned = withNullRule.Clone();
        Assert.NotNull(cloned.AppAudioRules);
        Assert.Equal(2, cloned.AppAudioRules.Count);
        Assert.Null(cloned.AppAudioRules[0]);

        var settingsWithNull = new Settings();
        settingsWithNull.Routines.Items.Add(cloned);
        Assert.True(SettingsCommitValidator.Validate(settingsWithNull).HasBlockingIssues);

        // Out-of-range and over-precise Rule.VolumePercent values must survive assignment and fail validation.
        var badVolRule = new RoutineAppAudioRule { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 150m };
        Assert.Equal(150m, badVolRule.VolumePercent);
        var settingsWithBadVol = new Settings();
        settingsWithBadVol.Routines.Items.Add(new AudioRoutine
        {
            Id = "bad-vol",
            Name = "Bad Volume",
            Enabled = true,
            AppAudioRules = [badVolRule],
        });
        Assert.True(SettingsCommitValidator.Validate(settingsWithBadVol).HasBlockingIssues);
    }

    [Fact]
    public void CliOutputFormatter_FormatCycleList_IncludesOutputCapAndBalanceWhenConfigured()
    {
        CycleDevice[] devices =
        [
            new() { Id = "dev-1", Name = "IEMs", MaxVolumePercent = 40.5m, StereoBalancePercent = -20 },
            new() { Id = "dev-2", Name = "Speakers" },
        ];

        string text = CliOutputFormatter.FormatCycleList("output", devices, jsonOutput: false);
        Assert.Contains("1. IEMs (Max 40.5%, L 20%)", text, StringComparison.Ordinal);
        Assert.Contains("2. Speakers", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Speakers (", text, StringComparison.Ordinal);

        string json = CliOutputFormatter.FormatCycleList("output", devices, jsonOutput: true);
        Assert.Contains("\"maxVolumePercent\": 40.5", json, StringComparison.Ordinal);
        Assert.Contains("\"stereoBalancePercent\": -20", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiveStatefulAppAudioRules_SkipAlreadyHandledSessionsAndRestoreLateArrivingSessions()
    {
        var initialSpotify = new FakeAppAudioSession(101, "spotify-1", 0.8f, false);
        var lateSpotify = new FakeAppAudioSession(101, "spotify-2", 0.9f, false);

        // Routine with AppAudioRules and no apps playing initially still creates a ready RoutineAudioRestoration when CaptureAudioRestoration is true.
        var emptyOperations = new RoutineExecutionOperations(
            _ => [],
            (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException("No routing expected"),
            _ => new(true))
        {
            ApplyAppAudioRule = _ => new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true),
        };
        var ruleRoutine = new AudioRoutine
        {
            Id = "late-rules",
            Name = "Gaming",
            Enabled = true,
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 20m, MuteAction = RoutineMuteAction.Mute }],
        };
        RoutineExecutionResult initialResult = await new RoutineExecutionService(emptyOperations, Logger.Instance)
            .ExecuteAsync(ruleRoutine, new RoutineExecutionOptions(CaptureAudioRestoration: true), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(initialResult.Success);
        Assert.NotNull(initialResult.AudioRestoration);

        // First live session appears -> applied & attached to restoration.
        RoutineAppAudioApplicationResult firstApplied = RoutineAppSessionAudioService.ApplyToSessions(
            () => [initialSpotify],
            Logger.Instance,
            volumePercent: 20m,
            muteAction: RoutineMuteAction.Mute,
            captureRestore: true,
            operationId: "live-1");
        Assert.True(firstApplied.Applied);
        Assert.NotNull(firstApplied.Change);
        Assert.NotNull(firstApplied.AppliedSessionKeys);
        Assert.True(initialResult.AudioRestoration!.TryAddChange(firstApplied.Change!));
        Assert.Equal(0.2f, initialSpotify.Volume, 3);
        Assert.True(initialSpotify.Mute);

        // User manually adjusts initialSpotify to 65% and unmutes; a second session (lateSpotify) appears.
        // Passing skipSessionKeys must leave initialSpotify untouched while applying to lateSpotify!
        initialSpotify.Volume = 0.65f;
        initialSpotify.Mute = false;
        var skipKeys = new HashSet<string>(firstApplied.AppliedSessionKeys!, StringComparer.OrdinalIgnoreCase);
        RoutineAppAudioApplicationResult secondApplied = RoutineAppSessionAudioService.ApplyToSessions(
            () => [initialSpotify, lateSpotify],
            Logger.Instance,
            volumePercent: 20m,
            muteAction: RoutineMuteAction.Mute,
            captureRestore: true,
            operationId: "live-2",
            skipSession: skipKeys.Contains);
        Assert.True(secondApplied.Applied);
        Assert.NotNull(secondApplied.Change);
        Assert.True(initialResult.AudioRestoration.TryAddChange(secondApplied.Change!));
        Assert.Equal(0.65f, initialSpotify.Volume, 3);
        Assert.False(initialSpotify.Mute);
        Assert.Equal(0.2f, lateSpotify.Volume, 3);
        Assert.True(lateSpotify.Mute);

        // Deactivating restores lateSpotify to 90%/unmuted while preserving user's manual override on initialSpotify.
        initialResult.AudioRestoration.Complete(restore: true);
        Assert.Equal(0.65f, initialSpotify.Volume, 3);
        Assert.False(initialSpotify.Mute);
        Assert.Equal(0.9f, lateSpotify.Volume, 3);
        Assert.False(lateSpotify.Mute);

        // After completion, TryAddChange returns false so concurrent late changes know to roll back.
        RoutineAppAudioApplicationResult afterComplete = RoutineAppSessionAudioService.ApplyToSessions(
            () => [lateSpotify],
            Logger.Instance,
            volumePercent: 10m,
            muteAction: RoutineMuteAction.Unchanged,
            captureRestore: true,
            operationId: "live-3");
        Assert.False(initialResult.AudioRestoration.TryAddChange(afterComplete.Change!));
        afterComplete.Change!.Restore();
        afterComplete.Change.Dispose();
        Assert.Equal(0.9f, lateSpotify.Volume, 3);
    }

    [Fact]
    public async Task ExecuteAsync_NonStatefulAppAudioRules_DoesNotAllocateRestoration_AndCapturesProcessSnapshotsOnce()
    {
        int snapshotCaptures = 0;
        int ruleInvocations = 0;
        var operations = new RoutineExecutionOperations(
            _ => [],
            (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException("No routing expected"),
            _ => new(true))
        {
            CaptureAppAudioRuleSnapshots = _ =>
            {
                snapshotCaptures++;
                List<RoutineProcessSnapshot> list = [new(100, @"C:\Apps\Spotify.exe", 1)];
                return (list, RoutineApplicationRouting.CreateRoutineAppStartSnapshotSet(list));
            },
            ApplyAppAudioRule = request =>
            {
                ruleInvocations++;
                Assert.NotNull(request.PreCapturedSnapshots);
                Assert.NotNull(request.PreCapturedSnapshotSet);
                return new RoutineAppAudioApplicationResult(true, Applied: false, DeferredNoAudio: true);
            },
        };

        var routine = new AudioRoutine
        {
            Id = "multi-rule-batch",
            Name = "Batch",
            Enabled = true,
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 25m },
                new() { AppPath = @"C:\Apps\Discord.exe", MuteAction = RoutineMuteAction.Mute },
                new() { AppPath = @"C:\Apps\Chrome.exe", VolumePercent = 50m },
            ],
        };

        RoutineExecutionResult result = await new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(routine, new RoutineExecutionOptions(CaptureAudioRestoration: false), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Null(result.AudioRestoration);
        Assert.Equal(1, snapshotCaptures);
        Assert.Equal(3, ruleInvocations);
    }

    [Fact]
    public async Task RoutineReadiness_Redaction_AndPathNormalization_EnforceVolumePrecisionHashedSummaryAndFullyQualifiedPaths()
    {
        var readiness = new RoutineReadinessService(new RoutineReadOperations(_ => []), new EmptyProcessSnapshotProvider());

        var invalidVolumeRoutine = new AudioRoutine
        {
            Id = "bad-rule-vol",
            Name = "Bad Volume",
            Enabled = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 150m }],
        };
        RoutineReadinessResult report = await readiness.CheckAsync(invalidVolumeRoutine, TestContext.Current.CancellationToken);
        Assert.False(report.Ready);
        Assert.Contains(report.Checks, static c => c.Code == "routine-invalid-app-audio-rules");

        var overPrecisionRoutine = new AudioRoutine
        {
            Id = "bad-rule-prec",
            Name = "Bad Precision",
            Enabled = true,
            AppAudioRules = [new() { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 50.25m }],
        };
        RoutineReadinessResult precisionReport = await readiness.CheckAsync(overPrecisionRoutine, TestContext.Current.CancellationToken);
        Assert.False(precisionReport.Ready);
        Assert.Contains(precisionReport.Checks, static c => c.Code == "routine-invalid-app-audio-rules");

        // Redacted CLI summary hashes the app display name via process[...] instead of leaking raw names.
        var rule = new RoutineAppAudioRule { AppPath = @"C:\Apps\Spotify.exe", VolumePercent = 25m, MuteAction = RoutineMuteAction.Mute };
        string redactedSummary = rule.FormatCliSummary(redact: true);
        Assert.DoesNotContain("Spotify", redactedSummary, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("process[", redactedSummary, StringComparison.Ordinal);

        // Drive-relative and root-relative paths are rejected; fully qualified paths remain accepted.
        Assert.False(AudioPilot.Helpers.RoutineTriggerPathHelper.LooksLikeExecutablePath(@"C:Discord.exe"));
        Assert.False(AudioPilot.Helpers.RoutineTriggerPathHelper.LooksLikeExecutablePath(@"\Discord.exe"));
        Assert.True(AudioPilot.Helpers.RoutineTriggerPathHelper.LooksLikeExecutablePath(@"C:\Apps\Discord.exe"));
    }

    private sealed class EmptyProcessSnapshotProvider : IRoutineProcessSnapshotProvider
    {
        public List<RoutineProcessSnapshot> CaptureAll(RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.None) => [];
        public RoutineProcessSnapshot? TryCapture(int processId, RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.None) => null;
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(80, false)]
    [InlineData(0, true)]
    [InlineData(80, true)]
    public void CompetingLevelDuringWriteStopsFurtherAdjustmentsAndRestoration(int fade, bool lowerOnly)
    {
        var session = new FakeAppAudioSession(43, "competing-level", .8f, false);
        session.AfterWrite = () =>
        {
            session.AfterWrite = null;
            session.Volume = .07f;
        };
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            40, RoutineMuteAction.Unchanged, true, "competing", fadeMilliseconds: fade, lowerOnly: lowerOnly);
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.Contains(session.InstanceId, result.AppliedSessionKeys!);
        Assert.Equal(.07f, session.Volume);
        change?.Restore();
        Assert.Equal(.07f, session.Volume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnconfirmedMuteDoesNotOwnTheNewMuteStateButRestoresVerifiedVolume(bool muted)
    {
        var session = new FakeAppAudioSession(43, "competing-mute", .8f, muted);
        session.AfterWrite = () =>
        {
            if (session.Mute == muted) return;
            session.AfterWrite = null;
            session.Mute = muted;
        };
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            40, muted ? RoutineMuteAction.Unmute : RoutineMuteAction.Mute, true, "competing");
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.True(result.Changed);
        Assert.Null(Assert.Single(result.RestorableSnapshots!).AppliedMute);
        Assert.Equal(.4f, session.Volume);
        Assert.Equal(muted, session.Mute);
        change!.Restore();
        Assert.Equal(.8f, session.Volume);
        Assert.Equal(muted, session.Mute);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(80)]
    public void ReleaseDoesNotHandACompetingLevelBackToAnOlderDuck(int fade)
    {
        var session = new FakeAppAudioSession(43, "competing-release", .8f, false);
        IRoutineAudioChange Duck() => RoutineAppSessionAudioService.ApplyToSessions(() => [session],
            Logger.Instance, 50, RoutineMuteAction.Unchanged, true, "duck", duck: true, returnFadeMilliseconds: fade).Change!;
        using var first = Duck();
        using var second = Duck();
        Assert.Equal(.2f, session.Volume);
        session.AfterWrite = () =>
        {
            session.AfterWrite = null;
            session.Volume = .07f;
        };
        second.Restore();
        Assert.Equal(.07f, session.Volume);
        first.Restore();
        Assert.Equal(.07f, session.Volume);
    }

    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 80, false)]
    [InlineData(false, 0, true)]
    [InlineData(false, 80, true)]
    public void FailedSessionWriteRestoresOnlyObservedChanges(bool mute, int fade, bool manual)
    {
        var session = new FakeAppAudioSession(43, "partial-session", .8f, false);
        session.AfterWrite = () =>
        {
            session.AfterWrite = null;
            if (manual) session.Volume = .07f;
            throw new InvalidOperationException("Write reported failure");
        };
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            mute ? null : 20, mute ? RoutineMuteAction.Mute : RoutineMuteAction.Unchanged,
            true, "partial", fadeMilliseconds: fade);
        using var change = result.Change;
        Assert.False(result.Success);
        if (!manual) Assert.NotNull(change);
        change?.Restore();
        Assert.False(session.Mute);
        Assert.Equal(manual ? .07f : .8f, session.Volume);
    }

    private sealed class FakeAppAudioSession(uint pid, string instanceId, float initialVolume, bool initialMute) : IRoutineAppAudioSession
    {
        public uint ProcessId { get; } = pid;
        public string InstanceId { get; } = instanceId;
        public bool IsExpired { get; set; }
        public Action? AfterWrite;
        public float Volume { get; set { field = value; AfterWrite?.Invoke(); } } = initialVolume;
        public bool Mute { get; set { field = value; AfterWrite?.Invoke(); } } = initialMute;
        public void Dispose() { }
    }
}
