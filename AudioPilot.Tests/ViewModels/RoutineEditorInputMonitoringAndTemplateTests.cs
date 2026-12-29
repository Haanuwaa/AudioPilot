using System.Collections.ObjectModel;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineEditorInputMonitoringAndTemplateTests
{
    [Theory]
    [InlineData(SpeechSource.Microphone)]
    [InlineData(SpeechSource.Conversation)]
    public void SpeechStarterPreservesTimingAndExplicitMicrophoneThroughEdits(SpeechSource source)
    {
        var inputs = new ObservableCollection<CycleDevice> { new() { Name = "Headset", Id = "Mic-1" } };
        using var editor = new RoutineEditorViewModel([], inputs, preloadNetworks: false);
        var starter = source == SpeechSource.Conversation ? RoutinePreset.Conversation : RoutinePreset.Speaking;
        var routine = starter.Create("Speech", slot => slot.Index == 2 ? @"C:\Music.exe" : @"C:\Chat.exe",
            _ => throw new InvalidOperationException());
        editor.ApplyReviewedPreset(routine);
        Assert.False(editor.Enabled);
        Assert.Equal(RoutineEditorSection.Triggers, editor.SelectedSection);
        Assert.True(editor.RestorePreviousAudioOnDeactivate);
        Assert.Null(editor.Validate());
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        var draft = Assert.IsType<RoutineTriggerDraftViewModel>(editor.ActiveTriggerDraft);
        Assert.Equal((int)source, draft.SpeechSourceIndex);
        Assert.Equal(2, draft.DetectionIndex);
        Assert.True(draft.SelectedSpeechMicrophone?.IsDefault);
        draft.SelectedSpeechMicrophone = draft.SpeechMicrophones[1];
        draft.SpeechSensitivityIndex = (int)SpeechSensitivity.Strict;
        Assert.False(draft.IsSignalTimingExpanded);
        draft.SignalQuiet = "99";
        Assert.False(editor.ConfirmTriggerEdit());
        Assert.True(draft.IsSignalTimingExpanded);
        draft.SignalQuiet = "1.4s";
        Assert.Equal(1400, draft.CaptureSpeech()?.QuietMilliseconds);
        draft.DetectionIndex = 1;
        Assert.False(draft.IsSignalTimingExpanded);
        Assert.Equal("750", draft.SignalQuiet);
        draft.SignalQuiet = "0,9s";
        Assert.Equal(900, draft.CaptureSignal()?.QuietMilliseconds);
        Assert.Null(draft.Capture().Speech);
        draft.DetectionIndex = 2;
        Assert.Equal("1.4s", draft.SignalQuiet);
        Assert.True(draft.IsSignalTimingExpanded);
        draft.IsSignalTimingExpanded = false;
        Assert.Null(draft.Capture().PlaybackSignal);
        inputs.Clear();
        Assert.True(draft.SelectedSpeechMicrophone?.IsMissing);
        Assert.True(editor.ConfirmTriggerEdit());
        var saved = editor.BuildRoutine();
        Assert.Equal("Mic-1", saved.Speech?.MicrophoneId);
        Assert.Equal(SpeechSensitivity.Strict, saved.Speech?.Sensitivity);
        Assert.Equal(source == SpeechSource.Microphone ? "" : @"C:\Chat.exe", saved.TriggerAppPath);

        using var reopened = new RoutineEditorViewModel([], inputs, saved, preloadNetworks: false);
        reopened.EditAutomaticTrigger(Assert.Single(reopened.TriggerEntries));
        var next = Assert.IsType<RoutineTriggerDraftViewModel>(reopened.ActiveTriggerDraft);
        Assert.True(next.IsSignalTimingExpanded);
        Assert.True(next.SelectedSpeechMicrophone?.IsMissing);
        inputs.Add(new() { Name = "Headset", Id = "Mic-1" });
        Assert.Equal("Headset", next.SelectedSpeechMicrophone?.Name);
        Assert.Equal(saved.Speech, next.Capture().Speech);
        next.SpeechSourceIndex = (int)SpeechSource.Application;
        Assert.Null(next.Capture().Speech?.MicrophoneId);
        reopened.CancelTriggerEdit();
        Assert.Equal(saved.Speech, reopened.BuildRoutine().Speech);
    }

    [Fact]
    public void SpeechConversationIndependentlyInheritsAndRestoresMicrophoneSettings()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        var settings = new SpeechSettings { Source = SpeechSource.Conversation, RequireAppCapture = true };
        draft.Load(new() { ApplicationMode = ApplicationTriggerMode.PlaybackActive, Speech = settings, AppPath = @"C:\Chat.exe" });
        Assert.False(draft.IsMicrophoneTuningExpanded);
        Assert.Equal(settings, draft.CaptureSpeech());
        draft.SpeechMicrophoneSensitivityIndex = 1;
        var sensitivity = settings with { MicrophoneSensitivity = SpeechSensitivity.Sensitive };
        Assert.Equal(sensitivity, draft.CaptureSpeech());
        draft.SpeechMicrophoneMinimum = "99999";
        Assert.False(editor.ConfirmTriggerEdit());
        Assert.True(draft.IsMicrophoneTuningExpanded);
        Assert.False(draft.IsSignalTimingExpanded);
        draft.SpeechMicrophoneMinimum = "0";
        var both = sensitivity with { MicrophoneMinimumActiveMilliseconds = 0 };
        Assert.Equal(both, draft.CaptureSpeech());
        draft.SpeechSourceIndex = (int)SpeechSource.Microphone;
        Assert.Equal(new SpeechSettings { Source = SpeechSource.Microphone }, draft.CaptureSpeech());
        draft.SpeechSourceIndex = (int)SpeechSource.Application;
        Assert.Equal(new SpeechSettings { RequireAppCapture = true }, draft.CaptureSpeech());
        draft.SpeechSourceIndex = (int)SpeechSource.Conversation;
        Assert.Equal(both, draft.CaptureSpeech());
        draft.SpeechMicrophoneSensitivityIndex = 0;
        var timing = settings with { MicrophoneMinimumActiveMilliseconds = 0 };
        Assert.Equal(timing, draft.CaptureSpeech());
        Assert.True(editor.ConfirmTriggerEdit());
        var entry = Assert.Single(editor.TriggerEntries);
        Assert.Equal(timing, entry.Trigger.Speech);
        editor.EditAutomaticTrigger(entry);
        var reopened = editor.ActiveTriggerDraft!;
        Assert.True(reopened.IsMicrophoneTuningExpanded);
        Assert.Equal("0", reopened.SpeechMicrophoneMinimum);
        reopened.SpeechMicrophoneMinimum = "";
        Assert.Equal(settings, reopened.CaptureSpeech());
    }

    [Fact]
    public void InputMonitoringAction_RoundTripsValidatesSummarizesAndExecutes()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false)
        {
            Name = "Sidetone",
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
        };

        Assert.Null(editor.Validate());
        Assert.Equal(1, editor.ConfiguredActionsCount);
        Assert.Contains("Input monitoring on", editor.VolumeTargetsSummary, StringComparison.Ordinal);

        AudioRoutine saved = editor.BuildRoutine();
        Assert.Equal(RoutineInputMonitoringAction.Enable, saved.InputMonitoringAction);
        Assert.True(saved.HasInputMonitoringTarget);
        Assert.True(saved.HasExecutionTarget);
        Assert.Equal("Monitor", saved.TargetKindBadgeText);
        Assert.Contains("Input monitoring: Enable", saved.TargetSummary, StringComparison.Ordinal);

        using var reopened = new RoutineEditorViewModel([], [], saved, preloadNetworks: false);
        Assert.Equal(RoutineInputMonitoringAction.Enable, reopened.InputMonitoringAction);
        Assert.True(reopened.IsVolumeTargetsExpanded);
    }

    [Fact]
    public async Task RoutineExecutionService_AppliesAndRestoresInputMonitoringAction()
    {
        bool? appliedState = null;
        bool restored = false;
        var ops = new RoutineExecutionOperations(
            _ => [],
            (_, _) => null,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => ValueTask.FromResult(default(ProcessAudioDeviceSwitchResult)),
            _ => new(true))
        {
            ApplyInputMonitoring = request =>
            {
                appliedState = request.Enable;
                IRoutineAudioChange? change = request.CaptureRestoration ? new CallbackAudioChange(() => restored = true) : null;
                return new RoutineInputMonitoringApplicationResult(true, change, Changed: true);
            },
        };

        var service = new RoutineExecutionService(ops, Logger.Instance);
        var routine = new AudioRoutine
        {
            Name = "Enable sidetone",
            InputMonitoringAction = RoutineInputMonitoringAction.Enable,
        };

        RoutineExecutionResult result = await service.ExecuteAsync(
            routine,
            new RoutineExecutionOptions(CaptureAudioRestoration: true),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(true, result.InputMonitoring.Succeeded);
        Assert.True(result.AudioChanged);
        Assert.Equal(true, appliedState);
        Assert.NotNull(result.AudioRestoration);

        result.AudioRestoration!.Complete(restore: true);
        Assert.True(restored);
    }

    [Fact]
    public void StarterTemplates_ShowOnlyForNewRoutinesAndConfigureExpectedDefaults()
    {
        using var existingEditor = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Existing", OutputVolumePercent = 40 }, preloadNetworks: false);
        Assert.False(existingEditor.ShowStarterTemplates);

        using var nightEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        Assert.True(nightEditor.ShowStarterTemplates);
        nightEditor.ApplyStarterTemplate(RoutineStarterTemplate.NightVolume);
        Assert.False(nightEditor.ShowStarterTemplates);
        Assert.Equal("25", nightEditor.OutputVolumePercentText);
        Assert.True(nightEditor.BuildRoutine().OutputVolumeLowerOnly);
        Assert.Equal(RoutineVolumeMode.Exact, existingEditor.OutputVolumeMode);
        Assert.Empty(nightEditor.TriggerEntries);
        Assert.True(nightEditor.Enabled);
        Assert.True(nightEditor.RequireTimeWindow);
        Assert.Equal("22:00", nightEditor.ConditionStart);
        Assert.Equal("07:00", nightEditor.ConditionEnd);
        Assert.Equal(RoutineEditorSection.Conditions, nightEditor.SelectedSection);

        using var gamingEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        gamingEditor.ApplyStarterTemplate(RoutineStarterTemplate.SteamBigPicture);
        Assert.Equal("Steam Big Picture", gamingEditor.Name);
        Assert.False(gamingEditor.Enabled);
        Assert.Equal(RoutineMuteAction.Unchanged, gamingEditor.InputMuteAction);
        Assert.Equal("65", gamingEditor.OutputVolumePercentText);
        Assert.Equal("85", gamingEditor.InputVolumePercentText);
        Assert.True(gamingEditor.RestorePreviousAudioOnDeactivate);
        Assert.Equal(RoutineTriggerKind.SteamBigPicture, Assert.Single(gamingEditor.TriggerEntries).Trigger.Kind);

        using var workEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        workEditor.ApplyStarterTemplate(RoutineStarterTemplate.WorkCalls);
        Assert.Equal(RoutineMuteAction.Unchanged, workEditor.InputMuteAction);
        Assert.True(workEditor.Enabled);
        Assert.Equal(RoutineInputMonitoringAction.Disable, workEditor.InputMonitoringAction);
        Assert.True(workEditor.ShowInTrayMenu);

        using var appEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        appEditor.ApplyStarterTemplate(RoutineStarterTemplate.PerAppRouting);
        Assert.True(appEditor.RouteToApplication);
    }

    private sealed class CallbackAudioChange(Action onRestore) : IRoutineAudioChange
    {
        public void Restore(RoutineRestoreReport? report = null) => onRestore();
        public void Dispose() { }
    }
}
