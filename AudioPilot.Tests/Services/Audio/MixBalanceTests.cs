using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Audio;

[Collection("CoreAudioWorkerIsolation")]
public sealed class MixBalanceWorkerTests
{
    [Fact]
    public async Task QueuedRoutineDoesNotHoldTheLockNeededByAnEarlierBalanceCommand()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(5);
        var (routine, balance) = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
        {
            // Park the worker in the earlier command until the routine is queued behind it.
            // Empty targets keep the routine off real devices.
            var pending = Task.Run(() => RoutineAppSessionAudioService.ApplyToProcessIds(
                audio, Logger.Instance, [], 25, RoutineMuteAction.Unchanged, false, "mix-lock"), token);
            Assert.True(SpinWait.SpinUntil(() => ComThreadingHelper.CaptureRuntimeHealth().QueuedEntries > 0, timeout));
            // Probe before entering the real command so a regression fails without wedging the worker.
            Assert.True(audio.MixLock.TryEnter());
            audio.MixLock.Exit();
            return (pending, audio.ApplyMixBalanceAsync([], [], 0, false, token));
        }, token).WaitAsync(timeout + timeout, token);

        Assert.Equal("applied", await balance.WaitAsync(timeout, token));
        Assert.True((await routine.WaitAsync(timeout, token)).DeferredNoAudio);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownWaitsForInFlightAdjustmentAndRejectsLaterChanges(bool saturated)
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var token = TestContext.Current.CancellationToken;
        async Task StopWhileWritingAsync()
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            Task writer = Task.Run(() =>
            {
                lock (audio.MixLock)
                {
                    entered.SetResult();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
                }
            }, token);
            Task stop;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                stop = audio.StopMixBalanceAsync();
                Assert.False(stop.IsCompleted);
            }
            finally
            {
                release.Set();
                await writer;
            }
            await stop.WaitAsync(TimeSpan.FromSeconds(5), token);
        }
        if (saturated) await CoreAudioWorkerIsolationCollection.WithFullQueueAsync(StopWhileWritingAsync);
        else await StopWhileWritingAsync();
        Assert.Equal("busy", await audio.ApplyMixBalanceAsync([], [], 20, false, token));
        Assert.Equal("busy", await audio.ApplyMixBalanceAsync([], [], -5, true, token));
        Assert.True(audio.StopMixBalanceAsync().IsCompletedSuccessfully);
    }
}

public sealed class MixBalanceTests
{
    private sealed class Session(uint pid, string instance, float initial) : IRoutineAppAudioSession
    {
        public uint ProcessId => pid;
        public string DeviceId { get; init; } = "output";
        public string SessionId { get; init; } = "family";
        public string InstanceId => instance;
        public bool IsExpired { get; set; }
        public bool FailExpirationRead { get; set; }
        public bool ReadExpired() => FailExpirationRead ? throw new InvalidOperationException("State unavailable") : IsExpired;
        public bool IsActive { get; set; } = true;
        public float Volume
        {
            get
            {
                if (!FailNextRead) return field;
                FailNextRead = false;
                throw new InvalidOperationException("Session temporarily unavailable");
            }
            set
            {
                if (Reject || RejectNext) { RejectNext = false; throw new InvalidOperationException(); }
                field = value;
                AfterWrite?.Invoke();
            }
        } = initial;
        public bool Mute
        {
            get => FailMuteRead ? throw new InvalidOperationException("Mute unavailable") : field;
            set;
        }
        public bool FailMuteRead { get; init; }
        public bool Reject { get; set; }
        public bool RejectNext { get; set; }
        public bool FailNextRead { get; set; }
        public Action? AfterWrite { get; set; }
        public void Dispose() { }
    }

    private readonly MixBalanceEngine _engine = new();
    private readonly Session _game = new(1, "game", 0.8f) { Mute = true };
    private readonly Session _chat = new(2, "chat", 0.6f);
    private string Apply(int value, bool relative = false) =>
        _engine.Apply([_game, _chat], ["game"], ["chat"], value, relative, static pid => pid == 1 ? "game" : "chat");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PermanentFadeReservesItsSessionUntilCompletionOrDisposal(bool finish)
    {
        using (var ramps = new RoutineVolumeRamps(Logger.Instance))
        {
            var result = RoutineAppSessionAudioService.ApplyToSessions(() => [_game], Logger.Instance, 25,
                RoutineMuteAction.Unchanged, false, "mix-fade", fadeMilliseconds: 1, ramps: ramps);
            Assert.True(result.Success);
            Assert.Null(result.Change);
            Assert.Equal("unavailable", Apply(50));
            if (finish) Assert.True(ramps.Play(TestContext.Current.CancellationToken));
        }
        Assert.Equal("applied", Apply(50));
        Assert.Equal("applied", Apply(0));
        Assert.Equal(finish ? 0.25f : 0.8f, _game.Volume);
    }

    [Fact]
    public void RelativeMovementUsesOriginalLevelsAndNeverChangesMute()
    {
        Assert.Equal("applied", Apply(50));
        Assert.Equal(0.4f, _game.Volume);
        Assert.Equal("applied", Apply(100, true));
        Assert.Equal(0, _game.Volume);
        Assert.Equal("applied", Apply(-75));
        Assert.Equal(0.8f, _game.Volume);
        Assert.Equal(0.15f, _chat.Volume);
        Assert.Equal("applied", Apply(0));
        Assert.Equal(0.6f, _chat.Volume);
        Assert.True(_game.Mute);
        Assert.Null(_engine.Processes);
    }

    [Theory]
    [InlineData(-100, 150, 50)]
    [InlineData(100, -200, -100)]
    [InlineData(-100, int.MaxValue, 100)]
    [InlineData(100, int.MinValue, -100)]
    public void CoalescedTurnsCanCrossTheFullBalanceRange(int start, int turn, int expected)
    {
        Assert.Equal("applied", Apply(start));
        Assert.Equal("applied", Apply(turn, true));
        Assert.Equal(expected, _engine.Offset);
        Assert.Equal("applied", Apply(0));
        Assert.Equal(0.8f, _game.Volume);
        Assert.Equal(0.6f, _chat.Volume);
    }

    [Fact]
    public void InactiveOrMissingSideDoesNotStart()
    {
        _game.IsActive = false;
        Assert.Equal("unavailable", Apply(-50));
        Assert.Equal(0.6f, _chat.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ManualEditWinsAndOtherSideRestores(bool editedReducedSide)
    {
        Apply(60);
        (editedReducedSide ? _game : _chat).Volume = 0.31f;
        Assert.Equal("changed", Apply(0, true));
        Assert.Equal(editedReducedSide ? 0.31f : 0.8f, _game.Volume);
        Assert.Equal(editedReducedSide ? 0.6f : 0.31f, _chat.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Fact]
    public void NewInstanceInTheSameProcessCannotClaimARestore()
    {
        Apply(50);
        var replacement = new Session(1, "replacement", 0.4f);
        Assert.Equal("changed", _engine.Apply([replacement, _chat], ["game"], ["chat"], 0, false, _ => null));
        _engine.Recovery.Check([replacement], (_, _) => "game", _ => true);
        Assert.Equal(0.4f, replacement.Volume);
        Assert.False(_engine.Recovery.Pending);
        Assert.Equal(0, _engine.Offset);
    }

    [Fact]
    public void AdditionalSessionStaysIndependentUntilBalanceIsReapplied()
    {
        Apply(50);
        var other = new Session(1, "second", 0.7f) { SessionId = "another" };
        string Set(int value) => _engine.Apply([_game, other, _chat], ["game"], ["chat"], value, false,
            static pid => pid == 1 ? "game" : "chat");
        Assert.Equal("applied", Set(25));
        Assert.Equal(0.7f, other.Volume);
        Assert.Equal("applied", Set(0));
        Assert.Equal("applied", Set(50));
        Assert.Equal(0.35f, other.Volume);
        Assert.Equal("applied", Set(0));
        Assert.Equal(0.7f, other.Volume);
    }

    [Fact]
    public void MissingSessionGetsOneVerifiedRestoreOnly()
    {
        Apply(50);
        Assert.Equal("changed", _engine.Apply([_chat], ["game"], ["chat"], 0, true, _ => null));
        var replacement = new Session(3, "fresh", 0.4f) { Mute = true };
        _engine.Recovery.Check([], (_, _) => null, _ => true);
        Assert.True(_engine.Recovery.Pending);
        _engine.Recovery.Check([replacement], (_, since) => since > 0 ? "GAME" : null, pid => pid == 1);
        Assert.Equal(0.8f, replacement.Volume);
        Assert.True(replacement.Mute);
        Assert.False(_engine.Recovery.Pending);
        Assert.Equal(0, _engine.Offset);
    }

    [Theory]
    [InlineData("mute")]
    [InlineData("volume")]
    [InlineData("different-app")]
    [InlineData("old-process")]
    [InlineData("parallel")]
    [InlineData("ambiguous")]
    [InlineData("inactive")]
    [InlineData("failed")]
    public void UnverifiedReturnsAreNeverRetried(string reason)
    {
        Apply(50);
        _engine.Apply([_chat], ["game"], ["chat"], 0, true, _ => null);
        var replacement = new Session(3, "new", reason == "volume" ? 0.3f : 0.4f)
        {
            Mute = reason != "mute",
            IsActive = reason != "inactive",
            Reject = reason == "failed"
        };
        var previous = replacement.Volume;
        _engine.Recovery.Check(reason == "ambiguous" ? [replacement, new Session(4, "other", 0.4f)] : [replacement],
            (_, _) => reason switch { "different-app" => "other", "old-process" => null, _ => "game" },
            _ => reason != "parallel");
        Assert.Equal(previous, replacement.Volume);
        Assert.False(_engine.Recovery.Pending);
    }

    [Fact]
    public void WrongDeviceOrFamilyDoesNotMatchAndLateReturnExpires()
    {
        using var clock = new ManualTimeProvider();
        var recovery = new MixBalanceRecovery(clock);
        recovery.Remember(new("output", "family", "game"), 1, 0, 0.4f, 0.8f, false);
        var other = new Session(3, "different", 0.4f) { DeviceId = "other" };
        var independent = new Session(3, "second", 0.4f) { SessionId = "other" };
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        recovery.Check([other, independent], (_, _) => "game", _ => true);
        Assert.True(recovery.Pending);
        Assert.Equal(0.4f, other.Volume);
        Assert.Equal(0.4f, independent.Volume);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var late = new Session(3, "fresh", 0.4f);
        recovery.Check([late], (_, _) => "game", _ => true);
        Assert.False(recovery.Pending);
        Assert.Equal(0.4f, late.Volume);
    }

    [Fact]
    public void RecoveryExpiresEvenIfClockAdvancesWhileVerifyingThePlayer()
    {
        using var clock = new ManualTimeProvider();
        var recovery = new MixBalanceRecovery(clock);
        recovery.Remember(new("output", "family", "game"), 1, 0, 0.4f, 0.8f, false);
        var candidate = new Session(3, "fresh", 0.4f);
        recovery.Check([candidate], (_, _) =>
        {
            clock.Advance(TimeSpan.FromMinutes(30));
            return "game";
        }, _ => true);
        Assert.False(recovery.Pending);
        Assert.Equal(0.4f, candidate.Volume);
    }

    [Fact]
    public void RoutineHandoffChecksForAnInheritedLevelBeforeAndAfterTheMonitorDetectsExit()
    {
        Assert.Equal("applied", Apply(50));
        Assert.True(_engine.ShouldYield([2], _ => false, _ => null));
        Assert.False(_engine.ShouldYield([3], _ => false, _ => long.MaxValue));
        Assert.True(_engine.ShouldYield([3], pid => pid == 1, _ => long.MaxValue));

        Assert.Equal("changed", _engine.Apply([_chat], [], [], 0, false, _ => null));
        Assert.True(_engine.Recovery.Pending);
        Assert.False(_engine.ShouldYield([3], _ => true, _ => 1));
        Assert.False(_engine.ShouldYield([3], _ => true, _ => null));
        Assert.False(_engine.ShouldYield([1], _ => true, _ => long.MaxValue));
        Assert.True(_engine.ShouldYield([3], _ => true, _ => long.MaxValue));

        var replacement = new Session(3, "fresh", 0.4f) { Mute = true };
        _engine.Recovery.Check([replacement], (_, _) => "game", _ => true);
        Assert.Equal(0.8f, replacement.Volume);
        Assert.False(_engine.ShouldYield([3], _ => true, _ => long.MaxValue));
    }

    [Fact]
    public void RepeatedKeyWhileAPlayerIsMissingDoesNotCancelRecovery()
    {
        Assert.Equal("applied", Apply(50));
        string Key() => _engine.Apply([_chat], ["game"], ["chat"], 5, true, _ => "chat");
        Assert.Equal("changed", Key());
        Assert.Equal("unavailable", Key());
        Assert.True(_engine.Recovery.Pending);
        var replacement = new Session(3, "fresh", 0.4f) { Mute = true };
        _engine.Recovery.Check([replacement], (_, _) => "game", _ => true);
        Assert.Equal(0.8f, replacement.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Fact]
    public void FailedReadBeforeFirstWritePreservesPendingRecovery()
    {
        Assert.Equal("applied", Apply(50));
        Assert.Equal("changed", _engine.Apply([_chat], [], [], 0, false, _ => null));
        var other = new Session(4, "music", 1) { SessionId = "another", FailMuteRead = true };
        Assert.Equal("failed", _engine.Apply([other, _chat], ["music"], ["chat"], 25, false,
            static pid => pid == 4 ? "music" : "chat"));
        Assert.Equal(1, other.Volume);
        Assert.Equal(0, _engine.Offset);
        var replacement = new Session(3, "fresh", .4f) { Mute = true };
        _engine.Recovery.Check([replacement], (_, _) => "game", _ => true);
        Assert.Equal(.8f, replacement.Volume);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0f)]
    public void StartingANewBalanceRetiresAnyPendingRecovery(float initial)
    {
        Assert.Equal("applied", Apply(50));
        Assert.Equal("changed", _engine.Apply([_chat], [], [], 0, false, _ => null));
        Assert.True(_engine.Recovery.Pending);
        var other = new Session(4, "music", initial) { SessionId = "another" };
        Assert.Equal("applied", _engine.Apply([other, _chat], ["music"], ["chat"], 25, false,
            static pid => pid == 4 ? "music" : "chat"));
        Assert.False(_engine.Recovery.Pending);
        Assert.Equal(initial * 0.75f, other.Volume);
    }

    [Fact]
    public void MultipleOriginalInstancesInOneFamilyDisableReplacementRecovery()
    {
        var other = new Session(1, "second", 0.7f);
        Assert.Equal("applied", _engine.Apply([_game, other, _chat], ["game"], ["chat"], 50, false,
            static pid => pid == 1 ? "game" : "chat"));
        Assert.Equal("changed", _engine.Apply([_chat], [], [], 0, false, _ => null));
        Assert.False(_engine.Recovery.Pending);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(60, false)]
    public void PartialScanPreservesTheActivePairUntilAVerifiedCheck(int value, bool relative)
    {
        Assert.Equal("applied", Apply(50));
        int writes = 0;
        _game.AfterWrite = () => writes++;
        foreach (Session survivor in new[] { _game, _chat })
        {
            Assert.Equal("failed", _engine.Apply([survivor], ["game"], ["chat"], value, relative,
                _ => null, inventoryComplete: false));
            Assert.Equal(50, _engine.Offset);
            Assert.False(_engine.Recovery.Pending);
            Assert.Equal(.4f, _game.Volume);
        }
        Assert.Equal(0, writes);
        Assert.Equal("applied", Apply(0));
        Assert.Equal(.8f, _game.Volume);
    }

    [Fact]
    public void UnreadableSessionStateDoesNotLookLikeAnExit()
    {
        Assert.Equal("applied", Apply(50));
        _chat.FailExpirationRead = true;
        Assert.Equal("failed", Apply(0, relative: true));
        Assert.Equal(50, _engine.Offset);
        Assert.Equal(.4f, _game.Volume);
        _chat.FailExpirationRead = false;
        _chat.IsExpired = true;
        Assert.Equal("changed", Apply(0, relative: true));
        Assert.Equal(0, _engine.Offset);
        Assert.Equal(.8f, _game.Volume);
    }

    [Fact]
    public void IncompleteScanBlocksNewBalanceButAllowsVerifiedPairAndExplicitCenter()
    {
        string Step(int value) => _engine.Apply([_game, _chat], ["game"], ["chat"], value, false,
            static pid => pid == 1 ? "game" : "chat", inventoryComplete: false);
        Assert.Equal("failed", Step(50));
        Assert.Equal(.8f, _game.Volume);
        Assert.Equal("applied", Apply(50));
        Assert.Equal("applied", Step(75));
        Assert.Equal(.2f, _game.Volume);
        Assert.Equal("changed", _engine.Apply([_game], [], [], 0, false, _ => null, inventoryComplete: false));
        Assert.Equal(.8f, _game.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IncompleteCenterRetriesOnlyMissingLoweredInstancesAndHonorsManualChanges(bool edited)
    {
        Assert.Equal("applied", Apply(50));
        Assert.False(_engine.NeedsCenterRetry([_game], 0, false));
        Assert.False(_engine.NeedsCenterRetry([_chat], 0, true));
        Assert.True(_engine.NeedsCenterRetry([_chat], -50, true));
        Assert.True(_engine.NeedsCenterRetry([_chat], 0, false));
        if (edited) _game.Volume = .3f;
        int writes = 0;
        _game.AfterWrite = () => writes++;
        Assert.Equal(edited ? "changed" : "applied",
            _engine.Apply([_chat, _game, _chat], [], [], 0, false, _ => null, inventoryComplete: false));
        Assert.Equal(edited ? .3f : .8f, _game.Volume);
        Assert.Equal(edited ? 0 : 1, writes);
        Assert.Equal(0, _engine.Offset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedReadBeforeAdjustmentPreservesTheActiveBalance(bool throws)
    {
        Assert.Equal("applied", Apply(50));
        int writes = 0;
        _game.AfterWrite = () => writes++;
        if (throws) _chat.FailNextRead = true;
        else _chat.Volume = float.NaN;
        Assert.Equal("failed", Apply(60));
        Assert.Equal(0, writes);
        Assert.Equal(50, _engine.Offset);
        Assert.Equal(.4f, _game.Volume);
        _chat.Volume = .6f;
        Assert.Equal("applied", Apply(0));
        Assert.Equal(.8f, _game.Volume);
    }

    [Fact]
    public void FailedGroupWriteRollsBackUnaffectedMembers()
    {
        var other = new Session(1, "other", 0.75f) { Reject = true };
        Assert.Equal("failed", _engine.Apply([_game, other, _chat], ["game"], ["chat"], 40, false,
            static pid => pid == 1 ? "game" : "chat"));
        Assert.Equal(0.8f, _game.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FailedStepRestoresOnlyThePreviousOrJustWrittenLevel(bool changed, bool manual)
    {
        Assert.Equal("applied", Apply(30));
        if (changed)
        {
            _game.AfterWrite = () =>
            {
                _game.AfterWrite = null;
                if (manual) _game.Volume = .19f;
                throw new InvalidOperationException();
            };
        }
        else _game.RejectNext = true;
        Assert.Equal("failed", Apply(60));
        Assert.Equal(manual ? .19f : .8f, _game.Volume, 5);
        Assert.Equal(0, _engine.Offset);
        Assert.False(_engine.Recovery.Pending);
    }

    [Fact]
    public void MemberChangesEndTheOldBalance()
    {
        Apply(-70);
        Assert.Equal("changed", _engine.Apply([_game, _chat], ["new"], ["chat"], 20, false, _ => null));
        Assert.Equal(0.6f, _chat.Volume);
        Assert.Equal(0, _engine.Offset);
    }

    [Fact]
    public void StableGroupSelectorNeverResolvesOverlappingOrMissingTargets()
    {
        var group = new SpecificAppHotkeys("Games", Members: [@"C:\One.exe", @"C:\Two.exe"]);
        var pair = new MixBalanceSettings("id:" + group.GroupId, @"C:\ONE.exe");
        Assert.False(pair.TryResolve([group], out _, out _));
        Assert.False(pair.TryResolve([], out _, out _));
        var saved = pair with { Right = @"C:\Chat.exe", FavorLeft = "Ctrl+F1", FavorRight = "Ctrl+F2", Reset = "Ctrl+F3" };
        Assert.True(saved.TryResolve([group with { Target = "New" }], out _, out _));
        Assert.False(saved.TryResolve([group, group with { Target = "Duplicate" }], out _, out _));
        Assert.False(saved.TryResolve([group with { Members = [@"C:\One.exe", @"C:\ONE.exe"] }], out _, out _));
        Assert.True(saved.TryResolve([group with { Members = [@" C:\One.exe ", @"C:\Two.exe"] }], out var left, out _));
        Assert.Contains(@"C:\One.exe", left);
        var settings = new Settings();
        settings.Hotkeys.Volume.MixBalance = saved;
        settings.Hotkeys.Volume.SpecificApps = [group, new(@"C:\Music.exe", "Ctrl+F4")];
        var bindings = SpecificAppBinding.Enumerate(settings.Clone()).ToArray();
        Assert.Equal(4, bindings.Select(b => b.Id).Distinct().Count());
        Assert.All(bindings, b => Assert.Equal(b.Direction != 0, SpecificAppBinding.IsVolumeStep(b.Id)));
    }

    [Theory]
    [InlineData("mix reset --json --redact", true)]
    [InlineData("mix set -100", true)]
    [InlineData("mix adjust +2 --json --redact", true)]
    [InlineData("mix adjust 0", false)]
    [InlineData("mix get 1", false)]
    [InlineData("mix set 101", false)]
    [InlineData("mix set -0.5", false)]
    [InlineData("open mixer", true)]
    [InlineData("open mix", true)]
    [InlineData("open arbitrary", false)]
    [InlineData("target adjust foreground +2 --json --redact", true)]
    [InlineData("target adjust master -2", false)]
    [InlineData("target mute mic on", false)]
    [InlineData("target adjust output -2 --json --redact", true)]
    [InlineData("target adjust input +0.1", true)]
    [InlineData("target adjust INPUT -100 --json --redact", true)]
    [InlineData("target adjust input 0", false)]
    [InlineData("target adjust input +0.01", false)]
    [InlineData("target adjust input -100.1", false)]
    [InlineData("target mute input toggle", true)]
    [InlineData("target mute input off", true)]
    [InlineData("target mute input 1", false)]
    [InlineData("target mute input off --device other", false)]
    [InlineData("target adjust OUTPUT +0.1", true)]
    [InlineData("target adjust output -0.01", false)]
    [InlineData("target adjust output +100.1", false)]
    [InlineData("target adjust output 0", false)]
    [InlineData("target mute output toggle", true)]
    [InlineData("target mute output off --json", true)]
    [InlineData("target mute output on", true)]
    [InlineData("target mute output 1", false)]
    [InlineData("target mute output toggle --device other", false)]
    [InlineData(@"target mute C:\Music.exe toggle --json --redact", true)]
    [InlineData("target mute Music.exe off", false)]
    [InlineData("target mute foreground", false)]
    [InlineData("target adjust foreground 0", false)]
    public void ParseControllerCommands(string input, bool valid) =>
        Assert.Equal(valid, CliCommand.TryParse(input.Split(' '), out _, out _));

    [Theory]
    [InlineData("output", "adjust", "-2", CliAction.TargetAdjust)]
    [InlineData("input", "adjust", "+2", CliAction.TargetAdjust)]
    [InlineData("output", "mute", "toggle", CliAction.TargetMute)]
    [InlineData("input", "mute", "on", CliAction.TargetMute)]
    public void EndpointControlsRoundTripAndRequireRunningDesktop(string key, string verb, string value, CliAction action)
    {
        Assert.True(CliCommand.TryParse(["target", verb, key, value, "--json", "--redact"], out var command, out var error), error);
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        Assert.Equal(action, forwarded.Action);
        Assert.True(CliHostUtilities.IsUiOnlyAction(forwarded.Action));
        Assert.Equal(key, forwarded.Key);
        Assert.True(CliCommand.ValidCreatorRequest(forwarded.Action, forwarded.Key, forwarded.Value));
        Assert.Equal(value, forwarded.Value);
        Assert.True(forwarded.RedactOutput && forwarded.JsonOutput);
    }

    [Fact]
    public void WatchPublishesOnlyTheOffset()
    {
        var previous = new WatchState(null, null, false, []);
        var next = previous with { MixOffset = 50 };
        Assert.Equal(["mix"], WatchStream.Changes(previous, next));
        Assert.Equal(50, CliOutputFormatter.RedactWatchState(next, new byte[32]).MixOffset);
        Assert.True(WatchStream.TryParseOptions(["watch", "--json", "--events", "mix"], out _, out _));
    }
}
