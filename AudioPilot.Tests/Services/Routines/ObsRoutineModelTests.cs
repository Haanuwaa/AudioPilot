using System.Text.Json;
using AudioPilot.Models;
using AudioPilot.Services.Obs;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class ObsRoutineModelTests
{
    private static AudioRoutine Routine(ObsActivity activity) => new()
    {
        Name = "Studio",
        Enabled = true,
        OutputVolumePercent = 50,
        Triggers = [new() { Kind = RoutineTriggerKind.ObsStudio, Obs = activity }],
        RestorePreviousAudioOnDeactivate = true,
        TriggerDelaySeconds = 3,
    };

    [Theory]
    [InlineData(ObsActivity.Streaming, ObsRequirement.NotRecording)]
    [InlineData(ObsActivity.Recording, ObsRequirement.NotStreaming)]
    [InlineData(ObsActivity.Either, ObsRequirement.Streaming)]
    public void SettingsAndPresetsPreserveStatefulChoicesWithoutAppOrCredentialSlots(ObsActivity activity, ObsRequirement requirement)
    {
        var routine = Routine(activity);
        routine.Conditions = new() { Obs = requirement };
        string json = JsonSerializer.Serialize(routine, SettingsJson.Options);
        var imported = RoutineTransferService.ParseSingleRoutine(json);
        Assert.Equal(routine.TriggerFingerprint, imported.TriggerFingerprint);
        Check(imported);
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Empty(preset.Slots());
        var mapped = preset.Create("Review", _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
        Assert.False(mapped.Enabled);
        Check(mapped);

        void Check(AudioRoutine copy)
        {
            Assert.Null(copy.ValidateTriggersMessage());
            Assert.True(copy.RestorePreviousAudioOnDeactivate);
            Assert.Equal(3, copy.TriggerDelaySeconds);
            var trigger = Assert.Single(copy.EnumerateValidAutomaticTriggers());
            Assert.Equal(activity, trigger.Obs);
            Assert.Equal(activity, RoutineTrigger.Capture(copy).Obs);
            Assert.True(trigger.IsStateful);
            Assert.True(copy.HasConditions);
            Assert.Equal(requirement, copy.Conditions.Obs);
            Assert.Equal(routine.Conditions.ConfigurationKey, copy.Conditions.ConfigurationKey);
            Assert.NotEqual(new RoutineConditions().ConfigurationKey, copy.Conditions.ConfigurationKey);
            Assert.Contains("OBS Studio", trigger.Summary, StringComparison.Ordinal);
            Assert.Contains("OBS Studio", copy.ConditionsSummary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidOrMismatchedObsOptionsCannotArm()
    {
        var routine = Routine(ObsActivity.Either);
        var original = Assert.Single(routine.Triggers);
        foreach (var invalid in new[]
        {
            original with { Obs = null },
            original with { Obs = (ObsActivity)99 },
            original with { Kind = RoutineTriggerKind.SessionUnlock },
            original with { ReleaseDelaySeconds = 1 },
        })
        {
            routine.Triggers = [invalid];
            Assert.NotNull(routine.ValidateTriggersMessage());
            Assert.Empty(routine.EnumerateValidAutomaticTriggers());
        }
        routine.Triggers = [original];
        routine.Conditions = new() { Obs = (ObsRequirement)99 };
        Assert.Empty(routine.EnumerateValidAutomaticTriggers());
        Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine));
    }

    [Fact]
    public void MissingObsChoiceStaysInvalidUntilExplicitlyRepaired()
    {
        var routine = Routine(ObsActivity.Streaming);
        routine.Triggers[0] = routine.Triggers[0] with { Obs = null };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        Assert.Null(Assert.Single(editor.BuildRoutine().Triggers).Obs);
        Assert.NotNull(editor.ValidateMessage());
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        var draft = editor.ActiveTriggerDraft!;
        Assert.Null(draft.SelectedObsActivity);
        Assert.False(editor.ConfirmTriggerEdit());
        draft.SelectedObsActivity = ObsActivity.Either;
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Equal(ObsActivity.Either, Assert.Single(editor.BuildRoutine().Triggers).Obs);
        Assert.Null(editor.ValidateMessage());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("0")]
    [InlineData("\"\"")]
    [InlineData("\"Streaming, Recording\"")]
    [InlineData("\"Unknown\"")]
    public void StrictTransfersRejectMalformedOptions(string value)
    {
        string condition = "{\"Obs\":" + value + "}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RoutineConditions>(condition, SettingsJson.ImportOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RoutineTrigger>(condition, SettingsJson.ImportOptions));
        var preset = new SharedPreset(1, RoutinePreset.Night with { Obs = ObsRequirement.Streaming });
        string json = System.Text.Encoding.UTF8.GetString(preset.Export()).Replace("\"Streaming\"", value, StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => SharedPreset.Parse(System.Text.Encoding.UTF8.GetBytes(json), midi: false));
    }

    [Fact]
    public void TriggerAndConditionConflictsMatchTheFourPossibleConnectedStates()
    {
        ObsSnapshot[] states =
        [
            new(ObsStatus.Connected),
            new(ObsStatus.Connected, Streaming: true),
            new(ObsStatus.Connected, Recording: true),
            new(ObsStatus.Connected, Streaming: true, Recording: true),
        ];
        foreach (var requirement in Enum.GetValues<ObsRequirement>())
        {
            foreach (var activity in Enum.GetValues<ObsActivity>())
            {
                bool possible = states.Any(state => state.IsActive(activity) == true && state.Meets(requirement) == true);
                var routine = Routine(activity);
                routine.Conditions = new() { Obs = requirement };
                Assert.Equal(possible, routine.ValidateTriggersMessage() == null);
                routine.Triggers.Add(new() { Kind = RoutineTriggerKind.SessionUnlock });
                Assert.Null(routine.ValidateTriggersMessage());
            }
            foreach (var other in Enum.GetValues<ObsRequirement>())
            {
                bool possible = states.Any(state => state.Meets(other) == true && state.Meets(requirement) == true);
                Assert.Equal(!possible, AppViewModelRoutineConflictHelper.AreConditionsMutuallyExclusive(
                    new() { Obs = requirement }, new() { Obs = other }));
            }
        }
    }

    [Fact]
    public void StreamingAndRecordingCanOverlapButEitherCompetesOnBothStarts()
    {
        var streaming = Routine(ObsActivity.Streaming);
        var recording = Routine(ObsActivity.Recording);
        recording.OutputVolumePercent = 30;
        Assert.Empty(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings([streaming, recording]));
        Assert.Equal(2, AppViewModelRoutineConflictHelper.BuildConflictSummaries([streaming, recording]).Count);
        var either = Routine(ObsActivity.Either);
        either.OutputVolumePercent = 80;
        foreach (var other in new[] { streaming, recording })
            Assert.NotEmpty(AppViewModelRoutineConflictHelper.BuildDistinctConflictWarnings([either, other]));
    }

    [Fact]
    public void EditorReportsUnreachableConditionAndKeepsOtherAlternativesUsable()
    {
        var routine = Routine(ObsActivity.Streaming);
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false)
        {
            RequireObs = true,
            RequiredObs = ObsRequirement.NotStreaming,
        };
        Assert.Equal(1, editor.ConfiguredConditionsCount);
        Assert.Equal("Routine_ObsConflict", editor.ValidateMessage()?.Key);
        Assert.Contains(editor.ValidationIssues, issue => issue.Section == RoutineEditorSection.Conditions && issue.FieldKey == "RequiredObs");
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "OBS Studio";
        draft.SelectedObsActivity = ObsActivity.Streaming;
        Assert.False(editor.ConfirmTriggerEdit());
        draft.SelectedObsActivity = ObsActivity.Recording;
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Null(editor.ValidateMessage());
        Assert.Equal(2, editor.BuildRoutine().Triggers.Count);
        editor.RequireObs = false;
        Assert.Equal(0, editor.ConfiguredConditionsCount);
        Assert.Null(editor.BuildRoutine().Conditions.Obs);
    }

    [Fact]
    public void ObsDuckingRequiresRestorationEvenForSharedPresets()
    {
        var routine = Routine(ObsActivity.Either);
        routine.AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", Duck = true, VolumePercent = 30 }];
        routine.RestorePreviousAudioOnDeactivate = false;
        Assert.Equal("Routine_ObsNeedsRestore", routine.ValidateTriggersMessage()?.Key);
        Assert.Empty(routine.EnumerateValidAutomaticTriggers());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.From(routine)).Export());
        routine.RestorePreviousAudioOnDeactivate = true;
        Assert.Null(routine.ValidateTriggersMessage());
        Assert.Single(routine.EnumerateValidAutomaticTriggers());
    }
}
