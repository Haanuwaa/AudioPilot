using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Audio;

public sealed class SavedAppGroupTests
{
    private const string Music = @"C:\Player\Music.exe";
    private const string Chat = "Studio.Chat_abcdef!Talk";

    [Fact]
    public void GroupMembersRoundTripWithoutAffectingSingleTargetsAndShareShortcutValidation()
    {
        Settings settings = new();
        var group = new SpecificAppHotkeys("Evening", "Ctrl+Alt+F20", "Ctrl+Alt+F21", "Ctrl+Alt+F22", [Music, Chat]);
        settings.Hotkeys.Volume.SpecificApps = [new(Music), group];
        Assert.False(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        var copy = settings.Clone();
        var imported = SettingsTransferService.ParseImportedSettings(SettingsTransferService.SerializeSettings(copy), null, replaceImport: true);
        Assert.Equal(settings.Hotkeys.Volume.SpecificApps, imported.Hotkeys.Volume.SpecificApps);
        var bindings = SpecificAppBinding.Enumerate(imported).ToArray();
        Assert.Equal(3, bindings.Length);
        Assert.All(bindings, binding =>
        {
            Assert.Equal(group, binding.Group);
            Assert.Equal(HotkeyDispatchLane.Foreground, HotkeyDescriptors.GetDispatchLane(binding.Id));
            Assert.Equal(binding.Direction != 0, HotkeyDescriptors.IsVolumeStep(binding.Id));
        });
        imported.Hotkeys.Volume.ForegroundMute = group.Mute;
        var validation = SettingsCommitValidator.Validate(imported);
        Assert.True(validation.HasBlockingIssues);
        Assert.DoesNotContain(Music, string.Join(" ", validation.BlockingMessages));
        Assert.True(SpecificAppHotkeys.ValidGroupId(group.GroupId));
        Assert.Equal(group.GroupId, group.Normalize().GroupId);
        settings.Hotkeys.Volume.SpecificApps.Add(group with { Target = "Other", Up = "", Down = "", Mute = "" });
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
        settings.Hotkeys.Volume.SpecificApps.RemoveAt(2);
        settings.Hotkeys.Volume.SpecificApps.Add(new(" EVENING ", Members: [Chat, Music]));
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
    }

    [Fact]
    public async Task GroupsRejectNamesAsTargetsNestedGroupsDuplicateMembersAndInvalidSelectorsBeforeReadingAudio()
    {
        var service = new ForegroundAudioControlService(Logger.Instance);
        SpecificAppHotkeys[] invalid =
        [
            new("Empty", Members: []),
            new("One", Members: [Music]),
            new("Two", Members: [Music, "Music.exe"]),
            new("Other group", Members: [Music, "Evening"]),
            new("Copy", Members: [Music, "c:/player/MUSIC.exe"]),
            new("Copy", Members: [Chat, Chat.ToLowerInvariant()]),
            new(Chat, Members: [Music, Chat]),
            new(Music, Members: [Music, Chat]),
            new(" ", Members: [Music, Chat]),
        ];
        foreach (var row in invalid)
        {
            Assert.False(row.HasValidTarget());
            var result = await service.ApplyGroupAsync(row, 100, -5, static () => true, TestContext.Current.CancellationToken);
            Assert.Equal("failed", result.Code);
            Assert.Equal(0, result.Changed);
            Assert.Null(result.AppliedTarget);
        }
    }

    [Fact]
    public void MatchingRequiresCurrentIdentityAndCountsUniqueAppsAcrossMultipleSessions()
    {
        var target = new SpecificAppTarget([Music, Chat, @"D:\Missing.exe"], 100);
        Dictionary<int, SpecificAppTarget.Identity> snapshot = new()
        {
            [1] = new(Music.ToUpperInvariant(), 20, null, null),
            [2] = new(@"D:\Player\Music.exe", 30, null, null),
            [3] = new(Music, 101, null, null),
            [4] = new(Music, 55, null, Chat.ToLowerInvariant()),
            [5] = new(Music, 60, null, null),
            [6] = new(Music, null, null, null),
        };
        bool Matches(int id) => target.Matches(id, pid => snapshot[pid]);
        Assert.True(Matches(1));
        Assert.False(Matches(2));
        Assert.False(Matches(3));
        Assert.True(Matches(4));
        Assert.True(Matches(5));
        Assert.False(Matches(6));
        Assert.Null(SpecificAppTarget.MemberIdentity(snapshot[1], 50));
        Assert.False(target.IsCurrent(1, 50));
        Assert.Equal(3, target.TotalMembers);
        Assert.Equal(2, target.AvailableMembers([1, 1, 4, 5]));
        Assert.Equal(1, target.AvailableMembers([1, 5]));
    }

    [Fact]
    public void InspectionIsReadOnlyAndForceMuteIsIdempotent()
    {
        List<(string Session, int ProcessId, bool IsActive, float Volume, bool Muted)> sessions =
            [("music", 10, true, .6f, false), ("chat", 20, true, .4f, true)];
        var inspection = ForegroundAudioControlService.ApplySessions("Evening", sessions, null, 0, true,
            static (_, _, _, _) => throw new InvalidOperationException(), null, TestContext.Current.CancellationToken, inspect: true);
        Assert.True(inspection.MixedMute);
        Assert.False(inspection.Muted);
        Assert.Equal(.6f, inspection.Volume);
        Assert.Equal(0, inspection.Changed);
        foreach (bool force in new[] { true, false })
        {
            var result = ForegroundAudioControlService.ApplySessions("Evening", sessions, null, 0, true,
                (_, _, _, muted) => muted == force, null, TestContext.Current.CancellationToken, forceMute: force);
            Assert.Equal(2, result.Changed);
            Assert.Equal(force, result.Muted);
        }
    }
}
