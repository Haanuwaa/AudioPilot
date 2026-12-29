using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineMixSnapshotTests
{
    private static FakeRoutineProcessSnapshotProvider Processes(params RoutineProcessSnapshot[] processes)
    {
        var provider = new FakeRoutineProcessSnapshotProvider();
        foreach (var process in processes)
        {
            provider.CaptureAllSnapshots.Add(process);
            provider.SetTryCaptureResult(process);
        }
        return provider;
    }

    [Fact]
    public void ExplicitOutputIsOptInAndCanBeSelectedWithoutAnyUniformLevels()
    {
        var provider = Processes(new RoutineProcessSnapshot(101, @"C:\Apps\Music.exe", StartTimeUtcTicks: 1));
        var token = TestContext.Current.CancellationToken;
        var snapshot = RoutineMixSnapshot.Capture(provider,
            () => [new(101, "a", 25, true), new(101, "b", 65, false)], token);
        var mix = snapshot.WithOutputs(_ => new(true, false, "usb"),
            () => [new() { Id = "USB", Name = "Headphones", StableId = "stable" }], (_, _) => true, token);
        var selection = new RoutineMixSelection(mix, null, LocalizationService.English);
        var row = Assert.Single(selection.Apps);
        Assert.True(row.Output.Available);
        Assert.False(row.Output.Selected);
        Assert.False(selection.CanToggle);
        Assert.False(selection.CanContinue);
        row.Output.Selected = true;
        var draft = selection.CreateDraft("Music")!;
        Assert.False(draft.HasOutputTarget);
        var rule = Assert.Single(draft.AppAudioRules!);
        Assert.Equal("stable", rule.Output?.StableId);
        Assert.Null(rule.VolumePercent);
        Assert.Equal(RoutineMuteAction.Unchanged, rule.MuteAction);
        selection.ToggleApps();
        Assert.False(row.Output.Selected);
        Assert.False(selection.CanContinue);
    }

    [Theory]
    [InlineData("inherited")]
    [InlineData("split")]
    [InlineData("denied")]
    [InlineData("different")]
    [InlineData("gone")]
    [InlineData("reused")]
    [InlineData("duplicate")]
    [InlineData("partial")]
    public void UnsafeOrInheritedRoutesAreNeverPinned(string reason)
    {
        var provider = Processes(new(101, @"C:\Apps\Music.exe", StartTimeUtcTicks: 1),
            new(102, @"C:\Apps\Music.exe", StartTimeUtcTicks: 2));
        var token = TestContext.Current.CancellationToken;
        var snapshot = RoutineMixSnapshot.Capture(provider, () => [new(101, "a", 25, true), new(102, "b", 25, true)], token);
        CycleDevice device = new() { Id = "usb", Name = "Headphones" };
        bool read = false;
        var mix = snapshot.WithOutputs(pid => new(reason != "denied", reason == "split",
                reason == "inherited" ? null : reason == "different" && pid == 102 ? "other" : "usb"),
            () =>
            {
                read = true;
                return reason switch
                {
                    "duplicate" => [device, device],
                    "gone" => [],
                    "partial" => new AudioDeviceInventory([device], false),
                    _ => [device],
                };
            }, (pid, _) => reason != "reused" || pid != 102 || !read, token);
        var app = Assert.Single(mix.Apps);
        Assert.Null(app.Output);
        Assert.Equal(reason != "inherited", app.OutputSkipped);
        Assert.Equal(25m, app.Volume);
    }

    [Fact]
    public void MixerActionsKeepAppRoutingSeparateFromDefaultsAndSpeech()
    {
        const string target = @"C:\Apps\Music.exe";
        var route = AppViewModel.CreateMixerDraft(MixerAppAction.Route, target, "Test", 42);
        Assert.True(route.RouteToApplication);
        Assert.Equal(target, route.TargetAppPath);
        Assert.False(route.HasOutputTarget || route.HasInputTarget || route.HasVolumeTarget);
        var start = AppViewModel.CreateMixerDraft(MixerAppAction.StartingVolume, target, "Test", 42);
        Assert.Equal(target, start.TriggerAppPath);
        Assert.Equal(ApplicationTriggerMode.PlaybackActive, start.ApplicationTriggerMode);
        Assert.True(start.RouteToApplication);
        Assert.Equal(42, start.AppVolumePercent);
        Assert.Null(start.OutputVolumePercent);
        var lower = AppViewModel.CreateMixerDraft(MixerAppAction.Lower, target, "Test", 42);
        Assert.True(lower.RestorePreviousAudioOnDeactivate);
        Assert.Equal(ApplicationTriggerMode.CaptureActive, lower.ApplicationTriggerMode);
        Assert.True(string.IsNullOrEmpty(lower.TriggerAppPath));
        Assert.Null(Assert.Single(lower.Triggers).Speech);
        var rule = Assert.Single(lower.AppAudioRules!);
        Assert.Equal(target, rule.AppPath);
        Assert.True(rule.Duck);
        Assert.Equal(50, rule.VolumePercent);
        using var editor = new RoutineEditorViewModel([], []);
        editor.ApplyReviewedPreset(lower);
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        Assert.True(editor.IsEditingAutomaticTrigger);
        Assert.False(editor.CanSaveRoutine);
    }

    [Fact]
    public void MixKeepsOnlyTheUniformFieldsAcrossSessionsAndProcesses()
    {
        var provider = Processes(
            new(101, @"C:\Apps\Browser.exe", 987654, StartTimeUtcTicks: 1),
            new(102, @"C:\Apps\Browser.exe", 101, StartTimeUtcTicks: 2),
            new(103, @"C:\Apps\Player.exe", 987654, "Player_abc!App", 3));
        var mix = RoutineMixSnapshot.Capture(provider, () =>
        [
            new(101, "a", 30m, true), new(101, "b", 80m, true), new(102, "c", 30m, true),
            new(103, "d", 32.49m, true), new(103, "e", 32.5m, false),
        ], TestContext.Current.CancellationToken);
        Assert.False(mix.Skipped);
        Assert.Equal(1, provider.CaptureAllCallCount);
        Assert.Equal(3, provider.TryCaptureCallCount);
        var selection = new RoutineMixSelection(mix, null, LocalizationService.English);
        Assert.True(selection.HasMixed);
        Assert.Equal(2, selection.AppCount);
        Assert.Equal((101u, 1L), selection.Apps[0].App.IconSource);
        Assert.Equal((103u, 3L), selection.Apps[1].App.IconSource);
        var draft = selection.CreateDraft("Film")!;
        Assert.Collection(draft.AppAudioRules!,
            browser =>
            {
                Assert.Equal(@"C:\Apps\Browser.exe", browser.AppPath);
                Assert.Null(browser.VolumePercent);
                Assert.Equal(RoutineMuteAction.Mute, browser.MuteAction);
            },
            player =>
            {
                Assert.Equal("Player_abc!App", player.AppPath);
                Assert.Equal(32.5m, player.VolumePercent);
                Assert.Equal(RoutineMuteAction.Unchanged, player.MuteAction);
            });
        selection.ToggleApps();
        Assert.Null(selection.CreateDraft("Film"));
        selection.ToggleApps();
        Assert.False(selection.Apps[0].Volume.Selected);
        Assert.False(selection.Apps[1].Mute.Selected);
    }

    [Fact]
    public void MixSkipsInaccessibleReusedAndOverlappingTargets()
    {
        var provider = Processes(
            new(101, @"C:\Apps\Launcher.exe", 987654, StartTimeUtcTicks: 1),
            new(102, @"C:\Apps\Game.exe", 101, StartTimeUtcTicks: 2),
            new(103, @"C:\Apps\Player.exe", 987654, StartTimeUtcTicks: 3),
            new(104, @"C:\Apps\Other.exe", 987654, StartTimeUtcTicks: 4));
        provider.SetTryCaptureResult(new(103, @"C:\Apps\Player.exe", StartTimeUtcTicks: 9));
        var mix = RoutineMixSnapshot.Capture(provider, () =>
        [
            new(101, "a", 80m, false), new(102, "b", 43m, false), new(103, "c", 77m, false),
            new(104, "d", null, null), new(104, "e", 33m, false), new(105, "f", 33m, false),
        ], TestContext.Current.CancellationToken);
        Assert.True(mix.Skipped);
        Assert.Equal(@"C:\Apps\Game.exe", Assert.Single(mix.Apps).Target);
    }

    [Fact]
    public void MixRejectsIncompleteReadsAndCancellation()
    {
        var provider = Processes();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => RoutineMixSnapshot.Capture(provider, () => [], cancel.Token));
        Assert.Equal(0, provider.CaptureAllCallCount);
        Assert.Throws<InvalidOperationException>(() =>
            RoutineMixSnapshot.Capture(provider, () => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MixEnforcesLimitWithoutSilentlyTruncatingSelections()
    {
        var apps = Enumerable.Range(0, AudioRoutine.MaxAppAudioRules + 1)
            .Select(i => new RoutineMixApp($@"C:\Apps\Radio{i}.exe", 20m, false)).ToArray();
        var selection = new RoutineMixSelection(new(apps, false), null, LocalizationService.English);
        Assert.Equal(0, selection.AppCount);
        foreach (var row in selection.Apps) row.Volume.Selected = true;
        Assert.True(selection.TooMany);
        Assert.Null(selection.CreateDraft("Radio"));
        selection.Apps[0].Volume.Selected = false;
        Assert.Equal(AudioRoutine.MaxAppAudioRules, selection.CreateDraft("Radio")!.AppAudioRules!.Count);
    }

    [Fact]
    public void MixUsesAnUnsavedManualDraftAndRequiresExplicitDeviceChoices()
    {
        var setup = new RoutineAudioSetupSnapshot("o", "Speakers", "stable", "i", "Mic", null,
            "co", "Phones", null, "ci", "Boom", null, 70m, 60m, RoutineMuteAction.Mute, RoutineMuteAction.Unmute);
        var selection = new RoutineMixSelection(new([new(@"C:\Player.exe", 56m, false)], false), setup, LocalizationService.English);
        using var model = new RoutineEditorViewModel([], [], suggestedName: "Player", preloadNetworks: false);
        var first = selection.CreateDraft("Player")!;
        Assert.False(first.HasOutputTarget || first.HasInputTarget || first.HasCommunicationsTarget || first.HasMuteTarget);
        Assert.Null(first.OutputVolumePercent);
        Assert.Null(first.InputVolumePercent);
        Assert.Equal(RoutineMuteAction.Unmute, Assert.Single(first.AppAudioRules!).MuteAction);
        model.ApplyReviewedPreset(first);
        Assert.False(model.IsEditingExistingRoutine);
        Assert.True(model.HasUnsavedChanges);
        Assert.True(model.IsAppAudioRulesExpanded);
        var manual = model.BuildRoutine();
        Assert.Empty(manual.Hotkey);
        Assert.Equal(RoutineTriggerKind.Hotkey, manual.TriggerKind);
        Assert.False(manual.RouteToApplication);
        foreach (var choice in selection.Devices) choice.Selected = true;
        model.ApplyReviewedPreset(selection.CreateDraft("Devices")!);
        var withDevices = model.BuildRoutine();
        Assert.Equal("stable", withDevices.OutputDeviceStableId);
        Assert.Equal("i", withDevices.InputDeviceId);
        Assert.Equal("co", withDevices.CommunicationsOutput?.Id);
        Assert.Equal("ci", withDevices.CommunicationsInput?.Id);
        Assert.Equal(70m, withDevices.OutputVolumePercent);
        Assert.Equal(60m, withDevices.InputVolumePercent);
        Assert.Equal(RoutineMuteAction.Unmute, withDevices.InputMuteAction);
        Assert.Equal(RoutineMuteAction.Mute, withDevices.OutputMuteAction);
    }
}
