using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Fact]
    public Task DeletingABalanceGroupExplainsTheDependencyAndLeavesThePairIntact() =>
        SharedStaDispatcherHost.RunAsync(async () =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var group = new SpecificAppHotkeys("Games", Members: [@"C:\Apps\One.exe", @"C:\Apps\Two.exe"]);
            var settings = new Settings();
            settings.Hotkeys.Volume.SpecificApps = [group];
            settings.Hotkeys.Volume.MixBalance = new("id:" + group.GroupId, @"C:\Apps\Chat.exe");
            harness.SetCachedSettings(settings);
            harness.ViewModel.SettingsEditor.SyncSpecificApps(null, settings);
            harness.SettingsService.SaveSettings(settings);
            TestPrivateAccess.SetField(harness.ViewModel, "_lastSettingsWriteTime", File.GetLastWriteTime(harness.SettingsService.GetSettingsPath()));
            Assert.Equal("Groups_UsedByBalance", await harness.ViewModel.SaveGroupAsync(group, null));
            var volume = harness.SettingsService.LoadSettingsReadOnly().Hotkeys.Volume;
            Assert.Equal(settings.Hotkeys.Volume.MixBalance, volume.MixBalance);
            Assert.Equal(group, Assert.Single(volume.SpecificApps!));
        });

    [Fact]
    public Task SavedGroupCommitPersistsMembershipWithoutApplyingOtherDraftsOrOverwritingShortcutEdits() =>
        SharedStaDispatcherHost.RunAsync(async () =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
            var model = harness.ViewModel;
            var settings = new Settings();
            settings.App.AutoSaveEnabled = false;
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            TestPrivateAccess.SetField(model, "_lastSettingsWriteTime", File.GetLastWriteTime(harness.SettingsService.GetSettingsPath()));
            model.SettingsOverlayDurationSecondsDraft = "3.5";
            var group = new SpecificAppHotkeys("Morning", Members: [@"C:\Apps\Music.exe", "Studio.Chat_abc!Talk"]);
            Assert.Null(await model.SaveGroupAsync(null, group));
            var saved = harness.SettingsService.LoadSettingsReadOnly();
            Assert.Equal(group, Assert.Single(saved.Hotkeys.Volume.SpecificApps!));
            Assert.Equal(settings.Overlay.DurationSeconds, saved.Overlay.DurationSeconds);
            Assert.Equal("3.5", model.SettingsOverlayDurationSecondsDraft);
            var draft = Assert.Single(model.SettingsEditor.SettingsSpecificAppsDraft);
            Assert.True(draft.Up.LoadFromString("Ctrl+Alt+F23"));
            Assert.Equal("Groups_Pending", await model.SaveGroupAsync(group, null));
            Assert.Equal("Ctrl+Alt+F23", draft.Up.ToHotkeyString());
            model.SettingsEditor.RemoveSpecificApp(draft);
            var renamed = group with { Target = "Evening" };
            Assert.Equal("Groups_Invalid", await model.SaveGroupAsync(group, renamed with { GroupId = Guid.NewGuid().ToString("N") }));
            Assert.Null(await model.SaveGroupAsync(group, renamed));
            Assert.Equal(renamed, model.ResolveMidiGroup(group.GroupId!));
            Assert.Equal("Repair_Stale", await model.SaveGroupAsync(group, null));
            Assert.Equal(renamed, Assert.Single(harness.SettingsService.LoadSettingsReadOnly().Hotkeys.Volume.SpecificApps!));
            Assert.Null(await model.SaveGroupAsync(renamed, null));
            Assert.Null(harness.SettingsService.LoadSettingsReadOnly().Hotkeys.Volume.SpecificApps);
            Assert.Empty(model.SettingsEditor.SettingsSpecificAppsDraft);
            Assert.Null(model.ResolveMidiGroup(group.GroupId!));
        });
}
