using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class HotkeyDescriptorsTests
{
    [Fact]
    public void AllDescriptors_HaveUniqueIdsCliKeys_AndValidLocalizedKeys()
    {
        Assert.Equal(29, HotkeyDescriptors.All.Length);
        Assert.Equal(HotkeyDescriptors.All.Length, HotkeyDescriptors.ById.Count);
        Assert.Equal(HotkeyDescriptors.All.Length, HotkeyDescriptors.ByCliKey.Count);

        var en = new LocalizationService("en");
        var es = new LocalizationService("es");
        IReadOnlyList<string> knownCliKeys = CliConfigManager.GetKnownKeys();

        foreach (HotkeyDescriptor descriptor in HotkeyDescriptors.All)
        {
            Assert.Contains(descriptor.CliKey, knownCliKeys);
            Assert.False(string.IsNullOrWhiteSpace(descriptor.ValidationDisplayName));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.ConflictLabel));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.DiagnosticActionName));
            Assert.NotEqual("Text unavailable.", en[descriptor.ValidationUiKey]);
            Assert.NotEqual("Text unavailable.", es[descriptor.ValidationUiKey]);
            if (descriptor.SearchLabelUiKey != null)
            {
                Assert.NotEqual("Text unavailable.", en[descriptor.SearchLabelUiKey]);
                Assert.NotEqual("Text unavailable.", es[descriptor.SearchLabelUiKey]);
                Assert.True(HotkeyDescriptors.TryGetBySearchQuery(descriptor.DiagnosticSearchQuery, out HotkeyDescriptor? byQuery));
                Assert.Same(descriptor, byQuery);
            }

            var settings = new Settings();
            descriptor.SetValue(settings, "Ctrl+Alt+F9");
            Assert.Equal("Ctrl+Alt+F9", descriptor.GetRawValue(settings));
        }
    }

    [Fact]
    public void Descriptors_HonorGatedEffectiveBindings_AndBehaviorFlags()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.HotkeysEnabled = false;
        settings.DeviceSwitching.Output.SwitchHotkey = "Ctrl+Alt+1";
        settings.Hotkeys.Mute.PushToTalkEnabled = false;
        settings.Hotkeys.Mute.PushToTalk = "Ctrl+Alt+2";

        HotkeyDescriptor outputSwitch = HotkeyDescriptors.GetById(AppConstants.Hotkeys.OutputSwitchHotkeyId);
        Assert.Equal(string.Empty, outputSwitch.GetEffectiveBinding(settings));
        Assert.Equal(string.Empty, outputSwitch.GetValueForValidation(settings));

        HotkeyDescriptor ptt = HotkeyDescriptors.GetById(AppConstants.Hotkeys.PushToTalkHotkeyId);
        Assert.Equal(string.Empty, ptt.GetEffectiveBinding(settings));
        Assert.Equal("Ctrl+Alt+2", ptt.GetValueForValidation(settings));
        Assert.True(ptt.RequiresHeldInput);
        Assert.False(ptt.HoldMutes);

        HotkeyDescriptor htm = HotkeyDescriptors.GetById(AppConstants.Hotkeys.HoldToMuteHotkeyId);
        Assert.True(htm.RequiresHeldInput);
        Assert.True(htm.HoldMutes);
        Assert.True(HotkeyDescriptors.IsWindowShortcut(AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId));
        Assert.True(HotkeyDescriptors.IsForegroundVolumeStep(AppConstants.Hotkeys.ForegroundVolumeUpHotkeyId));
        Assert.False(HotkeyDescriptors.IsForegroundVolumeStep(AppConstants.Hotkeys.ForegroundMuteHotkeyId));
        Assert.True(HotkeyDescriptors.AllowsKeyboardRepeat(AppConstants.Hotkeys.MediaSeekForwardId));
    }

    [Fact]
    public void SettingsDiagnostic_IsBlocking_SeparatesErrorsFromRuntimeWarnings()
    {
        var settings = new Settings();
        settings.DeviceSwitching.Output.CycleDevices.Add(new CycleDevice { Id = "missing-out", Name = "Headset" });

        SettingsDiagnosticsResult nonBlocking = SettingsValidationService.EvaluateDiagnostics(
            settings,
            activeOutputDevices: [new CycleDevice { Id = "other-out", Name = "Speakers" }],
            activeInputDevices: []);
        SettingsDiagnostic disconnected = Assert.Single(nonBlocking.Warnings, static warning => warning.Code == "output-cycle-disconnected-devices");
        Assert.False(disconnected.IsBlocking);
        Assert.False(nonBlocking.HasBlockingDiagnostics);
        Assert.False(SettingsCommitValidator.Validate(settings).HasBlockingIssues);

        settings.Hotkeys.Media.SeekStepSeconds = 9999m;
        settings.Hotkeys.Media.SeekCycleSteps = "5s; 5s";
        SettingsDiagnosticsResult autoNormalized = SettingsValidationService.EvaluateDiagnostics(
            settings,
            activeOutputDevices: [],
            activeInputDevices: [],
            includeDeviceAvailability: false);
        SettingsDiagnostic invalidStep = Assert.Single(autoNormalized.Warnings, static warning => warning.Code == "invalid-media-seek-step-seconds");
        Assert.False(invalidStep.IsBlocking);
        Assert.False(Assert.Single(autoNormalized.Warnings, static warning => warning.Code == "invalid-media-seek-cycle-steps").IsBlocking);
        Assert.False(autoNormalized.HasBlockingDiagnostics);
        Assert.False(SettingsCommitValidator.Validate(settings).HasBlockingIssues);

        settings.Hotkeys.Media.PlayPause = "NotAValidKey";
        SettingsDiagnosticsResult blocking = SettingsValidationService.EvaluateDiagnostics(
            settings,
            activeOutputDevices: [],
            activeInputDevices: [],
            includeDeviceAvailability: false);
        SettingsDiagnostic invalidHotkey = Assert.Single(blocking.Warnings, static warning => warning.Code == "invalid-hotkey-play-pause-hotkey");
        Assert.True(invalidHotkey.IsBlocking);
        Assert.True(blocking.HasBlockingDiagnostics);
        Assert.True(SettingsCommitValidator.Validate(settings).HasBlockingIssues);
    }

    [Fact]
    public void RoutineValidator_AgreesBetweenDiagnosticsAndReadinessActionChecks()
    {
        var routine = new AudioRoutine
        {
            Id = "invalid-routine",
            Name = "Invalid Routine",
            Enabled = true,
            OutputMuteAction = (RoutineMuteAction)99,
            InputMonitoringAction = (RoutineInputMonitoringAction)99,
            AppAudioRules =
            [
                new RoutineAppAudioRule { AppPath = @"C:\Apps\A.exe", VolumePercent = 50 },
                new RoutineAppAudioRule { AppPath = @"C:\Apps\a.exe", VolumePercent = 70 },
            ],
        };

        var diagnostics = new List<SettingsDiagnostic>();
        RoutineValidator.AddDiagnostics([routine], diagnostics);
        Assert.All(diagnostics, static diagnostic => Assert.True(diagnostic.IsBlocking));
        Assert.Contains(diagnostics, static d => d.Code == "invalid-routine-mute-0");
        Assert.Contains(diagnostics, static d => d.Code == "invalid-routine-input-monitoring-0");
        Assert.Contains(diagnostics, static d => d.Code == "invalid-routine-app-audio-rule-duplicate-0-1");

        var readiness = new List<RoutineReadinessItem>();
        RoutineValidator.AddReadinessActionChecks(routine, readiness);
        Assert.Contains(readiness, static item => item.Code == "routine-invalid-mute");
        Assert.Contains(readiness, static item => item.Code == "routine-invalid-input-monitoring");
        Assert.Contains(readiness, static item => item.Code == "routine-duplicate-app-audio-rules");
    }

    [Fact]
    public void ToggleAppVisibility_NullToEmpty_IsDetectedAsChange_AndCliConfigGetCoalescesNulls()
    {
        var previous = new Settings();
        previous.Hotkeys.App.ToggleAppVisibility = null!;
        var updated = new Settings();
        updated.Hotkeys.App.ToggleAppVisibility = string.Empty;

        Assert.True(AudioPilot.Coordinators.AppSettingsEffectsCoordinator.HaveGlobalHotkeysChanged(previous, updated));

        Assert.True(CliConfigManager.TryGet(previous, "toggle-app-visibility-hotkey", out string effectiveToggle, out string? toggleError));
        Assert.Null(toggleError);
        Assert.Equal(AppConstants.Hotkeys.DefaultToggleAppVisibility, effectiveToggle);

        HotkeyDescriptor toggleDescriptor = Assert.Single(HotkeyDescriptors.All, static d => d.Id == AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId);
        Assert.Equal(AppConstants.Hotkeys.DefaultToggleAppVisibility, toggleDescriptor.GetValueForValidation(previous));

        previous.Hotkeys.Media.PlayPause = null!;
        Assert.True(CliConfigManager.TryGet(previous, "play-pause-hotkey", out string coalescedPlayPause, out string? playPauseError));
        Assert.Null(playPauseError);
        Assert.Equal(string.Empty, coalescedPlayPause);
    }

    [Fact]
    public void RoutineRunHistory_TreatsDeferredPerAppRoutingAsAwaitingSuccess_AndValidatorPrioritizesInvalidAfterDuplicate()
    {
        var routine = new AudioRoutine { Id = "r1", Name = "Game Routing", RouteToApplication = true, TargetAppPath = @"C:\Apps\Game.exe", OutputDeviceId = "out-1" };
        var deferredResult = new RoutineExecutionResult(
            Success: true,
            Output: new(Succeeded: true, DeviceName: "Headphones", FailureDetail: "Per-app output routing is pending until the application produces audio."),
            AwaitingAppCompletion: true);
        ExecutionHistoryEntry entry = ExecutionHistoryEntry.RoutineRun(routine, "cli", deferredResult, "op-1");

        Assert.True(entry.Success);
        Assert.False(entry.Skipped);
        Assert.True(entry.AwaitingAppCompletion);
        Assert.Equal("routine-run-awaiting-app-audio", entry.DiagCode);

        RoutineAppAudioRulesValidationResult ruleValidation = RoutineValidator.ValidateAppAudioRules(
            [
                new RoutineAppAudioRule { AppPath = @"C:\Apps\Game.exe", VolumePercent = 50 },
                new RoutineAppAudioRule { AppPath = @"C:\Apps\Bad.exe", VolumePercent = 999 },
            ],
            primaryAppTargetKey: AudioPilot.Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(@"C:\Apps\Game.exe"));

        Assert.False(ruleValidation.IsValid);
        Assert.Equal(RoutineAppAudioRulesFailureKind.InvalidRule, ruleValidation.FailureKind);
        Assert.Equal(1, ruleValidation.FirstInvalidRuleIndex);
    }
}
