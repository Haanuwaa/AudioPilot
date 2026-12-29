using System.Windows.Threading;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.ViewModels;

public sealed partial class AppViewModelInteractionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MuteScopesPersistIndependentlyOfRoles(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var settings = BuildCachedSettings();
            settings.DeviceSwitching.Output.SwitchRoles = ["Console", "Multimedia"];
            settings.DeviceSwitching.Input.SwitchRoles = ["Communications", "Multimedia"];
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            var vm = harness.ViewModel;
            vm.SyncSettingsDraftFromCurrentState();
            var editor = vm.SettingsEditor;
            Assert.False(editor.SettingsOutputMuteAllDefaultsDraft);
            Assert.True(editor.SettingsInputMuteAllDefaultsDraft);

            editor.SettingsOutputMuteAllDefaultsDraft = true;
            editor.SettingsInputMuteAllDefaultsDraft = false;
            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(vm, "ApplySettingsAsync", autoSave));
            var saved = harness.SettingsService.LoadSettings().DeviceSwitching;
            Assert.True(saved.Output.MuteAllDefaults);
            Assert.False(saved.Input.MuteAllDefaults);
            Assert.Equal(["Console", "Multimedia"], saved.Output.SwitchRoles);
            Assert.Equal(["Communications", "Multimedia"], saved.Input.SwitchRoles);
            editor.SettingsOutputMuteAllDefaultsDraft = false;
            editor.SettingsInputMuteAllDefaultsDraft = true;
            vm.SyncSettingsDraftFromCurrentState();
            Assert.True(editor.SettingsOutputMuteAllDefaultsDraft);
            Assert.False(editor.SettingsInputMuteAllDefaultsDraft);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FallbackDraftUsesSettingsSaveAndReportsMissingRoles(bool autoSave)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var harness = CreateHarness(Dispatcher.CurrentDispatcher);
            var settings = BuildCachedSettings();
            settings.DeviceSwitching.Output.CycleDevices.Clear();
            settings.DeviceSwitching.Input.CycleDevices.Clear();
            harness.SetCachedSettings(settings);
            harness.SettingsService.SaveSettings(settings);
            var vm = harness.ViewModel;
            vm.SyncSettingsDraftFromCurrentState();
            var editor = vm.SettingsEditor;
            Assert.False(editor.FallbackEnabled);
            Assert.True(editor.SettingsFallbackSkipRecordingDraft);
            editor.SettingsFallbackOutputDraft = true;
            editor.SettingsOutputRoleConsoleDraft = false;
            editor.SettingsOutputRoleMultimediaDraft = false;
            editor.SettingsOutputRoleCommunicationsDraft = true;
            Assert.True(editor.MissingFallbackRole);
            editor.SettingsFallbackCommunicationsDraft = true;
            Assert.False(editor.MissingFallbackRole);
            editor.SettingsFallbackReturnDraft = true;
            editor.SettingsFallbackSkipRecordingDraft = false;

            TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(vm, "ApplySettingsAsync", autoSave));
            var saved = harness.SettingsService.LoadSettings().DeviceSwitching;
            Assert.True(saved.Fallback.Output);
            Assert.False(saved.Fallback.Input);
            Assert.True(saved.Fallback.IncludeCommunications);
            Assert.True(saved.Fallback.ReturnOnReconnect);
            Assert.False(saved.Fallback.SkipWhileRecording);
            editor.SettingsFallbackOutputDraft = false;
            vm.SyncSettingsDraftFromCurrentState();
            Assert.True(editor.SettingsFallbackOutputDraft);
        });
    }
}
