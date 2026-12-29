using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineAudioActivityTests
{
    [Fact]
    public void LateSessionBatches_RespectManualChangesAndOverlappingOwners()
    {
        var first = new Session("batch-first", .8f);
        var second = new Session("batch-second", .8f);
        var third = new Session("batch-third", .8f);
        int scans = 0;
        IReadOnlyList<IRoutineAppAudioSession> Read() { scans++; return [first, second, third]; }
        using var restoration = new RoutineAudioRestoration([], Logger.Instance);
        foreach (var batch in new Session[][] { [first], [second, third] })
        {
            var applied = RoutineAppSessionAudioService.ApplyToSessions(() => batch, Logger.Instance,
                50m, RoutineMuteAction.Unchanged, true, "late", Read, duck: true);
            Assert.True(restoration.TryAddChange(applied.Change!));
        }
        using var newer = Duck(second, 0);
        first.Volume = .7f;
        restoration.Complete(true);
        Assert.Equal(1, scans);
        Assert.Equal(1, restoration.Report!.Changed);
        Assert.Equal(1, restoration.Report.Superseded);
        Assert.Equal(.7f, first.Volume);
        Assert.Equal(.2f, second.Volume);
        Assert.Equal(.8f, third.Volume);
        newer.Restore();
        Assert.Equal(.8f, second.Volume);
    }

    [Fact]
    public void LateSessionMergeRejectsAnOverlappingGroupWithoutTransferringItsOtherKeys()
    {
        var first = new Session("late-overlap", .8f);
        var second = new Session("late-distinct", .8f);
        IReadOnlyList<IRoutineAppAudioSession> Read() => [first, second];
        using var older = RoutineAppSessionAudioService.ApplyToSessions(() => [first], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "early", Read, duck: true).Change!;
        using var newer = RoutineAppSessionAudioService.ApplyToSessions(() => [second, first], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "late", Read, duck: true).Change!;
        Assert.False(RoutineAppSessionAudioService.TryCombine(older, newer));
        newer.Restore();
        Assert.Equal(.4f, first.Volume);
        Assert.Equal(.8f, second.Volume);
        older.Restore();
        Assert.Equal(.8f, first.Volume);
    }

    [Fact]
    public void LateSessionsFromDifferentReaders_AreRestoredIndependently()
    {
        using var restoration = new RoutineAudioRestoration([], Logger.Instance);
        var voices = new[] { new Session("reader-A", .8f), new Session("reader-B", .6f) };
        foreach (var session in voices)
        {
            var applied = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
                50m, RoutineMuteAction.Unchanged, true, "late", duck: true);
            Assert.True(restoration.TryAddChange(applied.Change!));
        }
        restoration.Complete(true);
        Assert.Equal(.8f, voices[0].Volume);
        Assert.Equal(.6f, voices[1].Volume);
    }

    [Fact]
    public void WebsiteSurvivesEditingAndSettingsButIsPrivateInPresetsAndRedactedCli()
    {
        using var editor = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false);
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedApplicationTriggerMode = "While a website plays audio";
        Assert.False(draft.ShowApplicationTriggerPathInput);
        Assert.False(draft.ShowSignalTiming);
        draft.Website = "https://private.example/secret";
        Assert.False(editor.ConfirmTriggerEdit());
        draft.Website = " Private.Example ";
        Assert.True(editor.ConfirmTriggerEdit());
        var routine = editor.BuildRoutine();
        routine.OutputVolumePercent = 25;
        Assert.Null(routine.ValidateTriggers());
        var json = JsonSerializer.Serialize(routine, SettingsJson.Options);
        var copy = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.ImportOptions)!;
        Assert.True(copy.RestorePreviousAudioOnDeactivate);
        var diagnostics = new List<SettingsDiagnostic>();
        RoutineValidator.AddDiagnostics([copy], diagnostics);
        Assert.Empty(diagnostics);
        Assert.Equal("private.example", Assert.Single(copy.ExpandAutomaticTriggers()).TriggerWebsite);
        Assert.Contains("private.example", copy.TriggerSummary, StringComparison.Ordinal);
        foreach (bool structured in new[] { true, false })
        {
            Assert.DoesNotContain("private.example", CliOutputFormatter.FormatRoutineDetails(copy, structured, true), StringComparison.Ordinal);
            Assert.DoesNotContain("private.example", CliOutputFormatter.FormatRoutineList([copy], structured, true), StringComparison.Ordinal);
        }
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(copy)).Export();
        Assert.DoesNotContain("private.example", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Equal(PresetSlotKind.Website, Assert.Single(preset.Slots()).Kind);
        var mapped = preset.Create("Studio", _ => "other.example", _ => throw new InvalidOperationException());
        Assert.Equal("other.example", mapped.TriggerWebsite);
        Assert.NotEqual(copy.TriggerFingerprint, mapped.TriggerFingerprint);
        mapped.RestorePreviousAudioOnDeactivate = false;
        mapped.AppAudioRules = [new() { AppPath = Music, VolumePercent = 50m, Duck = true }];
        Assert.Equal("Routine_WebsiteNeedsRestore", mapped.ValidateTriggersMessage()?.Key);
        Assert.Empty(mapped.ExpandAutomaticTriggers());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.From(mapped)).Export());
        mapped.RestorePreviousAudioOnDeactivate = true;
        Assert.Null(mapped.ValidateTriggers());
    }

    [Fact]
    public void WebsiteConflictsDistinguishSharedHostsFromPossibleOverlap()
    {
        var first = new AudioRoutine
        {
            Id = "first",
            OutputDeviceId = "speakers",
            Triggers = [new() { ApplicationMode = ApplicationTriggerMode.WebsiteActive, Website = "meet.example" }],
        };
        var second = first.Clone();
        second.Id = "second";
        second.OutputDeviceId = "headphones";
        var conflicts = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]);
        Assert.Contains("website", conflicts[first.Id], StringComparison.OrdinalIgnoreCase);
        second.Triggers[0] = second.Triggers[0] with { Website = "other.example" };
        var overlap = AppViewModelRoutineConflictHelper.BuildConflictSummaries([first, second]);
        Assert.Equal(AppViewModelRoutineConflictHelper.OverlapWarning, overlap[first.Id]);
    }

    private const string Target = @"C:\Apps\Call.exe";
    private const string Music = @"C:\Apps\Music.exe";

    [Fact]
    public void InputActivityIsDistinctFromConfirmedObsRecording()
    {
        string choice = RoutineTriggerDraftViewModel.ApplicationTriggerModeOptions[(int)ApplicationTriggerMode.CaptureActive];
        Assert.Equal("While application uses an input", RoutineChoiceLabels.Format(choice, LocalizationService.English));
        var condition = new RoutineConditions
        {
            ApplicationPath = Target,
            ApplicationState = RoutineApplicationState.Recording,
            Obs = ObsRequirement.Recording,
        };
        string summary = condition.BuildSummary("Call");
        Assert.Contains("Call is using an input", summary, StringComparison.Ordinal);
        Assert.Contains("OBS Studio · Recording", summary, StringComparison.Ordinal);
        Assert.Contains("Call is not using an input", (condition with { ApplicationStateRequired = false }).BuildSummary("Call"), StringComparison.Ordinal);
    }

    private static AudioRoutine Routine(ApplicationTriggerMode mode = ApplicationTriggerMode.CaptureActive) => new()
    {
        Name = "Voice chat",
        TriggerKind = RoutineTriggerKind.Application,
        TriggerAppPath = Target,
        ApplicationTriggerMode = mode,
        RestorePreviousAudioOnDeactivate = true,
        AppAudioRules = [new() { AppPath = Music, VolumePercent = 50m, Duck = true, FadeMilliseconds = 150 }],
    };

    [Theory]
    [InlineData(ApplicationTriggerMode.CaptureActive, "While application records audio")]
    [InlineData(ApplicationTriggerMode.PlaybackActive, "While application plays audio")]
    public void ActivityAndDuckingSurviveEditorAndJson(ApplicationTriggerMode mode, string label)
    {
        using var editor = new RoutineEditorViewModel([], [], Routine(mode));
        Assert.True(editor.IsStatefulTriggerSelected);
        Assert.Equal(label, editor.SelectedApplicationTriggerMode);
        var saved = editor.BuildRoutine();
        Assert.Null(saved.ValidateTriggers());
        var json = JsonSerializer.Serialize(saved, SettingsJson.Options);
        var copy = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.Options)!;
        Assert.Equal(mode, copy.ApplicationTriggerMode);
        Assert.True(Assert.Single(copy.Triggers).IsStateful);
        var rule = Assert.Single(copy.AppAudioRules!);
        Assert.True(rule.Duck);
        Assert.Equal(150, rule.FadeMilliseconds);
        Assert.Contains("−50%", copy.TargetSummary, StringComparison.Ordinal);
        Assert.Contains("150 ms", CliOutputFormatter.FormatRoutineDetails(copy, jsonOutput: false), StringComparison.Ordinal);
        var cloned = copy.Clone();
        Assert.True(AppViewModel.AreRoutineListsEquivalent([copy], [cloned]));
        cloned.AppAudioRules![0].Duck = false;
        Assert.False(AppViewModel.AreRoutineListsEquivalent([copy], [cloned]));
    }

    [Fact]
    public void SettingsComparisonIncludesDetectionChangesOnSecondaryTriggers()
    {
        var routine = Routine(ApplicationTriggerMode.PlaybackActive);
        var second = new RoutineTrigger
        {
            ApplicationMode = ApplicationTriggerMode.PlaybackActive,
            AppPath = @"C:\Apps\Second.exe",
            PlaybackSignal = new(),
        };
        routine.Triggers.Add(second);
        var edited = routine.Clone();
        Assert.True(AppViewModel.AreRoutineListsEquivalent([routine], [edited]));
        edited.Triggers[1] = second with { PlaybackSignal = new() { MinimumActiveMilliseconds = 350 } };
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [edited]));
        routine.Triggers[1] = second with { PlaybackSignal = null, Speech = new() };
        edited = routine.Clone();
        Assert.True(AppViewModel.AreRoutineListsEquivalent([routine], [edited]));
        edited.Triggers[1] = edited.Triggers[1] with { Speech = new() { RequireAppCapture = true } };
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [edited]));
    }

    [Fact]
    public void FixedReleaseAtTheDefaultValueIsAnEditButNotADistinctTrigger()
    {
        var routine = Routine(ApplicationTriggerMode.PlaybackActive);
        routine.PlaybackSignal = new();
        using var editor = new RoutineEditorViewModel([], [], routine);
        Assert.False(editor.HasUnsavedChanges);
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        var draft = Assert.IsType<RoutineTriggerDraftViewModel>(editor.ActiveTriggerDraft);
        draft.AutomaticRelease = false;
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.True(editor.HasUnsavedChanges);
        var saved = editor.BuildRoutine();
        Assert.Equal(-38, saved.PlaybackSignal?.ReleaseThresholdDb);
        Assert.Equal(Assert.Single(routine.Triggers).ConfigurationKey, Assert.Single(saved.Triggers).ConfigurationKey);
        Assert.False(AppViewModel.AreRoutineListsEquivalent([routine], [saved]));
        using var reopened = new RoutineEditorViewModel([], [], saved);
        reopened.EditAutomaticTrigger(Assert.Single(reopened.TriggerEntries));
        var loaded = Assert.IsType<RoutineTriggerDraftViewModel>(reopened.ActiveTriggerDraft);
        Assert.True(loaded.IsReleaseExpanded);
        Assert.False(loaded.AutomaticRelease);
        loaded.DetectionIndex = 0;
        Assert.Null(loaded.CaptureSignal());
        loaded.DetectionIndex = 1;
        loaded.SignalThreshold = -20;
        Assert.Equal(-38, loaded.CaptureSignal()?.ReleaseThresholdDb);
    }

    [Fact]
    public void SignalAndIndependentFadesSurviveEditingAndSerializeWithoutLosingZero()
    {
        var routine = Routine(ApplicationTriggerMode.PlaybackActive);
        routine.PlaybackSignal = new() { ThresholdDb = -25, QuietMilliseconds = 570, MinimumActiveMilliseconds = 0, CooldownMilliseconds = 2500 };
        var original = Assert.Single(routine.AppAudioRules!);
        original.ReturnFadeMilliseconds = 0;
        using var editor = new RoutineEditorViewModel([], [], routine);
        editor.EditAppAudioRule(Assert.Single(editor.AppAudioRules));
        Assert.Equal("0", editor.NewAppAudioRuleReturnFade);
        editor.NewAppAudioRuleReturnFade = "2001";
        Assert.False(editor.AddAppAudioRule());
        editor.NewAppAudioRuleReturnFade = "2.001s";
        Assert.False(editor.AddAppAudioRule());
        editor.NewAppAudioRuleFade = "1,5s";
        editor.NewAppAudioRuleReturnFade = "0ms";
        Assert.True(editor.AddAppAudioRule());
        var saved = editor.BuildRoutine();
        var json = JsonSerializer.Serialize(saved, SettingsJson.Options);
        var copy = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.Options)!;
        Assert.Equal(routine.PlaybackSignal, Assert.Single(copy.Triggers).PlaybackSignal);
        Assert.Equal(0, Assert.Single(copy.AppAudioRules!).ReturnFadeMilliseconds);
        Assert.Equal(1500, Assert.Single(copy.AppAudioRules!).FadeMilliseconds);
        Assert.Contains("-25 dBFS", CliOutputFormatter.FormatRoutineDetails(copy, false, true), StringComparison.Ordinal);
        var changed = copy.Clone();
        changed.AppAudioRules![0].ReturnFadeMilliseconds = null;
        Assert.False(AppViewModel.AreRoutineListsEquivalent([copy], [changed]));
        editor.EditAppAudioRule(Assert.Single(editor.AppAudioRules));
        editor.NewAppAudioRuleReturnFade = "";
        Assert.True(editor.AddAppAudioRule());
        Assert.Null(Assert.Single(editor.BuildRoutine().AppAudioRules!).ReturnFadeMilliseconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAdvertiseReturnFadesWhenRestorationIsEnabled(bool restore)
    {
        var routine = Routine();
        Assert.Single(routine.AppAudioRules!).ReturnFadeMilliseconds = 450;
        routine.RestorePreviousAudioOnDeactivate = restore;
        foreach (string summary in new[] { routine.TargetSummary, CliOutputFormatter.FormatRoutineDetails(routine, false, true) })
        {
            Assert.Contains("150", summary, StringComparison.Ordinal);
            Assert.Equal(restore, summary.Contains("450 ms", StringComparison.Ordinal));
        }
        Assert.Equal(450, Assert.Single(routine.AppAudioRules!).ReturnFadeMilliseconds);
    }

    [Fact]
    public void TurningOffRestorationHidesReturnTimingsWithoutBlockingSaveOrLosingEdits()
    {
        var routine = Routine(ApplicationTriggerMode.PlaybackActive);
        Assert.Single(routine.AppAudioRules!).ReturnFadeMilliseconds = 450;
        using var editor = new RoutineEditorViewModel([], [], routine);
        var item = Assert.Single(editor.AppAudioRules);
        editor.NewAppAudioRuleReturnFade = "123";
        Assert.True(editor.HasPendingAppAudioRuleDraft);
        Assert.Contains("450 ms", item.ActionSummary, StringComparison.Ordinal);
        editor.RestorePreviousAudioOnDeactivate = false;
        Assert.False(editor.HasPendingAppAudioRuleDraft);
        Assert.DoesNotContain("450 ms", item.ActionSummary, StringComparison.Ordinal);
        Assert.Null(Assert.Single(editor.BuildRoutine().AppAudioRules!).ReturnFadeMilliseconds);
        editor.RestorePreviousAudioOnDeactivate = true;
        Assert.Contains("450 ms", item.ActionSummary, StringComparison.Ordinal);
        Assert.True(editor.HasPendingAppAudioRuleDraft);
        Assert.Equal("123", editor.NewAppAudioRuleReturnFade);
    }

    [Fact]
    public void ImmediateReturnDoesNotReplayForwardRamp()
    {
        var session = new Session("fast-return", .8f);
        var applied = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "duck", duck: true, fadeMilliseconds: 40, returnFadeMilliseconds: 0);
        using var change = applied.Change;
        Assert.Equal(.4f, session.Volume);
        int writes = 0;
        session.OnWrite = () => writes++;
        change!.Restore();
        Assert.Equal(1, writes);
        Assert.Equal(.8f, session.Volume);
    }

    [Fact]
    public void InvalidDuckAndTransitionRulesAreRejected()
    {
        var rule = new RoutineAppAudioRule { AppPath = Music, MuteAction = RoutineMuteAction.Mute, Duck = true };
        Assert.False(RoutineValidator.ValidateAppAudioRules([rule], null).IsValid);
        rule.VolumePercent = 35;
        rule.FadeMilliseconds = 2001;
        Assert.False(RoutineValidator.ValidateAppAudioRules([rule], null).IsValid);
        rule.FadeMilliseconds = 2000;
        Assert.True(RoutineValidator.ValidateAppAudioRules([rule], null).IsValid);
    }

    [Fact]
    public void DuplexStreamsShareOneIdentityReadAndStillMatchEachDirection()
    {
        var provider = new FakeRoutineProcessSnapshotProvider();
        provider.SetTryCaptureResult(new(34, Target, StartTimeUtcTicks: 4));
        using var monitor = new RoutineActivityMonitor((_, _, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask, (_, _) => false, _ => Assert.Fail("Activity failed."));
        RoutineActivityMonitor.Target[] targets = [new(Routine()), new(Routine(ApplicationTriggerMode.PlaybackActive))];
        HashSet<(ApplicationTriggerMode, int)> streams = [(ApplicationTriggerMode.PlaybackActive, 34), (ApplicationTriggerMode.CaptureActive, 34)];
        var both = monitor.Observe(targets, streams, provider);
        Assert.Equal(2, both.Count);
        Assert.Equal(1, provider.TryCaptureCallCount);
        Assert.All(both.Values, match => Assert.Equal(4, match.Started));
        streams.Remove((ApplicationTriggerMode.CaptureActive, 34));
        provider.SetTryCaptureResult(new(34, Target, StartTimeUtcTicks: 7));
        var playback = Assert.Single(monitor.Observe(targets, streams, provider)).Value;
        Assert.Equal(7, playback.Started);
        Assert.Equal(ApplicationTriggerMode.PlaybackActive, playback.Target.Routine.ApplicationTriggerMode);
    }

    [Fact]
    public async Task ActivityEdgesUseMatchingDirectionExactIdentityAndRunningInstance()
    {
        var p = new FakeRoutineProcessSnapshotProvider();
        p.SetTryCaptureResult(new(34, Target, StartTimeUtcTicks: 4));
        p.SetTryCaptureResult(new(41, @"C:\Other\Call.exe"));
        var routine = Routine();
        HashSet<(ApplicationTriggerMode, int)> streams = [(ApplicationTriggerMode.PlaybackActive, 34), (ApplicationTriggerMode.CaptureActive, 41)];
        int starts = 0, stops = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) => { starts++; return Task.CompletedTask; },
            (_, _) => { stops++; return Task.CompletedTask; },
            (_, _) => starts > stops, _ => Assert.Fail("Activity failed."));
        var token = TestContext.Current.CancellationToken;
        RoutineActivityMonitor.Target[] targets = [new(routine)];
        Assert.Empty(monitor.Observe(targets, streams, p));
        streams.Add((ApplicationTriggerMode.CaptureActive, 34));
        var matches = monitor.Observe(targets, streams, p);
        Assert.Single(matches);
        await monitor.ReconcileAsync(matches, true, 1, token);
        Assert.Equal(0, starts);
        await monitor.ReconcileAsync(matches, false, 1, token);
        await monitor.ReconcileAsync(matches, false, 1, token);
        Assert.Equal(1, starts);
        p.SetTryCaptureResult(new(34, Target, StartTimeUtcTicks: 8));
        await monitor.ReconcileAsync(monitor.Observe(targets, streams, p), false, 1, token);
        Assert.Equal(2, starts);
        Assert.Equal(1, stops);
        await monitor.ReconcileAsync([], true, 2, token);
        Assert.Equal(2, stops);
    }

    [Fact]
    public async Task TemporaryIdentityFailureKeepsExistingEdgeWithoutStartingNewActivity()
    {
        var p = new FakeRoutineProcessSnapshotProvider();
        int starts = 0, stops = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) => { starts++; return Task.CompletedTask; },
            (_, _) => { stops++; return Task.CompletedTask; },
            (_, _) => starts > stops, _ => Assert.Fail("Activity failed."));
        var target = Routine();
        Task Observe() => monitor.ReconcileAsync(monitor.Observe([new(target)], [(ApplicationTriggerMode.CaptureActive, 35)], p),
            false, 1, TestContext.Current.CancellationToken);

        await Observe();
        Assert.Equal(0, starts);
        p.SetTryCaptureResult(new(35, Target));
        await Observe();
        p.SetTryCaptureResult(new(35, Target, StartTimeUtcTicks: 7));
        await Observe();
        p.SetTryCaptureResult(new(35, "", IdentityUnavailable: true));
        await Observe();
        p.SetTryCaptureResult(new(35, Target, StartTimeUtcTicks: 7));
        await Observe();
        Assert.Equal(1, starts);
        Assert.Equal(0, stops);
        p.SetTryCaptureResult(new(35, "", StartTimeUtcTicks: 8, IdentityUnavailable: true));
        await Observe();
        Assert.Equal(1, stops);
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task RetryWaitsForKnownIdentityAndRechecksTheCurrentConfiguration()
    {
        var provider = new FakeRoutineProcessSnapshotProvider();
        int attempts = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) => ++attempts == 1 ? throw new RoutineActivityMonitor.RecheckUnavailableException() : Task.CompletedTask,
            (_, _) => Task.CompletedTask, (_, _) => false, _ => { });
        var routine = Routine();
        RoutineActivityMonitor.Target[] targets = [new(routine)];
        Task Observe() => monitor.ReconcileAsync(monitor.Observe(targets, [(ApplicationTriggerMode.CaptureActive, 35)], provider),
            false, 1, TestContext.Current.CancellationToken);

        provider.SetTryCaptureResult(new(35, Target));
        await Observe();
        provider.SetTryCaptureResult(new(35, "", IdentityUnavailable: true));
        await Observe();
        Assert.Equal(1, attempts);
        provider.SetTryCaptureResult(new(35, Target));
        await Observe();
        Assert.Equal(2, attempts);
        targets = [new(routine.Clone())];
        await Observe();
        Assert.Equal(2, attempts);
        var updated = routine.Clone();
        updated.TriggerDelaySeconds = 2;
        targets = [new(updated)];
        await Observe();
        Assert.Equal(3, attempts);
    }

    [Theory]
    [InlineData(ApplicationTriggerMode.CaptureActive, ApplicationTriggerMode.PlaybackActive)]
    [InlineData(ApplicationTriggerMode.PlaybackActive, ApplicationTriggerMode.CaptureActive)]
    public async Task FailedDirectionPreservesOnlyUnchangedEdgesWhileOtherDirectionContinues(
        ApplicationTriggerMode failing, ApplicationTriggerMode healthy)
    {
        var provider = new FakeRoutineProcessSnapshotProvider();
        provider.SetTryCaptureResult(new(35, Target));
        var affected = Routine(failing);
        var unaffected = Routine(healthy);
        HashSet<ApplicationTriggerMode> active = [];
        List<ApplicationTriggerMode> transitions = [];
        using var monitor = new RoutineActivityMonitor(
            (routine, _, _) =>
            {
                active.Add(routine.ApplicationTriggerMode);
                transitions.Add(routine.ApplicationTriggerMode);
                return Task.CompletedTask;
            },
            (routine, _) =>
            {
                active.Remove(routine.ApplicationTriggerMode);
                transitions.Add(routine.ApplicationTriggerMode);
                return Task.CompletedTask;
            },
            (routine, _) => active.Contains(routine.ApplicationTriggerMode),
            _ => Assert.Fail("Unexpected activity error."));

        Task Observe(bool failRead, bool healthyActive)
        {
            RoutineActivityMonitor.Target[] targets = [new(affected), new(unaffected)];
            var scan = RoutineActivityMonitor.Scan(targets, mode =>
            {
                if (mode == failing && failRead) throw new InvalidOperationException();
                return mode == failing || healthyActive ? [35] : [];
            });
            Assert.Equal(failRead, scan.Failure != null);
            return monitor.ReconcileAsync(monitor.Observe(targets, scan.Streams, provider), false, 1,
                TestContext.Current.CancellationToken, scan.Unreadable);
        }

        await Observe(false, false);
        await Observe(true, true);
        await Observe(true, false);
        Assert.Equal([failing, healthy, healthy], transitions);
        Assert.Equal(failing, Assert.Single(active));

        affected.TriggerDelaySeconds = 2;
        await Observe(true, false);
        Assert.Empty(active);
        await Observe(false, false);
        Assert.Equal(failing, Assert.Single(active));
        Assert.Equal([failing, healthy, healthy, failing, failing], transitions);
    }

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    public async Task OnlyUnavailablePreActionChecksRetryWhileTheStreamStillMatches(bool unreadable, bool stillActive, int expected)
    {
        int attempts = 0, reports = 0;
        using var monitor = new RoutineActivityMonitor(
            (_, _, _) =>
            {
                if (++attempts != 1) return Task.CompletedTask;
                if (unreadable) throw new RoutineActivityMonitor.RecheckUnavailableException();
                throw new InvalidOperationException("A routine action failed after it started.");
            },
            (_, _) => Task.CompletedTask, (_, _) => false, _ => reports++);
        var provider = new FakeRoutineProcessSnapshotProvider();
        provider.SetTryCaptureResult(new(34, Target, StartTimeUtcTicks: 7));
        var matches = monitor.Observe([new(Routine())], [(ApplicationTriggerMode.CaptureActive, 34)], provider);
        var token = TestContext.Current.CancellationToken;
        await monitor.ReconcileAsync(matches, false, 1, token);
        if (!stillActive) matches.Clear();
        await monitor.ReconcileAsync(matches, false, 1, token);
        await monitor.ReconcileAsync(matches, false, 1, token);
        Assert.Equal(expected, attempts);
        Assert.Equal(1, reports);
    }

    [Fact]
    public async Task EndingStreamCancelsPendingActivation()
    {
        var p = new FakeRoutineProcessSnapshotProvider();
        p.SetTryCaptureResult(new(37, Target));
        CancellationToken received = default;
        using var monitor = new RoutineActivityMonitor(
            (_, _, token) => { received = token; return Task.Delay(Timeout.Infinite, token); },
            (_, _) => throw new InvalidOperationException(), (_, _) => false, _ => Assert.Fail("Activity failed."));
        var matches = monitor.Observe([new(Routine())], [(ApplicationTriggerMode.CaptureActive, 37)], p);
        await monitor.ReconcileAsync(matches, false, 1, TestContext.Current.CancellationToken);
        await monitor.ReconcileAsync([], false, 1, TestContext.Current.CancellationToken);
        Assert.True(received.IsCancellationRequested);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void DuckUsesCurrentLevelPerSessionAndHonorsManualEdits(int fade)
    {
        var first = new Session("one", .6f);
        var second = new Session("two", .2f);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [first, second], Logger.Instance,
            75m, RoutineMuteAction.Unchanged, true, "duck", duck: true, fadeMilliseconds: fade);
        using var change = result.Change;
        Assert.True(result.Success);
        Assert.Equal(.15f, first.Volume, 3);
        Assert.Equal(.05f, second.Volume, 3);
        second.Volume = .4f;
        change!.Restore();
        Assert.Equal(.6f, first.Volume, 3);
        Assert.Equal(.4f, second.Volume, 3);
        Assert.Equal(2, first.Disposals);
        Assert.Equal(2, second.Disposals);
    }

    [Fact]
    public void TemporaryRuleSkipsAmbiguousSessionsButStillRestoresIdentifiedSibling()
    {
        var first = new Session("", .8f);
        var second = new Session("", .4f);
        var identified = new Session("identified", .6f);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [first, second, identified], Logger.Instance,
            100m, RoutineMuteAction.Mute, true, "shared", duck: true, fadeMilliseconds: 20);
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.True(result.Applied);
        Assert.Equal(.8f, first.Volume);
        Assert.Equal(.4f, second.Volume);
        Assert.False(first.Mute);
        Assert.False(second.Mute);
        Assert.Equal(0f, identified.Volume);
        Assert.True(identified.Mute);
        change!.Restore();
        Assert.Equal(.6f, identified.Volume);
        Assert.False(identified.Mute);
        Assert.Equal(2, first.Disposals);
        Assert.Equal(2, second.Disposals);
        Assert.Equal(2, identified.Disposals);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void MissingInstanceIdBlocksTemporaryWritesButAllowsPermanentOnes(string id)
    {
        var original = new Session(id, .8f);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [original], Logger.Instance,
            100m, RoutineMuteAction.Mute, true, "shared", duck: true, fadeMilliseconds: 20);
        Assert.False(result.Success);
        Assert.False(result.Applied);
        Assert.Null(result.Change);
        Assert.Equal(.8f, original.Volume);
        Assert.False(original.Mute);
        Assert.Equal(1, original.Disposals);

        var permanent = RoutineAppSessionAudioService.ApplyToSessions(() => [original], Logger.Instance,
            40m, RoutineMuteAction.Mute, false, "manual");
        Assert.True(permanent.Applied);
        Assert.Equal(.4f, original.Volume);
        Assert.True(original.Mute);
    }

    [Fact]
    public void SoleReplacementSessionNeverInheritsPidOnlyVolumeOrMute()
    {
        var replacement = new Session("replacement", 0f) { Mute = true };
        var report = new RoutineRestoreReport();
        RoutineAppSessionAudioService.RestoreToSessions(() => [replacement],
            [new(replacement.ProcessId, "", .8f, 0f, false, true)], Logger.Instance, "shared", report: report);
        Assert.Equal(1, report.Unavailable);
        Assert.Equal(0f, replacement.Volume);
        Assert.True(replacement.Mute);
        Assert.Equal(1, replacement.Disposals);
    }

    [Fact]
    public void PidOnlyRestorationDoesNotGuessWhichSessionSurvived()
    {
        var remaining = new Session("", 0f) { Mute = true };
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        var report = new RoutineRestoreReport();
        RoutineAppSessionAudioService.RestoreToSessions(() => [remaining],
            [new(remaining.ProcessId, "", .8f, 0f, false, true, 20), new(remaining.ProcessId, "", .4f, 0f, false, true, 20)],
            Logger.Instance, "shared", ramps, report);
        Assert.Equal(2, report.Unavailable);
        Assert.Equal(0, report.Failed);
        Assert.False(ramps.Owns(remaining));
        Assert.Equal(0f, remaining.Volume);
        Assert.True(remaining.Mute);
        Assert.Equal(1, remaining.Disposals);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 25)]
    [InlineData(true, 25)]
    public void OverlappingTemporaryDucksRestoreWhenLastOwnerEnds(bool olderEndsFirst, int fade)
    {
        var session = new Session("overlap", .8f);
        using var first = Duck(session, fade);
        using var second = Duck(session, fade);
        Assert.Equal(.2f, session.Volume, 3);
        (olderEndsFirst ? first : second).Restore();
        Assert.Equal(olderEndsFirst ? .2f : .4f, session.Volume, 3);
        (olderEndsFirst ? second : first).Restore();
        Assert.Equal(.8f, session.Volume, 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public void ManualChangeToOlderLayerLevelDoesNotRearmRestoration(int fade)
    {
        var session = new Session("manual-older", .8f);
        using var first = Duck(session, fade);
        using var second = Duck(session, fade);
        session.Volume = .4f;
        second.Restore();
        first.Restore();
        Assert.Equal(.4f, session.Volume, 3);
    }

    [Fact]
    public void ManualChangeBetweenDucksBreaksTheRestorationChain()
    {
        var session = new Session("overlap-manual", .8f);
        using var first = Duck(session, 0);
        session.Volume = .6f;
        using var second = Duck(session, 0);
        first.Restore();
        second.Restore();
        Assert.Equal(.6f, session.Volume, 3);
    }

    private static IRoutineAudioChange Duck(Session session, int fade) =>
        RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "overlap", duck: true, fadeMilliseconds: fade).Change!;

    [Fact]
    public void FadeOwnershipReleasesLargeBatchesIncludingLateAdditions()
    {
        var sessions = Enumerable.Range(0, 32).Select(i => new Session($"batch-{i}", .8f)).ToArray();
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        foreach (var session in sessions) ramps.Add(session, .8f, .4f, 1);
        Assert.All(sessions, session => Assert.True(ramps.Owns(session)));
        var late = new Session("late", .8f);
        Assert.False(ramps.Owns(late));
        ramps.Add(late, .8f, .4f, 1);
        Assert.True(ramps.Owns(late));
        Assert.True(ramps.Play(TestContext.Current.CancellationToken));
        Assert.All(sessions.Append(late), session =>
        {
            Assert.False(ramps.Owns(session));
            Assert.Equal(1, session.Disposals);
        });
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void FailedReadAfterDuckStillRestoresOnlyTheLevelWeWrote(int fade, bool manual)
    {
        var session = new Session("readback", .8f);
        session.OnWrite = () => session.FailNextRead = true;
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            50, RoutineMuteAction.Unchanged, true, "readback", duck: true, fadeMilliseconds: fade);
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.True(result.Applied);
        Assert.Equal(.4f, session.Volume);
        session.OnWrite = null;
        if (manual) session.Volume = .6f;
        change!.Restore();
        Assert.Equal(manual ? .6f : .8f, session.Volume);
    }

    [Fact]
    public void MuteReadbackFailureRetainsConditionalRestoration()
    {
        var session = new Session("mute-readback", .8f) { FailMuteReadAfterWrite = true };
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            null, RoutineMuteAction.Mute, true, "readback");
        using var change = result.Change;
        Assert.False(result.Success);
        Assert.True(session.Mute);
        change!.Restore();
        Assert.False(session.Mute);
    }

    [Fact]
    public void UserChangeWhileWaitingForFirstFrameAbandonsRamp()
    {
        var session = new Session("interrupt", .8f);
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        ramps.Add(session, .8f, .1f, 200);
        session.Volume = .7f;
        Assert.True(ramps.Play(TestContext.Current.CancellationToken));
        Assert.Equal(.7f, session.Volume);
        Assert.Equal(1, session.Disposals);
    }

    [Fact]
    public void ManualOverrideToPlannedTargetBeforeFirstFrameIsNotRestored()
    {
        var session = new Session("manual", .8f);
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "duck", duck: true, fadeMilliseconds: 50, ramps: ramps);
        using var change = result.Change;
        session.Volume = .4f;
        Assert.True(ramps.Play(TestContext.Current.CancellationToken));
        change!.Restore();
        Assert.Equal(.4f, session.Volume);
    }

    [Fact]
    public void InterruptedAttackRestoresFromLastWrittenFrame()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var session = new Session("short", .8f) { OnWrite = stop.Cancel };
        using var ramps = new RoutineVolumeRamps(Logger.Instance);
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [session], Logger.Instance,
            50m, RoutineMuteAction.Unchanged, true, "duck", duck: true, fadeMilliseconds: 150, ramps: ramps);
        using var change = result.Change;
        Assert.Throws<OperationCanceledException>(() => ramps.Play(stop.Token));
        Assert.True(session.Volume < .8f);
        ramps.Dispose();
        session.OnWrite = null;
        change!.Restore();
        Assert.Equal(.8f, session.Volume);
    }

    private sealed class Session(string id, float volume) : IRoutineAppAudioSession
    {
        public uint ProcessId => 3321;
        public string InstanceId { get; } = id;
        public bool IsExpired => false;
        public Action? OnWrite { get; set; }
        public bool FailNextRead { get; set; }
        public bool FailMuteReadAfterWrite { get; set; }
        public float Volume
        {
            get
            {
                if (!FailNextRead) return field;
                FailNextRead = false;
                throw new IOException();
            }
            set
            {
                field = value;
                OnWrite?.Invoke();
            }
        } = volume;
        public bool Mute
        {
            get
            {
                if (!field || !FailMuteReadAfterWrite) return field;
                FailMuteReadAfterWrite = false;
                throw new IOException();
            }
            set;
        }
        public int Disposals { get; private set; }
        public void Dispose() => Disposals++;
    }
}
