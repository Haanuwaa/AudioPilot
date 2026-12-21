using System.Collections.ObjectModel;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineEditorCaptureAndValidationTests
{
    [Fact]
    public void EnabledToggle_UpdatesRoutineAndDirtyState()
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Name = "Desk",
            Enabled = true,
            MasterVolumePercent = 50,
        }, preloadNetworks: false);

        Assert.True(editor.Enabled);
        Assert.False(editor.HasUnsavedChanges);

        editor.Enabled = false;
        Assert.True(editor.HasUnsavedChanges);
        Assert.False(editor.BuildRoutine().Enabled);

        editor.Enabled = true;
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void VolumeSlidersAndToggles_SyncWithPercentTextAndPreserveDecimals()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        Assert.False(editor.SetMasterVolumeEnabled);
        Assert.False(editor.SetMicVolumeEnabled);

        editor.SetMasterVolumeEnabled = true;
        Assert.Equal("50", editor.MasterVolumePercentText);
        Assert.Equal(50d, editor.MasterVolumeSliderValue);

        editor.MasterVolumeSliderValue = 73;
        Assert.Equal("73", editor.MasterVolumePercentText);

        editor.MasterVolumePercentText = "12.5";
        Assert.True(editor.SetMasterVolumeEnabled);
        Assert.Equal(12.5d, editor.MasterVolumeSliderValue);

        editor.SetMasterVolumeEnabled = false;
        Assert.Equal(string.Empty, editor.MasterVolumePercentText);
    }

    [Fact]
    public void CaptureCurrentAudioSetup_PopulatesDevicesDistinctCommsVolumesAndMute()
    {
        ObservableCollection<CycleDevice> outputs =
        [
            new() { Id = "out-desk", Name = "Desk speakers", StableId = "stable-desk" },
            new() { Id = "out-headset", Name = "USB headset", StableId = "stable-headset" },
        ];
        ObservableCollection<CycleDevice> inputs =
        [
            new() { Id = "in-mic", Name = "Desk mic", StableId = "stable-mic" },
        ];

        using var editor = new RoutineEditorViewModel(
            outputs,
            inputs,
            preloadNetworks: false,
            captureCurrentAudioSetup: () => new RoutineAudioSetupSnapshot(
                OutputDeviceId: "out-desk",
                OutputDeviceName: "Desk speakers",
                OutputDeviceStableId: "stable-desk",
                InputDeviceId: "in-mic",
                InputDeviceName: "Desk mic",
                InputDeviceStableId: "stable-mic",
                CommunicationsOutputDeviceId: "out-headset",
                CommunicationsOutputDeviceName: "USB headset",
                CommunicationsOutputDeviceStableId: "stable-headset",
                CommunicationsInputDeviceId: "in-mic",
                CommunicationsInputDeviceName: "Desk mic",
                CommunicationsInputDeviceStableId: "stable-mic",
                MasterVolumePercent: 68,
                MicVolumePercent: 85,
                OutputMuteAction: RoutineMuteAction.Unmute,
                InputMuteAction: RoutineMuteAction.Mute));

        Assert.True(editor.CanCaptureCurrentAudioSetup);
        Assert.True(editor.CaptureCurrentAudioSetup());
        Assert.True(editor.HasCaptureSetupFeedback);

        AudioRoutine routine = editor.BuildRoutine();
        Assert.Equal("out-desk", routine.OutputDeviceId);
        Assert.Equal("in-mic", routine.InputDeviceId);
        Assert.Equal("out-headset", routine.CommunicationsOutput?.Id);
        Assert.Null(routine.CommunicationsInput);
        Assert.Equal(68m, routine.MasterVolumePercent);
        Assert.Equal(85m, routine.MicVolumePercent);
        Assert.Equal(RoutineMuteAction.Unmute, routine.OutputMuteAction);
        Assert.Equal(RoutineMuteAction.Mute, routine.InputMuteAction);
        Assert.True(editor.IsCommunicationsExpanded);
        Assert.True(editor.IsVolumeTargetsExpanded);
    }

    private static RoutineAudioSetupSnapshot CaptureSnapshot(decimal level) =>
        new("desk", "Speakers", null, null, null, null, MasterVolumePercent: level, OutputMuteAction: RoutineMuteAction.Unmute);

    [Theory]
    [InlineData("volume")]
    [InlineData("scope")]
    [InlineData("target")]
    [InlineData("mute")]
    public async Task CaptureCurrentAudioSetupAsync_PreservesAudioEditsDuringCapture(string edit)
    {
        var pending = new TaskCompletionSource<RoutineAudioSetupSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false, captureCurrentAudioSetupAsync: _ => pending.Task);
        if (edit == "target") editor.SwitchToApplicationRouting();
        Task<bool> capture = editor.CaptureCurrentAudioSetupAsync(cancellationToken: TestContext.Current.CancellationToken);
        switch (edit)
        {
            case "volume": editor.MasterVolumePercentText = "27"; break;
            case "scope": editor.SwitchToApplicationRouting(); break;
            case "target": editor.TargetAppPath = @"C:\Music\Player.exe"; break;
            case "mute": editor.OutputMuteAction = RoutineMuteAction.Mute; break;
        }
        pending.SetResult(CaptureSnapshot(80));

        Assert.False(await capture);
        Assert.Equal(0, editor.SelectedOutputIndex);
        Assert.Equal(edit == "volume" ? "27" : string.Empty, editor.MasterVolumePercentText);
        Assert.Equal(edit == "mute" ? RoutineMuteAction.Mute : RoutineMuteAction.Unchanged, editor.OutputMuteAction);
        Assert.Equal("Routine_CaptureSetupChanged", editor.CaptureSetupFeedback?.Key);
        Assert.True(editor.IsCaptureSetupFeedbackError);
        editor.MasterVolumePercentText = "32";
        Assert.False(editor.HasCaptureSetupFeedback);
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("preset")]
    [InlineData("cancel")]
    [InlineData("dispose")]
    public async Task CaptureCurrentAudioSetupAsync_DiscardsInvalidatedResultAndFeedback(string reason)
    {
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<RoutineAudioSetupSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false, captureCurrentAudioSetupAsync: _ => pending.Task);
        Task<bool> capture = editor.CaptureCurrentAudioSetupAsync(cancellationToken: cancellation.Token);
        switch (reason)
        {
            case "reset": editor.ResetToInitialState(); break;
            case "preset": editor.ApplyReviewedPreset(new AudioRoutine { Name = "Evening", MasterVolumePercent = 30 }); break;
            case "cancel": await cancellation.CancelAsync(); break;
            case "dispose": editor.Dispose(); break;
        }
        pending.SetResult(CaptureSnapshot(80));

        Assert.False(await capture);
        Assert.Equal(reason == "preset" ? "30" : string.Empty, editor.MasterVolumePercentText);
        Assert.False(editor.HasCaptureSetupFeedback);
    }

    [Fact]
    public async Task CaptureCurrentAudioSetupAsync_LatestRequestWinsEvenWhenItChangesNoActions()
    {
        var first = new TaskCompletionSource<RoutineAudioSetupSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false,
            captureCurrentAudioSetupAsync: _ => ++requests == 1 ? first.Task : Task.FromResult<RoutineAudioSetupSnapshot?>(null));
        Task<bool> earlier = editor.CaptureCurrentAudioSetupAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(await editor.CaptureCurrentAudioSetupAsync(cancellationToken: TestContext.Current.CancellationToken));
        first.SetResult(CaptureSnapshot(80));

        Assert.False(await earlier);
        Assert.Equal(string.Empty, editor.MasterVolumePercentText);
        Assert.Equal("Routine_CaptureSetupUnavailable", editor.CaptureSetupFeedback?.Key);
    }

    [Fact]
    public void CaptureCurrentAudioSetup_UsesCommunicationsOnlyWhenSystemRoutingCanApplyIt()
    {
        using var editor = new RoutineEditorViewModel([new() { Id = "headset" }], [],
            captureCurrentAudioSetup: () => new(null, null, null, null, null, null, CommunicationsOutputDeviceId: "headset"));

        Assert.True(editor.CaptureCurrentAudioSetup());
        Assert.Equal(1, editor.SelectedCommunicationsOutputIndex);
        Assert.True(editor.IsCommunicationsExpanded);
        Assert.Equal(0, editor.SelectedOutputIndex);

        editor.SwitchToApplicationRouting();
        Assert.False(editor.CaptureCurrentAudioSetup());
        Assert.Equal(0, editor.SelectedCommunicationsOutputIndex);
    }

    [Fact]
    public void CaptureCurrentAudioSetup_PartialReadPreservesUnknownActionsButClearsObservedDefaultCommunications()
    {
        using var editor = new RoutineEditorViewModel(
            [new() { Id = "desk" }, new() { Id = "headset" }], [new() { Id = "mic" }], preloadNetworks: false,
            captureCurrentAudioSetup: () => CaptureSnapshot(68) with { CommunicationsOutputDeviceId = "desk" })
        {
            SelectedCommunicationsOutputIndex = 2,
            SelectedCommunicationsInputIndex = 1,
            InputMuteAction = RoutineMuteAction.Mute,
            MicVolumePercentText = "45",
        };

        Assert.True(editor.CaptureCurrentAudioSetup());
        Assert.Equal("68", editor.MasterVolumePercentText);
        Assert.Equal(0, editor.SelectedCommunicationsOutputIndex);
        Assert.Equal(1, editor.SelectedCommunicationsInputIndex);
        Assert.Equal(RoutineMuteAction.Mute, editor.InputMuteAction);
        Assert.Equal("45", editor.MicVolumePercentText);
    }

    [Fact]
    public void SwitchToApplicationRouting_ClearsCommunicationsGracefullyWithNotice()
    {
        ObservableCollection<CycleDevice> outputs = [new() { Id = "out-1", Name = "Speakers" }];
        using var editor = new RoutineEditorViewModel(outputs, [], preloadNetworks: false)
        {
            SelectedOutputIndex = 1,
            SelectedCommunicationsOutputIndex = 1,
        };

        Assert.False(editor.CanRoutePerApp);
        Assert.True(editor.SwitchToApplicationRouting());
        Assert.True(editor.RouteToApplication);
        Assert.Equal(0, editor.SelectedCommunicationsOutputIndex);
        Assert.True(editor.ClearedCommunicationsForAppRouting);

        editor.SwitchToSystemRouting();
        Assert.False(editor.RouteToApplication);
        Assert.False(editor.ClearedCommunicationsForAppRouting);
    }

    [Fact]
    public void LiveValidationAndCycleGroupPreview_ReportIssuesAndSharedMembers()
    {
        var existing = new AudioRoutine
        {
            Id = "other-1",
            Name = "Desk audio",
            Enabled = true,
            Hotkey = "Ctrl+Alt+F9",
            HotkeyCycleGroup = "Work",
            MasterVolumePercent = 50,
        };

        using var editor = new RoutineEditorViewModel(
            [],
            [],
            reservedHotkeyKeys: ["Ctrl+Alt+F1"],
            otherRoutines: [existing],
            preloadNetworks: false);

        // Missing-action warning is calm on a pristine new routine until validation is attempted.
        Assert.False(editor.HasActionsValidationIssue);
        editor.MarkValidationAttempted();
        Assert.True(editor.HasActionsValidationIssue);
        editor.MasterVolumePercentText = "50";
        Assert.False(editor.HasActionsValidationIssue);

        editor.EditorHotkey.LoadFromString("Ctrl+Alt+F1");
        Assert.True(editor.HasHotkeyConflict);
        Assert.True(editor.HasTriggersValidationIssue);

        editor.HotkeyCycleGroup = "Work";
        Assert.False(editor.HasHotkeyConflict);
        Assert.True(editor.HasHotkeyCycleGroupMembers);
        Assert.Equal("Desk audio", Assert.Single(editor.HotkeyCycleGroupMembers));
        Assert.Contains("Desk audio", editor.HotkeyCycleGroupPreviewPresentation(AudioPilot.Localization.LocalizationService.English), StringComparison.Ordinal);
    }
}
