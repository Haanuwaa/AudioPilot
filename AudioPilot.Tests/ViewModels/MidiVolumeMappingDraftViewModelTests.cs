using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class MidiVolumeMappingDraftViewModelTests
{
    [Fact]
    public void GroupSelectionFollowsRenamesWithoutRetargetingDeletedGroups()
    {
        var draft = new MidiVolumeMappingDraftViewModel(new() { Control = "Midi:Ch1:CC7" },
            LocalizationService.English, () => { }, _ => { }, _ => { });
        var row = new SpecificAppHotkeys("Podcast", Members: [@"C:\Voice.exe", @"C:\Music.exe"]);
        draft.SetGroups([new(row)]);
        draft.TargetKind = MidiVolumeTargetKind.ApplicationGroup;
        Assert.True(draft.HasValidationError);
        Assert.True(draft.IsRelativeMode);
        Assert.False(draft.ShowFeedback);
        draft.FeedbackPort = "Controller";
        Assert.True(draft.ShowFeedback);
        draft.FeedbackPort = "";
        Assert.False(draft.ShowFeedback);
        draft.SelectedGroup = Assert.Single(draft.Groups);
        Assert.False(draft.HasValidationError);
        Assert.Equal(row.GroupId, draft.ToModel().TargetAppName);
        draft.SetGroups([new(row with { Target = "Radio" })]);
        Assert.Contains("Radio", draft.MappingSummary);
        draft.SetGroups([new(row with { GroupId = Guid.NewGuid().ToString("N") })]);
        Assert.Equal(row.GroupId, draft.ToModel().TargetAppName);
        Assert.Equal(LocalizationService.English["Tray_Unavailable"], draft.SelectedGroup?.Name);
        draft.Mode = MidiVolumeControlMode.Absolute;
        Assert.True(draft.HasValidationError);
        draft.TargetKind = MidiVolumeTargetKind.Application;
        Assert.Empty(draft.TargetAppName);
    }

    [Fact]
    public void DraftProperties_Commands_Normalization_AndLocalization_WorkAsExpected()
    {
        int changeCount = 0;
        MidiVolumeMappingDraftViewModel? learnedRow = null;
        MidiVolumeMappingDraftViewModel? removedRow = null;
        var source = new MidiVolumeMapping
        {
            Id = "",
            Name = "  Fader 1  ",
            Enabled = true,
            Control = "",
            TargetKind = MidiVolumeTargetKind.MainOutput,
            TargetAppName = "",
            Mode = MidiVolumeControlMode.Absolute,
            MinPercent = float.NaN,
            MaxPercent = float.PositiveInfinity,
            RelativeStepPercent = float.NegativeInfinity,
        };

        var draft = new MidiVolumeMappingDraftViewModel(
            source,
            LocalizationService.English,
            () => changeCount++,
            row => learnedRow = row,
            row => removedRow = row);

        List<string> changedProps = [];
        draft.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != null) changedProps.Add(e.PropertyName);
        };

        Assert.False(string.IsNullOrWhiteSpace(draft.Id));
        Assert.True(draft.Enabled);
        Assert.Equal(LocalizationService.English["Ui_MidiUnassigned"], draft.ControlDisplay);
        Assert.Equal(LocalizationService.English["Ui_MidiLearn"], draft.LearnButtonText);
        Assert.False(draft.IsLearning);
        Assert.False(draft.IsApplicationTarget);
        Assert.True(draft.IsAbsoluteMode);
        Assert.False(draft.IsRelativeMode);
        Assert.Equal("0", draft.MinPercentText);
        Assert.Equal("100", draft.MaxPercentText);
        Assert.Equal("2", draft.RelativeStepPercentText);
        Assert.True(draft.HasValidationError);
        Assert.Equal(LocalizationService.English["Validation_MidiControlGuidance"], draft.ValidationError);

        draft.ToggleLearnCommand.Execute(null);
        draft.RemoveCommand.Execute(null);
        Assert.Same(draft, learnedRow);
        Assert.Same(draft, removedRow);

        // Idempotent setters must not trigger change notifications.
        int baselineChanges = changeCount;
        draft.Enabled = true;
        draft.Control = "";
        draft.TargetKind = MidiVolumeTargetKind.MainOutput;
        draft.TargetAppName = "";
        draft.Mode = MidiVolumeControlMode.Absolute;
        draft.MinPercentText = "0";
        draft.MaxPercentText = "100";
        draft.RelativeStepPercentText = "2";
        draft.IsLearning = false;
        Assert.Equal(baselineChanges, changeCount);

        // Learning display and button text toggle.
        draft.IsLearning = true;
        Assert.Equal(LocalizationService.English["Ui_MidiListening"], draft.ControlDisplay);
        Assert.Equal(LocalizationService.English["Ui_MidiStopLearn"], draft.LearnButtonText);
        Assert.False(draft.HasValidationError);
        draft.IsLearning = false;

        // Control normalization and display.
        draft.Control = "  midi:ch1:cc7  ";
        draft.NormalizeControl();
        Assert.Equal("Midi:Ch1:CC7", draft.Control);
        Assert.Contains("CC 7", draft.ControlDisplay, StringComparison.OrdinalIgnoreCase);

        // Calling NormalizeControl again is a no-op.
        int propCountBeforeNoOp = changedProps.Count;
        draft.NormalizeControl();
        Assert.Equal(propCountBeforeNoOp, changedProps.Count);

        // Enabled toggle.
        draft.Enabled = false;
        Assert.False(draft.Enabled);

        // Localization refresh notifies display, button, and validation.
        changedProps.Clear();
        draft.RefreshLocalizedText();
        Assert.Contains(nameof(MidiVolumeMappingDraftViewModel.ControlDisplay), changedProps);
        Assert.Contains(nameof(MidiVolumeMappingDraftViewModel.LearnButtonText), changedProps);
        Assert.Contains(nameof(MidiVolumeMappingDraftViewModel.ValidationError), changedProps);
    }

    [Fact]
    public void ValidationAndToModel_CoverAbsoluteRelativePitchBendApplicationAndCommaLocale()
    {
        // Invalid control syntax shows raw control display and validation error.
        var draft = new MidiVolumeMappingDraftViewModel(
            new MidiVolumeMapping { Id = "row-1", Enabled = true, Control = "Midi:Ch1:CC7" },
            LocalizationService.English,
            static () => { },
            static _ => { },
            static _ => { })
        {
            Control = "not-a-midi-control",
        };
        Assert.Equal("not-a-midi-control", draft.ControlDisplay);
        Assert.True(draft.HasValidationError);
        Assert.Equal(LocalizationService.English["Validation_MidiControlGuidance"], draft.ValidationError);

        // Valid control, missing application target name.
        draft.Control = "Midi:Ch1:CC7";
        draft.TargetKind = MidiVolumeTargetKind.Application;
        Assert.True(draft.IsApplicationTarget);
        Assert.Equal(LocalizationService.English["Validation_MidiTargetAppGuidance"], draft.ValidationError);

        draft.TargetAppName = "spotify.exe";
        Assert.False(draft.HasValidationError);

        // Invalid absolute range (equal min/max, out of range, blank/unparseable).
        draft.MinPercentText = "50";
        draft.MaxPercentText = "50";
        Assert.Equal(LocalizationService.English["Validation_MidiRangeGuidance"], draft.ValidationError);

        draft.MinPercentText = "";
        Assert.Equal(LocalizationService.English["Validation_MidiRangeGuidance"], draft.ValidationError);
        MidiVolumeMapping badAbsModel = draft.ToModel();
        Assert.True(float.IsNaN(badAbsModel.MinPercent));

        draft.MinPercentText = "abc";
        draft.MaxPercentText = "120";
        Assert.Equal(LocalizationService.English["Validation_MidiRangeGuidance"], draft.ValidationError);

        // Comma decimal separator parsing.
        draft.MinPercentText = "12,5";
        draft.MaxPercentText = "87,5";
        Assert.False(draft.HasValidationError);
        MidiVolumeMapping validAbsModel = draft.ToModel();
        Assert.Equal(12.5f, validAbsModel.MinPercent, 2);
        Assert.Equal(87.5f, validAbsModel.MaxPercent, 2);
        Assert.Equal("spotify", validAbsModel.TargetAppName);

        // Relative mode rejects PitchBend and out-of-range steps.
        draft.Mode = MidiVolumeControlMode.RelativeSignBit;
        Assert.True(draft.IsRelativeMode);
        Assert.False(draft.IsAbsoluteMode);
        draft.Control = "Midi:Ch1:PitchBend";
        Assert.Equal(LocalizationService.English["Validation_MidiPitchBendRelativeGuidance"], draft.ValidationError);

        draft.Control = "Midi:Ch1:CC1";
        draft.RelativeStepPercentText = "0.1";
        Assert.Equal(LocalizationService.English["Validation_MidiRelativeStepGuidance"], draft.ValidationError);

        draft.RelativeStepPercentText = "bad";
        MidiVolumeMapping badRelModel = draft.ToModel();
        Assert.True(float.IsNaN(badRelModel.RelativeStepPercent));
        Assert.Equal(12.5f, badRelModel.MinPercent, 2);
        Assert.Equal(87.5f, badRelModel.MaxPercent, 2);

        draft.RelativeStepPercentText = "3,5";
        Assert.False(draft.HasValidationError);
        MidiVolumeMapping validRelModel = draft.ToModel();
        Assert.Equal(3.5f, validRelModel.RelativeStepPercent, 2);
    }

    [Fact]
    public void Feedback_RespectsEndpointAndControlCapabilities()
    {
        var draft = CreateFeedbackDraft();
        Assert.True(draft.CanEditSoftTakeover);
        Assert.True(draft.CanEditFeedbackPort);
        Assert.False(draft.CanEditMuteNote);

        List<string?> changes = [];
        draft.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        draft.Control = "Midi:Any:CC7";
        Assert.Contains(nameof(draft.CanEditFeedbackPort), changes);
        Assert.False(draft.CanEditFeedbackPort);
        draft.SoftTakeover = true;
        Assert.False(draft.HasValidationError);
        draft.Control = "Midi:Ch1:CC120";
        Assert.False(draft.CanEditFeedbackPort);
        draft.Control = "Midi:Ch1:CC119";
        Assert.True(draft.CanEditFeedbackPort);
        draft.Control = "Midi:Ch1:PitchBend";
        draft.TargetKind = MidiVolumeTargetKind.MainInput;
        Assert.True(draft.CanEditFeedbackPort);

        changes.Clear();
        draft.FeedbackPort = "Controller";
        Assert.Contains(nameof(draft.CanEditMuteNote), changes);
        Assert.True(draft.CanEditMuteNote);
        draft.MuteNoteText = "0";
        Assert.False(draft.HasValidationError);
        MidiVolumeMapping mapping = draft.ToModel();
        Assert.True(mapping.SoftTakeover);
        Assert.Equal("Controller", mapping.FeedbackPort);
        Assert.Equal(0, mapping.MuteNote);

        draft.MuteNoteText = "127";
        Assert.False(draft.HasValidationError);
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([mapping], [draft.ToModel()]));
    }

    [Fact]
    public void Feedback_IncompatibleSettingsRemainEditableUntilCleared()
    {
        var draft = CreateFeedbackDraft();
        draft.SoftTakeover = true;
        draft.FeedbackPort = "Controller";
        draft.MuteNoteText = "64";
        draft.Mode = MidiVolumeControlMode.RelativeSignBit;
        Assert.Equal(LocalizationService.English["Validation_MidiFeedbackHelp"], draft.ValidationError);
        Assert.True(draft.CanEditSoftTakeover);
        Assert.True(draft.CanEditFeedbackPort);
        Assert.True(draft.CanEditMuteNote);
        draft.SoftTakeover = false;
        draft.FeedbackPort = "";
        Assert.False(draft.CanEditSoftTakeover);
        Assert.False(draft.CanEditFeedbackPort);
        Assert.True(draft.CanEditMuteNote);
        Assert.True(draft.HasValidationError);
        draft.MuteNoteText = "";
        Assert.False(draft.CanEditMuteNote);
        Assert.False(draft.HasValidationError);
        Assert.Null(draft.ToModel().MuteNote);
        Assert.Null(draft.ToModel().FeedbackPort);

        draft.Mode = MidiVolumeControlMode.Absolute;
        draft.TargetKind = MidiVolumeTargetKind.ForegroundApp;
        Assert.False(draft.CanEditSoftTakeover);
        Assert.False(draft.CanEditFeedbackPort);
    }

    [Fact]
    public void Feedback_InvalidPortAndNoteAreRejectedWithoutTruncation()
    {
        var draft = CreateFeedbackDraft();
        draft.FeedbackPort = new string('a', 32);
        Assert.True(draft.HasValidationError);
        Assert.False(draft.CanEditMuteNote);
        draft.FeedbackPort = new string('a', 31);
        Assert.False(draft.HasValidationError);
        Assert.True(draft.CanEditMuteNote);
        foreach (string text in new[] { "128", "1000", "-1", "+3", "4.5" })
        {
            draft.MuteNoteText = text;
            Assert.Equal(LocalizationService.English["Validation_MidiFeedbackHelp"], draft.ValidationError);
        }
    }

    private static MidiVolumeMappingDraftViewModel CreateFeedbackDraft() => new(
        new MidiVolumeMapping { Control = "Midi:Ch1:CC7" },
        LocalizationService.English,
        static () => { },
        static _ => { },
        static _ => { });

    [Fact]
    public void AreEquivalent_HandlesDifferencesToleranceAppNormalizationAndNaN()
    {
        var a = new MidiVolumeMapping
        {
            Enabled = true,
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "Spotify.exe",
            Mode = MidiVolumeControlMode.Absolute,
            MinPercent = 10f,
            MaxPercent = 90f,
        };
        var b = new MidiVolumeMapping
        {
            Enabled = true,
            Control = "  midi:ch1:cc7 ",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "spotify",
            Mode = MidiVolumeControlMode.Absolute,
            MinPercent = 10.002f,
            MaxPercent = 90f,
        };

        Assert.True(MidiVolumeMappingDraftViewModel.AreEquivalent([a], [b]));
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([a], []));

        MidiVolumeMapping disabled = b.Clone();
        disabled.Enabled = false;
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([a], [disabled]));

        MidiVolumeMapping otherApp = b.Clone();
        otherApp.TargetAppName = "discord";
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([a], [otherApp]));

        MidiVolumeMapping otherMax = b.Clone();
        otherMax.MaxPercent = 80f;
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([a], [otherMax]));

        MidiVolumeMapping relA = a.Clone();
        relA.Mode = MidiVolumeControlMode.RelativeTwosComplement;
        relA.RelativeStepPercent = 2f;
        MidiVolumeMapping relB = b.Clone();
        relB.Mode = MidiVolumeControlMode.RelativeTwosComplement;
        relB.RelativeStepPercent = 4f;
        Assert.False(MidiVolumeMappingDraftViewModel.AreEquivalent([relA], [relB]));

        relA.RelativeStepPercent = float.NaN;
        relB.RelativeStepPercent = float.NaN;
        Assert.True(MidiVolumeMappingDraftViewModel.AreEquivalent([relA], [relB]));
    }

    [Fact]
    public void ConflictKinds_AndLearnStatusHints_SurfaceDistinctLocalizedMessages()
    {
        var draft = new MidiVolumeMappingDraftViewModel(
            new MidiVolumeMapping { Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MainOutput },
            LocalizationService.English,
            static () => { },
            static _ => { },
            static _ => { });

        draft.SetConflict(MidiVolumeConflictKind.DuplicateVolumeControl);
        Assert.Equal(LocalizationService.English["Validation_MidiDuplicateVolumeControlGuidance"], draft.ValidationError);

        draft.SetConflict(MidiVolumeConflictKind.ShortcutConflict);
        Assert.Equal(LocalizationService.English["Validation_MidiShortcutConflictGuidance"], draft.ValidationError);

        draft.SetConflict(MidiVolumeConflictKind.None);
        Assert.False(draft.HasValidationError);

        draft.IsLearning = true;
        draft.SetLearnStatusHint(MidiLearnStatusHint.NoPortsDetected);
        Assert.Equal(LocalizationService.English["Ui_MidiListeningNoPorts"], draft.ControlDisplay);

        draft.SetLearnStatusHint(MidiLearnStatusHint.NonContinuousInput);
        Assert.Equal(LocalizationService.English["Ui_MidiListeningNeedContinuous"], draft.ControlDisplay);

        draft.IsLearning = false;
        draft.IsLearning = true;
        Assert.Equal(LocalizationService.English["Ui_MidiListening"], draft.ControlDisplay);
    }
}
