using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Audio;

public sealed class SpecificAppShortcutTests
{
    private const string Target = @"C:\Player\Music.exe";
    private const string Store = "Example.Music_abcdefgh12345!App";

    [Fact]
    public void SpecificApp_UsesFullIdentityAndLiveAncestry_WithoutExpandingToUnrelatedApps()
    {
        var target = new SpecificAppTarget(Target, 200);
        Dictionary<int, SpecificAppTarget.Identity> processes = new()
        {
            [10] = new(Target, 100, 1, null),
            [11] = new(@"C:\Other\Music.exe", 120, 10, null),
            [12] = new(@"C:\Player\Helper.exe", 130, 10, null),
            [13] = new(@"C:\Player\Music.exe", 170, 1, null),
            [14] = new(@"C:\Player\Helper.exe", 90, 10, null),
            [15] = new(Target, 201, 1, null),
            [16] = new(@"C:\Player\Helper.exe", 110, 10, Store),
        };
        bool Match(int pid) => target.Matches(pid, id => processes.GetValueOrDefault(id));
        Assert.True(Match(10));
        Assert.False(Match(11));
        Assert.True(Match(12));
        Assert.True(Match(13));
        Assert.False(Match(14));
        Assert.False(Match(15));
        Assert.False(Match(16));
        Assert.False(Match(99));
        Assert.True(target.IsCurrent(10, 100));
        Assert.False(target.IsCurrent(10, null));
        Assert.False(target.IsCurrent(10, 180));
    }

    [Fact]
    public void SpecificApp_PackagedTargetRequiresMatchingAppId()
    {
        var target = new SpecificAppTarget(Store, 200);
        Assert.True(target.Matches(1, _ => new(Target, 100, null, Store)));
        Assert.False(target.Matches(2, _ => new(Target, 100, null, Store + "Other")));
        Assert.False(target.Matches(3, _ => new(Target, 100, null, null)));
        Assert.False(target.Matches(4, _ => new(Target, null, null, Store)));
    }

    [Fact]
    public async Task SpecificApp_RejectsBareNamesAndCancellationBeforeAccessingAudio()
    {
        var service = new ForegroundAudioControlService(Logger.Instance);
        var invalid = await service.ApplySpecificAppAsync("Music.exe", 200, -5, static () => true, TestContext.Current.CancellationToken);
        Assert.Equal("failed", invalid.Code);
        Assert.Equal(0, invalid.Changed);
        var cancelled = await service.ApplySpecificAppAsync(Target, 200, -5, static () => true, new CancellationToken(true));
        Assert.Equal("cancelled", cancelled.Code);
        Assert.Equal(0, cancelled.Changed);
    }

    [Fact]
    public void SpecificApp_MixedMuteFirstMutesAllAndUndoChangesOnlyPreviouslyAudibleSessions()
    {
        var journal = new AudioChangeJournal();
        var capture = new MuteEditCapture();
        var result = ForegroundAudioControlService.ApplySessions("Music",
            [("left", 10, true, .6f, false), ("right", 11, false, .4f, true)],
            null, 0, true, (session, pid, volume, mute) =>
            {
                Assert.True(mute);
                if (session == "left") capture.Add((uint)pid, session, mute, mute, volume);
                return true;
            }, null, TestContext.Current.CancellationToken);
        Assert.Equal("applied", result.Code);
        Assert.True(result.MixedMute);
        Assert.True(result.Muted);
        capture.Commit(journal, AudioEditKind.AppMute, AudioEditSource.Shortcut);
        var receipt = Assert.Single(journal.Snapshot());
        Assert.Equal("left", Assert.Single(receipt.Mutes!).Instance);
        Assert.True(journal.TryClaim(receipt));
        journal.ConfirmRestored(receipt);
        Assert.Empty(journal.Snapshot());

        result = ForegroundAudioControlService.ApplySessions("Music",
            [("left", 10, true, .6f, true), ("right", 11, false, .4f, true)],
            null, 0, true, static (_, _, _, mute) => !mute, null, TestContext.Current.CancellationToken);
        Assert.False(result.Muted);
        Assert.Equal(2, result.Changed);
        result = ForegroundAudioControlService.ApplySessions("Music",
            [("left", 10, true, .6f, true)], null, 1, true, static (_, _, _, _) => throw new InvalidOperationException(),
            null, TestContext.Current.CancellationToken);
        Assert.Equal("failed", result.Code);
    }

    [Fact]
    public void RevokedGroupCommandRetainsCompletedWriteAndFailureCounts()
    {
        int attempts = 0;
        var result = ForegroundAudioControlService.ApplySessions("Music",
            [("first", 10, true, .6f, false), ("denied", 11, true, .4f, false), ("last", 12, true, .4f, false)],
            -2m, 0, true, (_, _, _, _) => ++attempts == 1, () => attempts < 2, TestContext.Current.CancellationToken);
        Assert.Equal("cancelled", result.Code);
        Assert.Equal(2, attempts);
        Assert.Equal(1, result.Changed);
        Assert.Equal(1, result.Failed);
    }

    [Fact]
    public void SpecificApp_UsesCurrentDuckedLevelsRetainsMuteAndReportsPartialDenial()
    {
        var result = ForegroundAudioControlService.ApplySessions("Music",
            [("ducked", 10, true, .15f, true), ("other", 11, true, .75f, false), ("denied", 11, true, .95f, false)],
            -5m, 0, true, (session, _, volume, mute) =>
            {
                if (session == "denied") return false;
                Assert.Equal(session == "ducked", mute);
                Assert.Equal(session == "ducked" ? .1f : .7f, volume, 4);
                return true;
            }, null, TestContext.Current.CancellationToken);
        Assert.Equal("partial", result.Code);
        Assert.Equal(2, result.Changed);
        Assert.Equal(1, result.Failed);
        Assert.Equal(.7f, result.Volume, 4);

        result = ForegroundAudioControlService.ApplySessions<string>("Music", [], -5m, 0, true,
            static (_, _, _, _) => throw new InvalidOperationException(), null, TestContext.Current.CancellationToken);
        Assert.Equal("no-audio-session", result.Code);
        Assert.Null(result.AppliedTarget);
    }

    [Fact]
    public void SpecificApp_RejectsUnverifiedChanges()
    {
        Assert.True(ForegroundAudioControlService.VerifiedChange(.5f, true, .5f, true));
        Assert.False(ForegroundAudioControlService.VerifiedChange(.5f, true, .5f, false));
        Assert.False(ForegroundAudioControlService.VerifiedChange(.5f, true, .4f, true));
        Assert.False(ForegroundAudioControlService.VerifiedChange(.5f, true, float.NaN, true));
    }

    [Fact]
    public void SpecificApp_OptionalBindingsRoundTripWithoutChangingDefaultSchema()
    {
        Settings settings = new();
        Assert.Empty(SpecificAppBinding.Enumerate(settings));
        Assert.DoesNotContain("SpecificApps", SettingsTransferService.SerializeSettings(settings));
        settings.Hotkeys.Volume.SpecificApps = [new(Target, "Ctrl+F20", "Ctrl+F21", "Ctrl+F22"), new(Store, Mute: "Ctrl+F23")];
        var cloned = settings.Clone();
        Assert.NotSame(settings.Hotkeys.Volume.SpecificApps, cloned.Hotkeys.Volume.SpecificApps);
        var imported = SettingsTransferService.ParseImportedSettings(SettingsTransferService.SerializeSettings(cloned), null, replaceImport: true);
        Assert.Equal(settings.Hotkeys.Volume.SpecificApps, imported.Hotkeys.Volume.SpecificApps);
        var bindings = SpecificAppBinding.Enumerate(imported).ToArray();
        Assert.Equal(4, bindings.Length);
        Assert.Equal(4, bindings.Select(static b => b.Id).Distinct().Count());
        foreach (var binding in bindings)
        {
            Assert.Equal(binding.Direction != 0, HotkeyDescriptors.AllowsKeyboardRepeat(binding.Id));
            Assert.Equal(binding.Direction != 0, HotkeyDescriptors.IsVolumeStep(binding.Id));
            Assert.False(HotkeyDescriptors.IsForegroundAppAction(binding.Id));
            Assert.Equal(HotkeyDispatchLane.Foreground, HotkeyDescriptors.GetDispatchLane(binding.Id));
        }
    }

    [Fact]
    public void SpecificApp_ValidationBlocksAmbiguousTargetsAndDuplicateKeys()
    {
        Settings settings = new();
        settings.Hotkeys.Volume.SpecificApps = [new("Music.exe", "Ctrl+Alt+F20")];
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        settings.Hotkeys.Volume.SpecificApps = [new(Target), new(Target.ToLowerInvariant())];
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        settings.Hotkeys.Volume.SpecificApps = [new(Target, "not-a-key")];
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        settings.Hotkeys.Volume.SpecificApps = [new(Target, "Ctrl+Alt+F20"), new(@"C:\Other\Music.exe", Mute: "Ctrl+Alt+F21")];
        Assert.False(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        settings.Hotkeys.Volume.ForegroundUp = "Ctrl+Alt+F20";
        var validation = SettingsCommitValidator.Validate(settings);
        Assert.True(validation.HasBlockingIssues);
        Assert.DoesNotContain(Target, string.Join(" ", validation.BlockingMessages));
        settings.Hotkeys.Volume.ForegroundUp = "";
        settings.Routines.Items.Add(new AudioRoutine { Enabled = true, Hotkey = "Ctrl+Alt+F21" });
        Assert.NotEmpty(SettingsCommitValidator.BuildDuplicateHotkeyConflicts(settings));
    }
}
