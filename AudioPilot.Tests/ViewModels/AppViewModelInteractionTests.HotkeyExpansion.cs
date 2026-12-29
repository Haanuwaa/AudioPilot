using System.Reflection;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Fact]
    public void MicrophoneHoldCancellation_OnlyFollowsRequestedMuteChanges()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var vm = harness.ViewModel;
            var requests = new List<bool>();
            vm.MicrophoneMuteChangeRequested += requests.Add;
            var deafen = new List<bool>();
            vm.DeafenChangeRequested += deafen.Add;
            typeof(AppViewModel).GetMethod("ApplyAuthoritativeMuteFlags", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, [false, true, "test"]);
            Assert.True(vm.MuteInput);
            Assert.Empty(requests);
            vm.PushToTalkOwnsInput = true;
            vm.MuteInput = false;
            Assert.True(vm.MuteInput);
            Assert.Empty(requests);
            vm.PushToTalkOwnsInput = false;
            vm.MuteInput = false;
            Assert.Equal([false], requests);
            vm.Deafen = true;
            Assert.Equal([false], requests);
            Assert.Equal([true], deafen);
        });
    }
    [Fact]
    public void ForegroundAndHoldDrafts_SaveRestoreAndSummarizeConfiguredBindings()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings settings = BuildCachedSettings();
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            var vm = harness.ViewModel;
            vm.SyncSettingsDraftFromCurrentState();
            Assert.False(vm.SettingsForegroundVolumeControlsExpanded);
            Assert.False(vm.SettingsMicrophoneHoldControlsExpanded);
            vm.SettingsForegroundVolumeUpHotkeyDraft = "Ctrl+F8";
            vm.SettingsForegroundVolumeDownHotkeyDraft = "Ctrl+F9";
            vm.SettingsForegroundMuteHotkeyDraft = "Ctrl+F10";
            vm.SettingsForegroundVolumeStepPercentDraft = "7";
            vm.SettingsPushToTalkHotkeyDraft = "F11";
            vm.SettingsPushToTalkEnabledDraft = true;
            vm.SettingsHoldToMuteHotkeyDraft = "F12";
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(vm, "ApplySettingsAsync", false));
            var saved = harness.SettingsService.LoadSettings();
            Assert.Equal("Ctrl+F8", saved.Hotkeys.Volume.ForegroundUp);
            Assert.Equal("Ctrl+F9", saved.Hotkeys.Volume.ForegroundDown);
            Assert.Equal("Ctrl+F10", saved.Hotkeys.Volume.ForegroundMute);
            Assert.Equal(7, saved.Hotkeys.Volume.ForegroundVolumeStepPercent);
            Assert.Equal("F11", saved.Hotkeys.Mute.PushToTalk);
            Assert.True(saved.Hotkeys.Mute.PushToTalkEnabled);
            Assert.Equal("F12", saved.Hotkeys.Mute.HoldToMute);
            vm.SyncSettingsDraftFromCurrentState();
            Assert.False(vm.SettingsForegroundVolumeControlsExpanded);
            Assert.False(vm.SettingsMicrophoneHoldControlsExpanded);
            Assert.Equal("3 assigned", vm.SettingsEditor.ForegroundVolumeControlsSummary);
            Assert.Equal("2 assigned", vm.SettingsEditor.MicrophoneHoldControlsSummary);
            Assert.False(vm.SettingsPushToTalkHotkeyDraftCapture.HasWarning);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplySettings_AcknowledgesSavedStandaloneHotkeyAtEndOfEdit(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings settings = BuildCachedSettings();
            settings.Hotkeys.App.ShowAudioStatus = "Pause";
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            harness.ViewModel.SyncSettingsDraftFromCurrentState();
            HotkeyViewModel draft = harness.ViewModel.SettingsShowAudioStatusHotkeyDraftCapture;
            Assert.False(draft.HasWarning);
            Assert.Contains("global shortcut", draft.HoverText);
            draft.SetEditing(true);
            draft.LoadFromString("Scroll");
            Assert.Equal(HotkeyWarningKind.Standalone, draft.WarningKind);
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ApplySettingsAsync", autoSave));
            Assert.Equal("Scroll", harness.SettingsService.LoadSettings().Hotkeys.App.ShowAudioStatus);
            Assert.Equal(autoSave, draft.HasWarning);
            draft.SetEditing(false);
            Assert.False(draft.HasWarning);
        });
    }

    [Theory]
    [InlineData("none", false, false, false)]
    [InlineData("seek-forward", true, false, false)]
    [InlineData("seek-backward", true, false, false)]
    [InlineData("cycle-seek-step", true, false, false)]
    [InlineData("master-up", false, true, false)]
    [InlineData("master-down", false, true, false)]
    [InlineData("mic-up", false, false, true)]
    [InlineData("mic-down", false, false, true)]
    [InlineData("all", true, true, true)]
    public void SettingsHotkeySections_LoadCollapsedAndSummarizeConfiguredBindings(string configured, bool seek, bool master, bool mic)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings settings = BuildCachedSettings();
            settings.Hotkeys.Media.SeekForward = configured is "seek-forward" or "all" ? "Ctrl+Shift+Right" : "";
            settings.Hotkeys.Media.SeekBackward = configured == "seek-backward" ? "Ctrl+Shift+Left" : "";
            settings.Hotkeys.Media.CycleSeekStep = configured == "cycle-seek-step" ? "Ctrl+Alt+S" : "";
            settings.Hotkeys.Volume.OutputUp = configured is "master-up" or "all" ? "Alt+Up" : "";
            settings.Hotkeys.Volume.OutputDown = configured == "master-down" ? "Alt+Down" : "";
            settings.Hotkeys.Volume.InputUp = configured is "mic-up" or "all" ? "Alt+PageUp" : "";
            settings.Hotkeys.Volume.InputDown = configured == "mic-down" ? "Alt+PageDown" : "";
            harness.SetCachedSettings(settings);

            harness.ViewModel.SyncSettingsDraftFromCurrentState();

            var editor = harness.ViewModel.SettingsEditor;
            Assert.False(editor.SettingsSeekControlsExpanded);
            Assert.False(editor.SettingsOutputVolumeControlsExpanded);
            Assert.False(editor.SettingsInputVolumeControlsExpanded);
            Assert.Equal(seek ? "1 assigned" : "", editor.SeekControlsSummary);
            Assert.Equal(master ? "1 assigned" : "", editor.OutputVolumeControlsSummary);
            Assert.Equal(mic ? "1 assigned" : "", editor.InputVolumeControlsSummary);
        });
    }

    [Fact]
    public void SettingsHotkeySections_KeepManualExpansionWhileEditingAndClearingBindings()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(BuildCachedSettings());
            harness.ViewModel.SettingsSeekControlsExpanded = true;
            harness.ViewModel.SettingsOutputVolumeControlsExpanded = true;
            harness.ViewModel.SettingsInputVolumeControlsExpanded = true;

            harness.ViewModel.SettingsSeekForwardHotkeyDraftCapture.LoadFromString("Ctrl+Shift+Right");
            harness.ViewModel.SettingsOutputVolumeUpHotkeyDraftCapture.LoadFromString("Alt+Up");
            harness.ViewModel.SettingsInputVolumeUpHotkeyDraftCapture.LoadFromString("Alt+PageUp");
            harness.ViewModel.SettingsSeekForwardHotkeyDraftCapture.Reset();
            harness.ViewModel.SettingsOutputVolumeUpHotkeyDraftCapture.Reset();
            harness.ViewModel.SettingsInputVolumeUpHotkeyDraftCapture.Reset();

            Assert.True(harness.ViewModel.SettingsSeekControlsExpanded);
            Assert.True(harness.ViewModel.SettingsOutputVolumeControlsExpanded);
            Assert.True(harness.ViewModel.SettingsInputVolumeControlsExpanded);

            harness.ViewModel.SettingsSeekControlsExpanded = false;
            harness.ViewModel.SettingsOutputVolumeControlsExpanded = false;
            harness.ViewModel.SettingsInputVolumeControlsExpanded = false;
            harness.ViewModel.SettingsSeekBackwardHotkeyDraft = "Ctrl+Shift+Left";
            harness.ViewModel.SettingsOutputVolumeDownHotkeyDraft = "Alt+Down";
            harness.ViewModel.SettingsInputVolumeDownHotkeyDraft = "Alt+PageDown";

            Assert.False(harness.ViewModel.SettingsSeekControlsExpanded);
            Assert.False(harness.ViewModel.SettingsOutputVolumeControlsExpanded);
            Assert.False(harness.ViewModel.SettingsInputVolumeControlsExpanded);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ApplySettings_PreservesManuallyOpenedEmptyHotkeySections(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            Settings settings = BuildCachedSettings();
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            harness.ViewModel.SettingsThemeDraft = AppTheme.Dark;
            harness.ViewModel.SettingsOverlayDurationSecondsDraft = "1.5";
            harness.ViewModel.SettingsSeekControlsExpanded = true;
            harness.ViewModel.SettingsOutputVolumeControlsExpanded = true;
            harness.ViewModel.SettingsInputVolumeControlsExpanded = true;

            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(harness.ViewModel, "ApplySettingsAsync", autoSave));

            Assert.Equal(AppTheme.Dark, harness.SettingsService.LoadSettings().App.Theme);
            Assert.Empty(harness.Messages.ErrorMessages);
            Assert.True(harness.ViewModel.SettingsSeekControlsExpanded);
            Assert.True(harness.ViewModel.SettingsOutputVolumeControlsExpanded);
            Assert.True(harness.ViewModel.SettingsInputVolumeControlsExpanded);
        });
    }
}
