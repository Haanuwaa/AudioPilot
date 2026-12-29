using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioChangeJournalTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    private sealed class Session(uint id, string instance, float volume) : IRoutineAppAudioSession
    {
        public uint ProcessId => id;
        public string InstanceId => instance;
        public bool IsExpired { get; set; }
        public float Volume { get; set; } = volume;
        public bool Mute { get; set; } = true;
        public void Dispose() { }
    }

    private static AudioEdit Volume(float from, float to) =>
        new(AudioEditKind.Sessions, true, Levels: [new(7, "unique", from, to)]);

    [Fact]
    public void IncompleteReceiptsCannotHideOrBreakValidUndoEntries()
    {
        var history = new AudioChangeJournal();
        var valid = Volume(.8f, .4f);
        history.Record(valid);
        history.Record(new(AudioEditKind.Device, true, "output"));
        history.Record(new(AudioEditKind.OutputVolume, true));
        history.Record(new(AudioEditKind.Sessions, true));
        history.Record(new(AudioEditKind.Route, true, "output"));

        history.DefaultChanged(DataFlow.Render, Role.Multimedia, "new");
        Assert.Same(valid, Assert.Single(history.Snapshot(latestOnly: true)));
    }

    [Fact]
    public void OnlyAdjacentContinuousEditsCombineAndEachReceiptWorksOnce()
    {
        var clock = new Clock();
        var history = new AudioChangeJournal(clock);
        var first = Volume(.8f, .6f);
        history.Record(first);
        clock.Milliseconds = 900;
        history.Record(Volume(.6f, .3f));
        Assert.False(history.TryClaim(first));
        var combined = Assert.Single(history.Snapshot());
        Assert.Equal(new VolumeEdit(7, "unique", .8f, .3f), Assert.Single(combined.Levels!));
        history.Record(Volume(.2f, .7f));
        Assert.Equal(2, history.Snapshot().Length);
        clock.Milliseconds += 901;
        history.Record(Volume(.7f, .8f));
        Assert.Equal(3, history.Snapshot().Length);
        Assert.False(history.TryClaim(combined with { }));
        Assert.False(history.TryClaim(combined));
        for (int i = 0; i < 2; i++)
        {
            var next = Assert.Single(history.Snapshot(latestOnly: true));
            Assert.True(history.TryClaim(next));
            Assert.Empty(history.Snapshot(latestOnly: true));
            history.ConfirmRestored(next);
        }
        Assert.True(history.TryClaim(combined));
        Assert.False(history.TryClaim(combined));
        history.Clear();
        Assert.Empty(history.Snapshot());
    }

    [Fact]
    public void GroupUndoCannotBypassANewerEditToOneMemberEvenIfTheValueMatchesAgain()
    {
        var journal = new AudioChangeJournal();
        var group = new AudioEdit(AudioEditKind.Sessions, true, Levels: [new(7, "unique", .7f, .4f), new(2, "other", .8f, .3f)]);
        journal.Record(group);
        journal.Record(Volume(.6f, .4f));
        journal.Record(Volume(.9f, float.NaN));
        journal.Record(Volume(-.1f, .4f));
        Assert.Single(journal.Snapshot(latestOnly: true));
        Assert.False(journal.TryClaim(group));
        Assert.Equal(2, journal.Snapshot().Length);
    }

    [Fact]
    public void FailedUndoNeverExposesAnOlderValueOrMergesIntoTheNextEdit()
    {
        var history = new AudioChangeJournal(new Clock());
        var older = Volume(.9f, .7f);
        var failed = Volume(.2f, .7f);
        var unrelated = new AudioEdit(AudioEditKind.OutputMute, true, Mutes: [new(0, "out", true, .4f)]);
        history.Record(older);
        history.Record(unrelated);
        history.Record(failed);
        Assert.True(history.TryClaim(failed));
        Assert.False(history.TryClaim(failed));
        Assert.False(history.TryClaim(older));
        Assert.Same(unrelated, Assert.Single(history.Snapshot(latestOnly: true)));
        var fresh = Volume(.7f, .4f);
        history.Record(fresh);
        Assert.Equal(.7f, Assert.Single(fresh.Levels!).Before);
        Assert.True(history.TryClaim(fresh));
        history.ConfirmRestored(fresh);
        Assert.False(history.IsCurrent(older));
    }

    [Fact]
    public void MatchingInputAndOutputIdsDoNotMerge()
    {
        var journal = new AudioChangeJournal(new Clock());
        var output = Volume(.8f, .6f);
        var input = Volume(.6f, .3f) with { Playback = false };
        journal.Record(output);
        journal.Record(input);
        Assert.Equal([input, output], journal.Snapshot(latestOnly: true));
        Assert.True(journal.TryClaim(output));
        Assert.True(journal.TryClaim(input));
    }

    [Fact]
    public void CapacityAndExpirationAreEnforcedEvenWithoutReadingTheList()
    {
        var clock = new Clock();
        var history = new AudioChangeJournal(clock);
        var first = Volume(.1f, .2f);
        history.Record(first);
        for (int i = 0; i < 20; i++) history.Record(Volume(.1f, .2f));
        Assert.False(history.TryClaim(first));
        var edits = history.Snapshot();
        Assert.Equal(20, edits.Length);
        clock.Milliseconds = 300000;
        Assert.False(history.TryClaim(edits[0]));
        Assert.Empty(history.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VerifiedScopeDistinguishesExcludedRolesFromUnchangedAssignments(bool output)
    {
        using var receipt = ManualSwitchReceipt.Begin(output, "switch");
        Dictionary<Role, string?> originals = new() { [Role.Multimedia] = "old", [Role.Console] = "OLD" };
        ManualSwitchReceipt.Capture(output, "target", originals);
        Assert.Equal(default, ManualSwitchReceipt.TakeScope(!output));
        var excluded = ManualSwitchReceipt.TakeScope(output);
        Assert.True(excluded.CommunicationsExcluded);
        Assert.Null(excluded.PreviousDevice);
        Assert.Equal(default, ManualSwitchReceipt.TakeScope(output));

        originals[Role.Communications] = "target";
        ManualSwitchReceipt.Capture(output, "target", originals);
        var all = ManualSwitchReceipt.TakeScope(output);
        Assert.False(all.CommunicationsExcluded);
        Assert.Equal("old", all.PreviousDevice);
        Assert.Equal("target", all.Destination);

        originals[Role.Console] = "other";
        ManualSwitchReceipt.Capture(output, "target", originals);
        Assert.Equal(default, ManualSwitchReceipt.TakeScope(output));
        originals[Role.Console] = originals[Role.Multimedia] = "TARGET";
        ManualSwitchReceipt.Capture(output, "target", originals);
        Assert.Equal(default, ManualSwitchReceipt.TakeScope(output));
    }

    [Fact]
    public async Task OnlyCompletedManualSwitchesAreIncludedAndNewerRoleChangesInvalidateThem()
    {
        var history = new AudioChangeJournal();
        Dictionary<Role, string?> originals = new() { [Role.Console] = "dac", [Role.Multimedia] = "new" };
        using (ManualSwitchReceipt.Begin(true, "cancelled")) ManualSwitchReceipt.Capture(true, "new", originals);
        Assert.Empty(history.Snapshot());
        using (var receipt = ManualSwitchReceipt.Begin(true, "manual"))
        {
            await Task.Run(() => ManualSwitchReceipt.Capture(true, "new", originals), TestContext.Current.CancellationToken);
            receipt.Commit(history);
        }
        history.DefaultChanged(DataFlow.Render, Role.Console, "new");
        history.DefaultChanged(DataFlow.Render, Role.Multimedia, "other");
        history.DefaultChanged(DataFlow.Capture, Role.Console, "other");
        var edit = Assert.Single(history.Snapshot());
        Assert.Equal("manual", edit.OperationId);
        Assert.Equal(new RoleEdit(Role.Console, "dac"), Assert.Single(edit.Roles!));
        history.DefaultChanged(DataFlow.Render, Role.Console, "other");
        history.DefaultChanged(DataFlow.Render, Role.Console, "new");
        Assert.False(history.TryClaim(edit));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoleEngineOnlyRecordsRolesThatActuallyChanged(bool output)
    {
        Dictionary<Role, string?> devices = new() { [Role.Console] = "old", [Role.Multimedia] = "target" };
        void Set(string device, Role role) => devices[role] = device;
        string? Read(Role role) => devices[role];
        var history = new AudioChangeJournal();
        using var receipt = ManualSwitchReceipt.Begin(output, "switch");
        var token = TestContext.Current.CancellationToken;
        bool success = output
            ? await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", [Role.Console, Role.Multimedia],
                Set, Read, Logger.Instance, "switch", "test", cancellationToken: token)
            : await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Microphone", [Role.Console, Role.Multimedia],
                Set, Read, Logger.Instance, "switch", "test", false, false, cancellationToken: token);
        Assert.True(success);
        receipt.Commit(history);
        var edit = Assert.Single(history.Snapshot());
        Assert.Equal(output, edit.Playback);
        Assert.Equal(new RoleEdit(Role.Console, "old"), Assert.Single(edit.Roles!));
    }

    [Theory]
    [InlineData(Role.Console, true, false)]
    [InlineData(Role.Multimedia, true, false)]
    [InlineData(Role.Multimedia, true, true)]
    [InlineData(Role.Console, false, false)]
    public void DeviceUndo_RestoresCommunicationsEvenWhenWindowsMovesBothRegularRoles(Role first, bool linked, bool callsInMiddle)
    {
        Role second = first == Role.Console ? Role.Multimedia : Role.Console;
        RoleEdit calls = new(Role.Communications, "calls");
        RoleEdit[] roles = callsInMiddle
            ? [new(first, "speakers"), calls, new(second, "speakers")]
            : [new(first, "speakers"), new(second, "speakers"), calls];
        var current = roles.ToDictionary(r => r.Role, _ => "headset");
        List<Role> writes = [];
        var edit = new AudioEdit(AudioEditKind.Device, true, "headset", Roles: roles);
        bool restored = AudioDeviceService.RestoreDefaultRoles(edit, () => true, _ => true,
            role => current[role], (id, role) =>
            {
                writes.Add(role);
                current[role] = id;
                if (linked && role == first) current[second] = id;
            });
        Assert.True(restored);
        Assert.All(roles, r => Assert.Equal(r.Previous, current[r.Role]));
        Assert.Equal(linked ? [first, Role.Communications] : new[] { first, second, Role.Communications }, writes);
    }

    [Theory]
    [InlineData(Role.Multimedia, "manual", "speakers")]
    [InlineData(Role.Multimedia, "speakers", "different")]
    [InlineData(Role.Communications, "speakers", "speakers")]
    public void DeviceUndo_StopsOnAnUnrelatedChange(Role next, string actual, string previous)
    {
        RoleEdit[] roles = [new(Role.Console, "speakers"), new(next, previous)];
        var current = roles.ToDictionary(r => r.Role, _ => "headset");
        List<Role> writes = [];
        var edit = new AudioEdit(AudioEditKind.Device, true, "headset", Roles: roles);
        Assert.False(AudioDeviceService.RestoreDefaultRoles(edit, () => true, _ => true,
            role => current[role], (id, role) =>
            {
                writes.Add(role);
                current[role] = id;
                current[next] = actual;
            }));
        Assert.Equal([Role.Console], writes);
        Assert.Equal(actual, current[next]);
    }

    [Fact]
    public void DeviceUndo_DoesNotReportSuccessIfALaterWriteChangesAnEarlierRole()
    {
        var edit = new AudioEdit(AudioEditKind.Device, true, "headset",
            Roles: [new(Role.Console, "dac"), new(Role.Multimedia, "dac"), new(Role.Communications, "calls")]);
        string regular = "headset", communications = "headset";
        List<Role> writes = [];
        bool restored = AudioDeviceService.RestoreDefaultRoles(edit, () => true, _ => true,
            role => role == Role.Communications ? communications : regular,
            (id, role) =>
            {
                writes.Add(role);
                if (role == Role.Communications)
                {
                    communications = id;
                    regular = "manual";
                }
                else regular = id;
            });

        Assert.False(restored);
        Assert.Equal([Role.Console, Role.Communications], writes);
        Assert.Equal("manual", regular);
    }

    [Fact]
    public void DeviceUndo_LinkedReadbackCannotBypassRecordingSafeguards()
    {
        var edit = new AudioEdit(AudioEditKind.Device, false, "headset",
            Roles: [new(Role.Console, "mic"), new(Role.Multimedia, "mic"), new(Role.Communications, "calls")]);
        string current = "headset";
        List<Role> writes = [];
        Assert.False(AudioDeviceService.RestoreDefaultRoles(edit, () => true, role => role.Role != Role.Multimedia,
            _ => current, (id, role) => { writes.Add(role); current = id; }));
        Assert.Equal([Role.Console], writes);
    }

    [Fact]
    public void GroupUndoChecksEveryIdentityAndValueBeforeWritingAndPreservesMutes()
    {
        using var a = new Session(1, "a", .2f);
        using var b = new Session(2, "b", .9f);
        using var reused = new Session(2, "other", .3f);
        VolumeEdit[] edits = [new(1, "a", .7f, .2f), new(2, "b", .8f, .3f)];
        Assert.False(AudioDeviceService.RestoreSessionLevels(edits, [a, b], () => true));
        Assert.False(AudioDeviceService.RestoreSessionLevels(edits, [a, reused], () => true));
        b.Volume = .3f;
        b.IsExpired = true;
        Assert.False(AudioDeviceService.RestoreSessionLevels(edits, [a, b], () => true));
        b.IsExpired = false;
        Assert.False(AudioDeviceService.RestoreSessionLevels(edits, [a, b], () => false));
        Assert.Equal(.2f, a.Volume);
        Assert.True(AudioDeviceService.RestoreSessionLevels(edits, [a, b], () => true));
        Assert.Equal(.7f, a.Volume);
        Assert.Equal(.8f, b.Volume);
        Assert.True(a.Mute && b.Mute);
    }

    [Fact]
    public void RepeatedShortcutsCombineWithoutSwallowingMixerEdits()
    {
        var history = new AudioChangeJournal(new Clock());
        history.Record(Volume(.8f, .6f) with { Source = AudioEditSource.Shortcut });
        history.Record(Volume(.6f, .4f) with { Source = AudioEditSource.Shortcut });
        var combined = Assert.Single(history.Snapshot());
        Assert.Equal(new VolumeEdit(7, "unique", .8f, .4f), Assert.Single(combined.Levels!));
        var slider = Volume(.4f, .3f) with { Source = AudioEditSource.Mixer };
        history.Record(slider);
        Assert.Equal([slider, combined], history.Snapshot());
        Assert.False(history.IsCurrent(combined));
        Assert.True(history.IsCurrent(slider));
    }

    [Fact]
    public void MuteGroupsRequireAllCurrentTargetsAndExpireLikeVolume()
    {
        var clock = new Clock();
        var history = new AudioChangeJournal(clock);
        var capture = new MuteEditCapture();
        capture.Add(1, "a", true, true, .3f);
        capture.Add(2, "b", true, true, .5f);
        capture.Commit(history, AudioEditKind.AppMute, AudioEditSource.Mixer);
        var group = Assert.Single(history.Snapshot());
        Assert.True(group.Includes(2));
        var next = new AudioEdit(AudioEditKind.AppMute, true, Source: AudioEditSource.Shortcut, Mutes: [new(2, "B", false, .3f)]);
        history.Record(next);
        Assert.False(history.IsCurrent(group));
        Assert.False(history.TryClaim(group));
        Assert.Same(next, Assert.Single(history.Snapshot(latestOnly: true)));
        Assert.True(history.TryClaim(next));
        Assert.False(history.IsCurrent(group));
        history.ConfirmRestored(next);
        Assert.True(history.IsCurrent(group));
        clock.Milliseconds += 300000;
        Assert.False(history.IsCurrent(group));
    }

    [Fact]
    public void IncompleteAmbiguousOrNonPlaybackMutesNeverOfferUndo()
    {
        var history = new AudioChangeJournal();
        var capture = new MuteEditCapture();
        capture.Add(1, "a", true, true, .3f);
        capture.Add(2, "b", true, false, .3f);
        capture.Commit(history, AudioEditKind.AppMute, AudioEditSource.Mixer);
        capture = new MuteEditCapture();
        for (uint i = 1; i <= 129; i++) capture.Add(i, $"item{i}", true, true, .3f);
        capture.Commit(history, AudioEditKind.AppMute, AudioEditSource.Mixer);
        capture = new MuteEditCapture();
        capture.Add(1, "a", true, true, .3f);
        capture.Discard();
        capture.Commit(history, AudioEditKind.AppMute, AudioEditSource.Mixer);
        MuteEdit output = new(0, "dac", true, .6f);
        history.Record(new(AudioEditKind.OutputMute, false, Mutes: [output]));
        history.Record(new(AudioEditKind.AppMute, true, Mutes: [output]));
        history.Record(new(AudioEditKind.OutputMute, true, Mutes: [output, output with { Instance = "DAC" }]));
        history.Record(new(AudioEditKind.OutputMute, true, Mutes: [output with { Level = float.NaN }]));
        Assert.Empty(history.Snapshot());
        history.Record(new(AudioEditKind.OutputMute, true, Mutes: [output], Source: AudioEditSource.Tray));
        Assert.Equal(AudioEditSource.Tray, Assert.Single(history.Snapshot()).Source);
    }

    [Fact]
    public void MuteUndoPreflightsEveryMemberAndKeepsAnyLowerVolume()
    {
        using var a = new Session(1, "a", .2f);
        using var b = new Session(2, "b", .9f);
        using var reused = new Session(3, "b", .3f);
        MuteEdit[] edits = [new(1, "a", true, .2f), new(2, "b", true, .4f)];
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a, b], () => true));
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a], () => true));
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a, reused], () => true));
        b.Volume = .3f;
        b.IsExpired = true;
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a, b], () => true));
        b.IsExpired = false;
        b.Mute = false;
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a, b], () => true));
        b.Mute = true;
        Assert.False(AudioDeviceService.RestoreSessionMutes(edits, [a, b], () => false));
        Assert.True(a.Mute && b.Mute);
        Assert.True(AudioDeviceService.RestoreSessionMutes(edits, [a, b], () => true));
        Assert.False(a.Mute);
        Assert.False(b.Mute);
        Assert.Equal(.3f, b.Volume);
        Assert.True(AudioDeviceService.RestoreSessionMutes([new(2, "b", false, .1f)], [b], () => true));
        Assert.True(b.Mute);
        Assert.Equal(.3f, b.Volume);
    }

    [Fact]
    public void ExplanationsFollowActualRampProgress()
    {
        var ramp = new RoutineVolumeProgress(.8f);
        var record = new RoutineAppSessionRestoreRecord(42, "music", .8f, .2f, null, null, Progress: ramp, DuckPercent: 75);
        Assert.Null(RoutineOwnedLevel.Read(record)?.Reduction);
        ramp.Expected = .6f;
        Assert.Equal(25m, RoutineOwnedLevel.Read(record)?.Reduction);
        ramp.Expected = .2f;
        Assert.Equal(75m, RoutineOwnedLevel.Read(record)?.Reduction);
        ramp.Expected = null;
        Assert.Null(RoutineOwnedLevel.Read(record));
    }

    [Fact]
    public void ExplanationOnlyReportsOwnedReductionsAndDropsReleasedState()
    {
        using var music = new Session(42, "audio-state-test", .8f) { Mute = false };
        var result = RoutineAppSessionAudioService.ApplyToSessions(() => [music], Logger.Instance, 75m,
            RoutineMuteAction.Unchanged, captureRestore: true, operationId: "duck-test", duck: true);
        using var restoration = new RoutineAudioRestoration([result.Change!], Logger.Instance);
        Assert.True(restoration.HasTemporaryDuck);
        List<RoutineOwnedLevel> levels = [];
        restoration.CopyOwnedLevels(levels);
        var level = Assert.Single(levels);
        Assert.Equal(75m, level.Reduction);
        Assert.Equal(.8f, level.Before);
        Assert.Equal(.2f, level.Applied);
        restoration.Dispose();
        Assert.False(restoration.HasTemporaryDuck);
        levels.Clear();
        restoration.CopyOwnedLevels(levels);
        Assert.Empty(levels);
    }
}
