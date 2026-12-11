using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineEditorInputMonitoringAndTemplateTests
{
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
        using var existingEditor = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Existing", MasterVolumePercent = 40 }, preloadNetworks: false);
        Assert.False(existingEditor.ShowStarterTemplates);

        using var nightEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        Assert.True(nightEditor.ShowStarterTemplates);
        nightEditor.ApplyStarterTemplate(RoutineStarterTemplate.NightVolumeCap);
        Assert.False(nightEditor.ShowStarterTemplates);
        Assert.Equal("25", nightEditor.MasterVolumePercentText);
        Assert.True(nightEditor.RequireTimeWindow);
        Assert.Equal("22:00", nightEditor.ConditionStart);
        Assert.Equal("07:00", nightEditor.ConditionEnd);
        Assert.Equal(RoutineEditorSection.Conditions, nightEditor.SelectedSection);

        using var gamingEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        gamingEditor.ApplyStarterTemplate(RoutineStarterTemplate.GamingHeadset);
        Assert.Equal("65", gamingEditor.MasterVolumePercentText);
        Assert.Equal("85", gamingEditor.MicVolumePercentText);
        Assert.True(gamingEditor.RestorePreviousAudioOnDeactivate);
        Assert.Equal(RoutineTriggerKind.SteamBigPicture, Assert.Single(gamingEditor.TriggerEntries).Trigger.Kind);

        using var workEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        workEditor.ApplyStarterTemplate(RoutineStarterTemplate.WorkCalls);
        Assert.Equal(RoutineInputMonitoringAction.Disable, workEditor.InputMonitoringAction);
        Assert.True(workEditor.ShowInTrayMenu);

        using var appEditor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        appEditor.ApplyStarterTemplate(RoutineStarterTemplate.PerAppRouting);
        Assert.True(appEditor.RouteToApplication);
    }

    private sealed class CallbackAudioChange(Action onRestore) : IRoutineAudioChange
    {
        public void Restore() => onRestore();
        public void Dispose() { }
    }
}
