using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineConditionEditorTests
{
    [Fact]
    public void InputFirstPairKeepsRolesAndMuteChecksAcrossEditsAndReset()
    {
        var routine = new AudioRoutine
        {
            Name = "Call",
            MasterVolumePercent = 35,
            Conditions = new()
            {
                Device = new() { Id = "mic", Name = "Studio Mic", Playback = false },
                DeviceMustBeCommunicationsDefault = true,
                DeviceMuted = false,
                SecondDevice = new() { Id = "dac", Name = "USB DAC" },
                SecondDeviceMuted = true,
                DefaultOutputMuted = false,
                DefaultInputMuted = true,
                Website = "meet.google.com",
                WebsiteAudioRequired = false,
            },
        };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        Assert.Null(editor.Validate());
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal(5, editor.ConfiguredConditionsCount);
        Assert.Equal(3, editor.RequiredInputStateIndex);
        Assert.Equal(2, editor.RequiredInputMuteIndex);
        Assert.Equal(1, editor.RequiredDeviceMuteIndex);
        Assert.Equal(1, editor.DefaultOutputMuteIndex);
        Assert.Equal(0, editor.DefaultInputMuteIndex);
        Assert.Equal(1, editor.RequiredWebsiteStateIndex);
        Assert.Equal(routine.Conditions, editor.BuildRoutine().Conditions);

        editor.RequireInputDevice = false;
        editor.RequireDefaultInputMute = editor.RequireDefaultOutputMute = false;
        editor.RequireWebsite = false;
        editor.RequiredDeviceStateIndex = 3;
        var single = editor.BuildRoutine().Conditions;
        Assert.Equal(new RoutineConditions
        {
            Device = routine.Conditions.SecondDevice,
            DeviceMuted = true,
            DeviceMustBeCommunicationsDefault = true,
        }, single);
        Assert.Equal(1, editor.ConfiguredConditionsCount);
        editor.RequiredDeviceStateIndex = 1;
        Assert.False(editor.CanCheckOutputMute);
        Assert.Null(editor.BuildRoutine().Conditions.DeviceMuted);
        editor.RequiredDeviceStateIndex = 0;
        Assert.True(editor.BuildRoutine().Conditions.DeviceMuted);
        editor.ResetToInitialState();
        Assert.Equal(routine.Conditions, editor.BuildRoutine().Conditions);
        Assert.False(editor.HasUnsavedChanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpposingChecksOnTheSameDefaultLinkToTheCorrectCondition(bool output)
    {
        var routine = new AudioRoutine
        {
            Name = "Default",
            MasterVolumePercent = 40,
            Conditions = new()
            {
                Device = new() { Id = "audio", Name = "Studio", Playback = output },
                DeviceMustBeDefault = true,
                DeviceMuted = false,
            },
        };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        if (output) editor.RequireDefaultOutputMute = true;
        else editor.RequireDefaultInputMute = true;
        Assert.NotNull(editor.Validate());
        var issue = Assert.Single(editor.ValidationIssues);
        Assert.Equal(output ? "DefaultOutputMute" : "DefaultInputMute", issue.FieldKey);
        Assert.Equal(RoutineEditorSection.Conditions, issue.Section);
        if (output) editor.DefaultOutputMuteIndex = 1;
        else editor.DefaultInputMuteIndex = 1;
        Assert.Null(editor.Validate());
        Assert.Empty(editor.ValidationIssues);
    }

    [Fact]
    public void WebsiteIsExplicitlyEnabledAndRequiresAnExactHost()
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Call", MasterVolumePercent = 50 }, preloadNetworks: false);
        editor.RequireWebsite = true;
        Assert.True(editor.HasUnsavedChanges);
        Assert.NotNull(editor.Validate());
        editor.RequiredWebsite = "https://meet.google.com/call";
        Assert.Equal("RequiredWebsite", Assert.Single(editor.ValidationIssues).FieldKey);
        Assert.NotNull(editor.Validate());
        editor.RequiredWebsite = "  MEET.Google.com  ";
        Assert.Null(editor.Validate());
        Assert.Equal("meet.google.com", editor.BuildRoutine().Conditions.Website);
        Assert.Contains("meet.google.com", editor.ConditionsSummary, StringComparison.Ordinal);
        editor.RequiredWebsiteStateIndex = 1;
        Assert.False(editor.BuildRoutine().Conditions.WebsiteAudioRequired);
        editor.RequireWebsite = false;
        Assert.False(editor.HasUnsavedChanges);
        Assert.False(editor.BuildRoutine().Conditions.HasRequirements);
        editor.ResetToInitialState();
        Assert.Empty(editor.RequiredWebsite);
        Assert.Equal(0, editor.RequiredWebsiteStateIndex);
    }
}
