using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineTriggerDraftActivationTests
{
    [Fact]
    public void IncompleteDeviceSelectionCannotBecomeAnUnfilteredTrigger()
    {
        using var editor = new RoutineEditorViewModel([], [], suggestedName: "Device", preloadNetworks: false);
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        foreach (var invalid in new RoutineTrigger[]
        {
            new() { Kind = RoutineTriggerKind.DeviceAvailability },
            new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = new((DeviceChangeScope)99, DeviceAvailabilityTransition.Connected) }
        })
        {
            draft.Load(invalid);
            Assert.Null(draft.SelectedChangeTarget);
            Assert.NotNull(draft.Capture().ValidateMessage());
            draft.SelectedChangeTarget = draft.DeviceChangeChoices[0];
            Assert.Null(draft.Capture().ValidateMessage());
        }
    }

    [Fact]
    public void FilteredDeviceChangeRoundTripsAndSwitchingModesClearsTheFilter()
    {
        var change = new RoutineDeviceChange(DeviceChangeScope.Input, DeviceAvailabilityTransition.Disconnected);
        var routine = new AudioRoutine
        {
            Name = "Device",
            MasterVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = change }]
        };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        var draft = editor.ActiveTriggerDraft!;
        Assert.Equal(draft.DeviceChangeChoices[2], draft.SelectedChangeTarget);
        Assert.Equal(change, draft.Capture().DeviceChange);
        draft.SelectedTriggerMode = "Audio device activity";
        Assert.Null(draft.Capture().DeviceChange);
        draft.SelectedTriggerMode = "Device change";
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Equal(change, Assert.Single(editor.BuildRoutine().Triggers).DeviceChange);
    }

    [Theory]
    [InlineData(DeviceAvailabilityTransition.BecomesDefault)]
    [InlineData(DeviceAvailabilityTransition.StopsBeingDefault)]
    [InlineData(DeviceAvailabilityTransition.BecomesCommunicationsDefault)]
    [InlineData(DeviceAvailabilityTransition.StopsBeingCommunicationsDefault)]
    public void DeviceRoleChangesSurviveEditingAndReopening(DeviceAvailabilityTransition transition)
    {
        using var editor = new RoutineEditorViewModel([new() { Id = "out", Name = "Speakers" }], [],
            suggestedName: "Studio", preloadNetworks: false)
        { MasterVolumePercentText = "45" };
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "Device change";
        draft.SelectedAvailabilityDevice = Assert.Single(editor.RoutineDeviceChoices);
        Assert.False(draft.IsDefaultTransition);
        draft.DeviceTransition = transition;
        Assert.True(draft.IsDefaultTransition);
        Assert.True(editor.ConfirmTriggerEdit());
        var routine = editor.BuildRoutine();
        Assert.Equal(transition, Assert.Single(routine.Triggers).DeviceTransition);
        using var reopened = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        reopened.EditAutomaticTrigger(Assert.Single(reopened.TriggerEntries));
        Assert.Equal(transition, reopened.ActiveTriggerDraft!.DeviceTransition);
        Assert.Equal("out", reopened.ActiveTriggerDraft.SelectedAvailabilityDevice?.Id);
    }

    [Fact]
    public void StreamDelayIsScopedToTheEditedTriggerAndExcludedFromOtherDetectionModes()
    {
        using var editor = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false)
        {
            MasterVolumePercentText = "45",
        };
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "Audio device activity";
        draft.ReleaseDelaySeconds = 2;
        Assert.True(editor.ConfirmTriggerEdit());

        editor.AddAutomaticTrigger();
        draft = editor.ActiveTriggerDraft!;
        draft.TriggerAppPath = @"C:\Apps\Player.exe";
        draft.SelectedApplicationTriggerMode = "While application plays audio";
        Assert.True(draft.ShowStreamReleaseDelay);
        Assert.Equal(0, draft.ReleaseDelaySeconds);
        draft.ReleaseDelaySeconds = 10;
        Assert.Equal(10, draft.Capture().ReleaseDelaySeconds);
        draft.DetectionIndex = 1;
        AssertHidden();
        draft.DetectionIndex = 2;
        AssertHidden();
        draft.SelectedApplicationTriggerMode = "While a website plays audio";
        AssertHidden();
        draft.SelectedApplicationTriggerMode = "While application records audio";
        Assert.True(draft.ShowStreamReleaseDelay);
        Assert.True(editor.ConfirmTriggerEdit());
        var saved = editor.BuildRoutine();
        Assert.Equal([2, 10], saved.Triggers.Select(trigger => trigger.ReleaseDelaySeconds));
        using var reopened = new RoutineEditorViewModel([], [], saved, preloadNetworks: false);
        reopened.EditAutomaticTrigger(reopened.TriggerEntries[1]);
        Assert.Equal(10, reopened.ActiveTriggerDraft!.ReleaseDelaySeconds);
        reopened.ActiveTriggerDraft.ReleaseDelaySeconds = 1;
        reopened.CancelTriggerEdit();
        Assert.Equal(10, reopened.BuildRoutine().Triggers[1].ReleaseDelaySeconds);

        void AssertHidden()
        {
            Assert.False(draft.ShowStreamReleaseDelay);
            Assert.Equal(0, draft.Capture().ReleaseDelaySeconds);
        }
    }
}
