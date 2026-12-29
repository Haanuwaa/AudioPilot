using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class RoutineEditorViewModelTests
{
    private sealed class TravelClock : TimeProvider
    {
        internal TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public override TimeZoneInfo LocalTimeZone => Zone;
    }

    [Theory]
    [InlineData("", "Tokyo Standard Time")]
    [InlineData("Pacific Standard Time", "Pacific Standard Time")]
    public void ChangingWindowsZoneWhileEditingSeedsOnlyNewScheduleEntries(string configured, string expected)
    {
        var clock = new TravelClock();
        var saved = new AudioRoutine
        {
            Name = "Travel",
            OutputVolumePercent = 50,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, TimeZoneId = "UTC", Time = new(8, 0) }]
        };
        using var editor = new RoutineEditorViewModel([], [], saved, scheduleTimeZoneId: configured, clock: clock);
        clock.Zone = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time");
        editor.RequireTimeWindow = true;
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "Scheduled";
        draft.ScheduleTime = new(9, 0);
        Assert.Equal(expected, draft.ScheduleTimeZoneId);
        Assert.Equal(expected, editor.ConditionTimeZoneId);
        clock.Zone = TimeZoneInfo.Utc;
        editor.RequireTimeWindow = false;
        editor.RequireTimeWindow = true;
        Assert.True(editor.ConfirmTriggerEdit());
        var result = editor.BuildRoutine();
        Assert.Equal(expected, result.Conditions.TimeWindow!.TimeZoneId);
        Assert.Equal("UTC", result.Triggers[0].TimeZoneId);
        Assert.Equal(expected, result.Triggers[1].TimeZoneId);
        Assert.Equal("UTC", Assert.Single(saved.Triggers).TimeZoneId);
    }

    [Fact]
    public void DeviceActivityDuckingWarningExplainsRestorationAndLinksToItsCheckbox()
    {
        var routine = new AudioRoutine
        {
            Name = "Call",
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() }],
            AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 35, Duck = true }],
        };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        var issue = Assert.Single(editor.ValidationIssues, issue => issue.Message.Key == "Routine_ActivityNeedsRestore");
        Assert.Equal(RoutineEditorSection.Triggers, issue.Section);
        Assert.Equal("RestorePreviousAudio", issue.FieldKey);
        editor.RestorePreviousAudioOnDeactivate = true;
        Assert.Null(editor.Validate());
    }

    [Theory]
    [InlineData(true, "PlayCompletionSound")]
    [InlineData(false, "InputMonitoring")]
    [InlineData(true, "OutputDevice")]
    [InlineData(false, "InputDevice")]
    [InlineData(true, "Communications")]
    [InlineData(false, "CommunicationsInput")]
    [InlineData(true, "AppAudioRules")]
    public void DeviceActivityFeedbackGoesToTheOffendingAction(bool playback, string field)
    {
        var routine = new AudioRoutine
        {
            Name = "Studio",
            OutputVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { Playback = playback } }],
            RestorePreviousAudioOnDeactivate = true,
        };
        if (field == "AppAudioRules")
            routine.AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", Output = new() { Id = "dac", Name = "DAC" } }];
        using var editor = new RoutineEditorViewModel([new() { Id = "dac", Name = "DAC" }],
            [new() { Id = "mic", Name = "Mic" }], routine, preloadNetworks: false);
        if (field == "PlayCompletionSound") editor.PlaySoundAfterApplying = true;
        if (field == "InputMonitoring") editor.InputMonitoringAction = RoutineInputMonitoringAction.Enable;
        if (field == "Communications") editor.SelectedCommunicationsOutputIndex = 1;
        if (field == "CommunicationsInput") editor.SelectedCommunicationsInputIndex = 1;
        if (field is "InputDevice" or "OutputDevice")
        {
            editor.SelectedOutputIndex = 1;
            editor.SelectedInputIndex = 1;
        }
        var issue = Assert.Single(editor.ValidationIssues, issue => issue.Message.Key == "Routine_ActivityFeedback");
        Assert.Equal(RoutineEditorSection.Actions, issue.Section);
        Assert.Equal(field, issue.FieldKey);
    }

    [Theory]
    [InlineData("Scheduled")]
    [InlineData("Audio device activity")]
    [InlineData("Power source")]
    [InlineData("OBS Studio")]
    public void AutomaticTriggerDraftPreservesItsOptionsThroughEditCancelAndReset(string mode)
    {
        using var editor = new RoutineEditorViewModel([], [], suggestedName: "Desk", preloadNetworks: false)
        {
            OutputVolumePercentText = "45",
        };
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = mode;
        if (mode == "Scheduled")
        {
            draft.ScheduleTime = new(22, 30);
            draft.IsScheduleRange = true;
            draft.ScheduleEnd = draft.ScheduleTime;
            Assert.False(editor.ConfirmTriggerEdit());
            draft.ScheduleEnd = new(7, 15);
            Assert.True(draft.EndsNextDay);
        }
        else if (mode == "Audio device activity") draft.SelectedActivity = editor.ActivityChoices[3];
        else if (mode == "OBS Studio") draft.SelectedObsActivity = ObsActivity.Recording;
        else draft.PowerSourceIndex = 2;
        Assert.True(editor.ConfirmTriggerEdit());
        var saved = editor.BuildRoutine();
        var trigger = Assert.Single(saved.Triggers);
        Assert.Equal(mode != "Power source", saved.RestorePreviousAudioOnDeactivate);
        if (mode == "Scheduled") Assert.Equal(new TimeOnly(7, 15), trigger.EndTime);
        else if (mode == "Audio device activity") Assert.True(trigger.Activity is { Playback: true, DefaultOnly: true });
        else if (mode == "OBS Studio") Assert.Equal(ObsActivity.Recording, trigger.Obs);
        else Assert.Equal(RoutinePowerSource.Battery, trigger.PowerSource);

        using var reopened = new RoutineEditorViewModel([], [], saved, preloadNetworks: false);
        reopened.EditAutomaticTrigger(Assert.Single(reopened.TriggerEntries));
        reopened.ActiveTriggerDraft!.SelectedTriggerMode = "Network";
        reopened.CancelTriggerEdit();
        Assert.Equal(saved.TriggerFingerprint, reopened.BuildRoutine().TriggerFingerprint);
        reopened.RemoveSelectedTrigger();
        reopened.ResetToInitialState();
        Assert.Equal(saved.TriggerFingerprint, reopened.BuildRoutine().TriggerFingerprint);
        Assert.Equal(saved.RestorePreviousAudioOnDeactivate, reopened.RestorePreviousAudioOnDeactivate);
        Assert.Null(reopened.Validate());
    }

    [Theory]
    [InlineData(2, RoutineApplicationState.Playback, true)]
    [InlineData(5, RoutineApplicationState.Recording, false)]
    [InlineData(6, RoutineApplicationState.Foreground, true)]
    [InlineData(7, RoutineApplicationState.Foreground, false)]
    public void RequirementsRetainIndependentDirectionsAndAppPredicate(int index, RoutineApplicationState state, bool positive)
    {
        var routine = new AudioRoutine
        {
            Name = "Desk",
            OutputVolumePercent = 40,
            Conditions = new()
            {
                Device = new() { Id = "mic", Name = "Microphone", Playback = false },
                DeviceAvailable = false,
                SecondDevice = new() { Id = "dac", Name = "Headphones" },
                SecondDeviceMustBeDefault = true,
                PowerSource = RoutinePowerSource.Battery,
                Activity = new() { Playback = true, DefaultOnly = true },
                ActivityRequired = false,
                ApplicationPath = @"C:\Apps\Music.exe",
                ApplicationState = state,
                ApplicationStateRequired = positive,
            },
        };
        using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        Assert.Equal(index, editor.RequiredApplicationStateIndex);
        Assert.Equal(1, editor.RequiredInputStateIndex);
        Assert.Equal(2, editor.RequiredDeviceStateIndex);
        Assert.Equal(routine.Conditions, editor.BuildRoutine().Conditions);
        editor.RequireInputDevice = false;
        var single = editor.BuildRoutine().Conditions;
        Assert.Null(single.SecondDevice);
        Assert.Equal("dac", single.Device?.Id);
        Assert.True(single.DeviceMustBeDefault);
        editor.RequirePower = editor.RequireActivity = false;
        editor.RequiredApplicationPath = string.Empty;
        Assert.NotNull(editor.Validate());
        editor.ResetToInitialState();
        Assert.Equal(routine.Conditions, editor.BuildRoutine().Conditions);
        Assert.Null(editor.Validate());
    }

    [Fact]
    public void RoutineSound_DefaultsOffAndKeepsTheEditedPreference()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false);
        Assert.False(editor.PlaySoundAfterApplying);
        editor.Name = "Headset";
        editor.OutputVolumePercentText = "50";
        editor.PlaySoundAfterApplying = true;
        using var reopened = new RoutineEditorViewModel([], [], editor.BuildRoutine(), preloadNetworks: false);
        Assert.True(reopened.PlaySoundAfterApplying);
        reopened.PlaySoundAfterApplying = false;
        Assert.False(reopened.BuildRoutine().PlaySoundAfterApplying);
    }

    [Fact]
    public void FractionalVolumeTargetsRoundTripWithEitherDecimalSeparator()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false)
        {
            Name = "Quiet",
            OutputVolumePercentText = "12.5",
            InputVolumePercentText = "25,5",
        };
        AudioRoutine routine = editor.BuildRoutine();
        Assert.Equal(12.5m, routine.OutputVolumePercent);
        Assert.Equal(25.5m, routine.InputVolumePercent);

        using var reopened = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
        Assert.Equal(12.5m, reopened.BuildRoutine().OutputVolumePercent);
        Assert.Equal(25.5m, reopened.BuildRoutine().InputVolumePercent);
    }

    [Fact]
    public async Task NetworkChoicesAndSavedTriggers_PreserveDistinctExactNames()
    {
        var source = new AudioRoutine
        {
            Name = "Network identities",
            OutputVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.Network, NetworkName = "office" }],
            Conditions = new() { ConnectedNetwork = "Office" },
        };
        using var editor = new RoutineEditorViewModel([], [], source, preloadNetworks: false,
            loadAvailableNetworkNamesAsync: _ => Task.FromResult(new NetworkDiscoveryResult(["Office", "office", " Office "])));
        await editor.RefreshNetworksAsync(forceRefresh: true);
        Assert.Equal("office", editor.SelectedAvailableNetworkName);
        Assert.Equal("Office", editor.SelectedRequiredNetworkName);
        Assert.Equal(3, editor.AvailableNetworkNames.Count);
        editor.EditAutomaticTrigger(Assert.Single(editor.TriggerEntries));
        editor.SelectedAvailableNetworkName = " Office ";
        Assert.True(editor.ConfirmTriggerEdit());

        AudioRoutine saved = editor.BuildRoutine();
        Assert.Equal(" Office ", Assert.Single(saved.Triggers).Normalize().NetworkName);
        Assert.Equal("Office", saved.Conditions.ConnectedNetwork);
        AudioRoutine roundTrip = System.Text.Json.JsonSerializer.Deserialize<AudioRoutine>(
            System.Text.Json.JsonSerializer.Serialize(saved, SettingsJson.Options), SettingsJson.Options)!;
        Assert.Equal(" Office ", Assert.Single(roundTrip.Triggers).NetworkName);
        Assert.Equal("Office", roundTrip.Conditions.ConnectedNetwork);
    }

    [Fact]
    public void ResolvedApplicationNames_KeepTriggerRequirementAndRoutingIdentitiesSeparate()
    {
        using var editor = new RoutineEditorViewModel([], [], preloadNetworks: false)
        {
            SelectedTriggerMode = "Application",
            TriggerAppPath = "Example.Trigger_1234567890abc!Main",
            RequiredApplicationPath = "Example.Required_1234567890abc!Player",
            RouteToApplication = true,
            TargetAppPath = "Example.Route_1234567890abc!Output",
        };
        editor.SetPackagedApplicationDisplayNames(
        [
            new("Trigger app", editor.TriggerAppPath, "Example.Trigger_1234567890abc", "Main"),
            new("Required app", editor.RequiredApplicationPath, "Example.Required_1234567890abc", "Player"),
            new("Routing app", editor.TargetAppPath, "Example.Route_1234567890abc", "Output"),
        ]);
        editor.SetResolvedPackagedAppDisplayName("Picked requirement", editor.RequiredApplicationPath);
        Assert.Equal("Trigger app", editor.ResolvedTriggerAppTargetDisplayName);
        Assert.Equal("Picked requirement", editor.ResolvedRequiredApplicationName);
        Assert.Equal("Routing app", editor.ResolvedRoutingApplicationName);
        Assert.Contains("Running: Picked requirement", editor.ConditionsSummary, StringComparison.Ordinal);
        Assert.Equal("Example.Required_1234567890abc!Player", editor.BuildRoutine().Conditions.ApplicationPath);
        editor.RequiredApplicationPath = @"C:\Apps\Reader.exe";
        Assert.Equal("Reader", editor.ResolvedRequiredApplicationName);
        editor.RequiredApplicationPath = string.Empty;
        Assert.False(editor.HasResolvedRequiredApplication);
        Assert.Equal("Trigger app", editor.ResolvedTriggerAppTargetDisplayName);
        editor.RouteToApplication = false;
        Assert.False(editor.HasResolvedRoutingApplication);
    }

    [Fact]
    public void CollapsedSections_SummarizeTheirCurrentValuesAndNotifyWhenTheyChange()
    {
        using var editor = new RoutineEditorViewModel([new() { Id = "speaker", Name = "Desk speakers" }],
            [new() { Id = "mic", Name = "Desk microphone" }], preloadNetworks: false);
        Assert.Equal("Leave unchanged", editor.CommunicationsSummary);
        Assert.Equal("Leave unchanged", editor.VolumeTargetsSummary);
        Assert.Equal("No cycle group", editor.HotkeyCyclingSummary);
        Assert.Equal("No requirements", editor.ConditionsSummary);
        var changed = new HashSet<string?>();
        editor.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        editor.SelectedCommunicationsOutputIndex = 1;
        editor.SelectedCommunicationsInputIndex = 1;
        Assert.Contains("Desk speakers", editor.CommunicationsSummary);
        Assert.Contains("Desk microphone", editor.CommunicationsSummary);
        editor.OutputVolumePercentText = "35";
        editor.InputMuteAction = RoutineMuteAction.Mute;
        Assert.Contains("35%", editor.VolumeTargetsSummary);
        Assert.Contains("Input muted", editor.VolumeTargetsSummary);
        editor.HotkeyCycleGroup = " Desk ";
        Assert.Equal("Group: Desk", editor.HotkeyCyclingSummary);
        editor.RequiredNetworkName = "Home";
        Assert.Contains("Home", editor.ConditionsSummary);
        Assert.Contains(nameof(editor.CommunicationsSummary), changed);
        Assert.Contains(nameof(editor.VolumeTargetsSummary), changed);
        Assert.Contains(nameof(editor.HotkeyCyclingSummary), changed);
        Assert.Contains(nameof(editor.ConditionsSummary), changed);
        editor.OutputVolumePercentText = "bad";
        Assert.Contains("Enter volume levels from 0 to 100", editor.VolumeTargetsSummary);
        editor.RequireDevice = true;
        Assert.Contains("Choose the required", editor.ConditionsSummary);
        editor.RequireTimeWindow = true;
        editor.ConditionStart = "bad";
        Assert.Contains("Enter valid start", editor.ConditionsSummary);
    }

    [Fact]
    public void BuildingAnUnchangedTrigger_DoesNotRefreshItsSummaryOrUnrelatedControls()
    {
        using var model = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Name = "Scheduled",
            OutputVolumePercent = 40,
            Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new(9, 0), TimeZoneId = "UTC" }]
        }, preloadNetworks: false);
        model.BuildRoutine();
        int notifications = 0;
        model.PropertyChanged += (_, _) => notifications++;
        foreach (var trigger in model.TriggerEntries) trigger.PropertyChanged += (_, _) => notifications++;
        model.BuildRoutine();
        model.BuildRoutine();
        Assert.Equal(0, notifications);
        model.NotifyBeforeScheduledRun = true;
        Assert.True(Assert.Single(model.BuildRoutine().Triggers).NotifyBeforeRun);
    }

    [Fact]
    public void Summary_TracksActionsManualAccessAndConditionsWithoutCommittingTriggerDrafts()
    {
        using var editor = new RoutineEditorViewModel([], [], loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync) { Name = "Desk" };
        Assert.False(editor.IsHotkeyCyclingExpanded);
        Assert.False(editor.IsConditionsExpanded);
        Assert.Contains("Choose at least one audio action", editor.EditorSummary);
        Assert.Contains("Manual (Run now or CLI)", editor.EditorSummary);
        int summaryChanges = 0;
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(editor.EditorSummary)) summaryChanges++; };
        editor.OutputVolumePercentText = "45";
        Assert.Null(editor.Validate());
        AudioRoutine manual = editor.BuildRoutine();
        Assert.True(manual.Enabled);
        Assert.Empty(manual.Hotkey);
        Assert.False(manual.ShowInTrayMenu);
        Assert.Empty(manual.Triggers);
        editor.EditorHotkey.LoadFromString("Ctrl+Alt+R");
        Assert.True(summaryChanges > 0);
        Assert.Contains("45%", editor.EditorSummary);
        Assert.Contains("Ctrl+Alt+R", editor.EditorSummary);
        editor.RequiredNetworkName = "Home";
        Assert.Contains("Only when:", editor.EditorSummary);
        Assert.Contains("Home", editor.EditorSummary);
        editor.AddAutomaticTrigger();
        editor.SelectedTriggerMode = "Network";
        editor.TriggerNetworkName = "Draft network";
        Assert.Contains("not included until you confirm", editor.EditorSummary);
        Assert.DoesNotContain("Draft network", editor.EditorSummary);
        Assert.Empty(editor.TriggerEntries);
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Contains("Draft network", editor.EditorSummary);
        editor.EditAutomaticTrigger(editor.TriggerEntries[0]);
        editor.TriggerNetworkName = "Changed network";
        Assert.DoesNotContain("Changed network", editor.EditorSummary);
        editor.CancelTriggerEdit();
        Assert.Contains("Draft network", editor.EditorSummary);
        editor.OutputVolumePercentText = "bad";
        Assert.Contains("Enter volume levels", editor.EditorSummary);
        editor.RequireTimeWindow = true;
        editor.ConditionStart = "bad";
        Assert.Contains("Enter valid start", editor.EditorSummary);
    }

    [Fact]
    public void ManualAppRoutingShowsTheTargetAsAnActionAndManualAsTheTrigger()
    {
        var routine = new AudioRoutine
        {
            Name = "Calls",
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Chat.exe",
            OutputDeviceId = "usb",
            OutputDeviceName = "Headset",
            PlaySoundAfterApplying = true,
        };
        var localization = LocalizationService.English;
        using var editor = new RoutineEditorViewModel([new() { Id = "usb", Name = "Headset" }], [], routine, preloadNetworks: false);
        Assert.Contains(localization["Routine_RunManually"], routine.TriggerSummary, StringComparison.Ordinal);
        Assert.Equal("• " + localization["Routine_RunManually"], editor.PreviewWhenPresentation(localization));
        Assert.Contains("Headset", editor.PreviewThenPresentation(localization), StringComparison.Ordinal);
        Assert.Contains(localization["Routine_PlaySoundAfterApplying"], editor.EditorSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingConfiguredOptions_OpenAndSummaryUpdatesWhenHotkeyIsCleared()
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Hotkey = "Ctrl+Alt+R",
            HotkeyCycleGroup = "Desk",
            OutputVolumePercent = 40,
            Conditions = new() { ConnectedNetwork = "Home" },
        });
        Assert.True(editor.IsHotkeyCyclingExpanded);
        Assert.True(editor.IsConditionsExpanded);
        Assert.Contains("Cycle group: Desk", editor.EditorSummary);
        int notifications = 0;
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(editor.EditorSummary)) notifications++; };
        editor.EditorHotkey.LoadFromString("");
        Assert.True(notifications > 0);
        Assert.DoesNotContain("Ctrl+Alt+R", editor.EditorSummary);
    }

    [Fact]
    public void TriggerLimit_IsEnforcedBeforeEditingAndRemovalAllowsAnotherDraft()
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Triggers = [.. Enumerable.Range(0, AudioRoutine.MaxAutomaticTriggers).Select(index => new RoutineTrigger { Kind = RoutineTriggerKind.Scheduled, Time = new TimeOnly(9, index) })],
        });
        Assert.False(editor.CanAddAutomaticTrigger);
        editor.AddAutomaticTrigger();
        Assert.False(editor.IsEditingAutomaticTrigger);
        Assert.Equal(AudioRoutine.MaxAutomaticTriggers, editor.TriggerEntries.Count);
        editor.RemoveAutomaticTrigger(editor.TriggerEntries[0]);
        Assert.True(editor.CanAddAutomaticTrigger);
        editor.AddAutomaticTrigger();
        Assert.True(editor.IsEditingAutomaticTrigger);
        Assert.Equal(AudioRoutine.MaxAutomaticTriggers - 1, editor.TriggerEntries.Count);
        editor.CancelTriggerEdit();
        Assert.True(editor.CanAddAutomaticTrigger);
    }

    [Fact]
    public void TriggerDrafts_RequireConfirmationAndCancelWithoutChangingConfiguredTriggers()
    {
        using var editor = new RoutineEditorViewModel([], []) { Name = "Desk", OutputVolumePercentText = "50", ShowInTrayMenu = true };
        Assert.Empty(editor.TriggerEntries);
        editor.AddAutomaticTrigger();
        Assert.True(editor.IsEditingAutomaticTrigger);
        Assert.False(editor.CanSaveRoutine);
        Assert.Empty(editor.TriggerEntries);
        Assert.False(editor.ConfirmTriggerEdit());
        Assert.NotNull(editor.TriggerEditorError);
        editor.CancelTriggerEdit();
        Assert.Empty(editor.TriggerEntries);
        Assert.False(editor.HasAutomaticTriggers);
        Assert.Null(editor.Validate());
        editor.AddAutomaticTrigger();
        editor.TriggerAppPath = @"C:\Apps\Game.exe";
        Assert.True(editor.ConfirmTriggerEdit());
        var entry = Assert.Single(editor.TriggerEntries);
        string identity = entry.Trigger.Id;
        Assert.DoesNotContain("No triggers configured", entry.Summary);
        editor.RestorePreviousAudioOnDeactivate = true;
        editor.EditAutomaticTrigger(entry);
        editor.SelectedTriggerMode = "Scheduled";
        editor.ScheduleTime = new TimeOnly(10, 15);
        Assert.Equal(RoutineTriggerKind.Application, entry.Trigger.Kind);
        editor.CancelTriggerEdit();
        Assert.Equal(RoutineTriggerKind.Application, entry.Trigger.Kind);
        Assert.True(editor.RestorePreviousAudioOnDeactivate);
        editor.EditAutomaticTrigger(entry);
        editor.SelectedTriggerMode = "Scheduled";
        editor.ScheduleTime = new TimeOnly(10, 15);
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Equal(identity, entry.Trigger.Id);
        Assert.Equal(RoutineTriggerKind.Scheduled, entry.Trigger.Kind);
        Assert.False(editor.RestorePreviousAudioOnDeactivate);
        editor.AddAutomaticTrigger();
        editor.SelectedTriggerMode = "Scheduled";
        editor.ScheduleTime = new TimeOnly(10, 15);
        Assert.False(editor.ConfirmTriggerEdit());
        Assert.Contains("already configured", editor.TriggerEditorError);
        Assert.Single(editor.TriggerEntries);
        editor.CancelTriggerEdit();
        editor.RemoveAutomaticTrigger(entry);
        Assert.Empty(editor.TriggerEntries);
        Assert.Empty(editor.BuildRoutine().Triggers);
        Assert.Null(editor.Validate());
    }

    [Fact]
    public void TriggerEditing_PreservesRowIdentityAndDoesNotRaiseCollectionReplacement()
    {
        using var editor = new RoutineEditorViewModel([], []) { SelectedTriggerMode = "Application" };
        var entry = Assert.Single(editor.TriggerEntries);
        int replacements = 0;
        int summaryUpdates = 0;
        editor.TriggerEntries.CollectionChanged += (_, _) => replacements++;
        entry.PropertyChanged += (_, args) => { if (args.PropertyName == "Summary") summaryUpdates++; };
        editor.TriggerAppPath = @"C:\Apps\Game.exe";
        Assert.Same(entry, Assert.Single(editor.TriggerEntries));
        Assert.Contains("Game", entry.Summary, StringComparison.Ordinal);
        Assert.Equal(0, replacements);
        Assert.True(summaryUpdates > 0);
        editor.AddAutomaticTrigger();
        editor.SelectedTriggerMode = "Scheduled";
        editor.ScheduleTime = new TimeOnly(8, 30);
        Assert.True(editor.ConfirmTriggerEdit());
        editor.SelectedTriggerIndex = 0;
        Assert.Equal(@"C:\Apps\Game.exe", editor.TriggerAppPath);
        editor.SelectedTriggerIndex = 1;
        Assert.Equal(new TimeOnly(8, 30), editor.ScheduleTime);
        editor.RemoveSelectedTrigger();
        editor.RemoveSelectedTrigger();
        Assert.Empty(editor.BuildRoutine().Triggers);
        Assert.True(editor.IsHotkeyTriggerSelected);
        editor.AddAutomaticTrigger();
        Assert.False(editor.IsHotkeyTriggerSelected);
        Assert.Empty(editor.TriggerEntries);
        Assert.False(editor.ConfirmTriggerEdit());
        editor.TriggerAppPath = @"C:\Apps\NewGame.exe";
        Assert.True(editor.ConfirmTriggerEdit());
        Assert.Single(editor.BuildRoutine().Triggers);
    }

    [Fact]
    public void DeviceActivityPreservesSpecificEndpointsDuringRefreshAndRename()
    {
        var inputs = new ObservableCollection<CycleDevice> { new() { Id = "in", StableId = "stable", Name = "Mic" } };
        using var editor = new RoutineEditorViewModel([], inputs, preloadNetworks: false)
        {
            Name = "Desk",
            OutputVolumePercentText = "40",
            RequireActivity = true,
        };
        editor.SelectedRequiredActivity = editor.ActivityChoices.Single(item => item.Device != null);
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "Audio device activity";
        draft.SelectedActivity = editor.SelectedRequiredActivity;
        inputs.Clear();
        Assert.Equal("in", draft.SelectedActivity.Device?.Id);
        inputs.Add(new() { Id = "in", Name = "Renamed mic" });
        Assert.Equal("Renamed mic", draft.SelectedActivity.Device?.Name);
        Assert.Equal(editor.SelectedRequiredActivity, draft.SelectedActivity);
        Assert.Single(editor.ActivityChoices, item => item.Device != null);
        Assert.True(editor.ConfirmTriggerEdit());
        var routine = editor.BuildRoutine();
        Assert.Equal("stable", Assert.Single(routine.Triggers).Activity?.Device?.StableId);
        Assert.Equal("stable", routine.Conditions.Activity?.Device?.StableId);
    }

    [Fact]
    public void AvailabilityAndConditions_SurviveEditsRefreshAndNormalization()
    {
        var outputs = new ObservableCollection<CycleDevice> { new() { Id = "out", StableId = "stable", Name = "Speaker" } };
        using var editor = new RoutineEditorViewModel(outputs, []) { Name = "Devices", OutputVolumePercentText = "40", SelectedTriggerMode = "Device change" };
        Assert.Null(editor.Validate());
        editor.SelectedAvailabilityDevice = editor.RoutineDeviceChoices[0];
        editor.DeviceTransition = DeviceAvailabilityTransition.Disconnected;
        editor.RequireDevice = true;
        editor.RequiredDeviceStateIndex = 1;
        Assert.NotNull(editor.Validate());
        editor.SelectedRequiredDevice = editor.RoutineDeviceChoices[0];
        editor.RequiredApplicationPath = @"C:\Apps\Player.exe";
        editor.RequiredNetworkName = "Home";
        editor.AddAutomaticTrigger();
        editor.SelectedTriggerMode = "Steam Big Picture";
        Assert.True(editor.ConfirmTriggerEdit());
        editor.SelectedTriggerIndex = 0;
        Assert.Equal(DeviceAvailabilityTransition.Disconnected, editor.DeviceTransition);
        outputs.Clear();
        Assert.Equal("out", editor.SelectedAvailabilityDevice!.Id);
        Assert.Equal("out", editor.SelectedRequiredDevice!.Id);
        Assert.Null(editor.Validate());
        var settings = new Settings { Routines = new RoutinesSettings { Items = [editor.BuildRoutine()] } };
        AudioPilot.Services.Configuration.SettingsValidationService.Normalize(settings);
        var saved = Assert.Single(settings.Routines.Items);
        Assert.Equal(RoutineTriggerKind.DeviceAvailability, saved.TriggerKind);
        Assert.Equal("stable", saved.TriggerDevice!.StableId);
        using var reopened = new RoutineEditorViewModel([], [], saved);
        Assert.True(reopened.RequireDevice);
        Assert.Equal(1, reopened.RequiredDeviceStateIndex);
        Assert.False(saved.Conditions.DeviceAvailable);
        Assert.True(reopened.IsConditionsExpanded);
        Assert.Equal("Home", reopened.RequiredNetworkName);
        Assert.Equal(saved.Conditions, reopened.BuildRoutine().Conditions);
        Assert.Null(reopened.Validate());
    }

    [Fact]
    public void RemovingFirstTrigger_PreservesOtherTriggerIdentityAndRestoration()
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Name = "Desk",
            OutputVolumePercent = 40,
            Triggers = [new RoutineTrigger { Id = "first", Kind = RoutineTriggerKind.Application, AppPath = @"C:\Apps\Game.exe" }, new() { Id = "steam", Kind = RoutineTriggerKind.SteamBigPicture }],
            RestorePreviousAudioOnDeactivate = true,
        });
        editor.RemoveSelectedTrigger();
        AudioRoutine saved = editor.BuildRoutine();
        Assert.Equal(RoutineTriggerKind.SteamBigPicture, saved.TriggerKind);
        Assert.Equal("steam", Assert.Single(saved.Triggers).Id);
        Assert.True(saved.RestorePreviousAudioOnDeactivate);
        Assert.Null(editor.Validate());
        editor.SelectedTriggerIndex = 0;
        editor.RemoveSelectedTrigger();
        Assert.False(editor.BuildRoutine().RestorePreviousAudioOnDeactivate);
        Assert.False(editor.CanRemoveTrigger);
    }

    [Fact]
    public void MultipleTriggers_KeepTheirFieldsAcrossSelectionSaveAndReopen()
    {
        using var editor = new RoutineEditorViewModel([], []) { Name = "Desk", OutputVolumePercentText = "35", ShowInTrayMenu = true, SelectedTriggerMode = "Application", TriggerAppPath = @"C:\Apps\Player.exe", RestorePreviousAudioOnDeactivate = true };
        editor.AddAutomaticTrigger();
        editor.SelectedTriggerMode = "Scheduled";
        editor.ScheduleTime = new TimeOnly(9, 15);
        editor.ScheduleDays = [DayOfWeek.Monday];
        Assert.True(editor.ConfirmTriggerEdit());
        editor.SelectedTriggerIndex = 0;
        Assert.Equal(@"C:\Apps\Player.exe", editor.TriggerAppPath);
        Assert.True(editor.RestorePreviousAudioOnDeactivate);
        editor.SelectedTriggerIndex = 1;
        Assert.Equal(new TimeOnly(9, 15), editor.ScheduleTime);
        Assert.Equal(DayOfWeek.Monday, Assert.Single(editor.ScheduleDays));
        Assert.Null(editor.Validate());
        AudioRoutine saved = editor.BuildRoutine();
        Assert.Equal(RoutineTriggerKind.Application, saved.TriggerKind);
        Assert.Equal(RoutineTriggerKind.Scheduled, saved.Triggers[1].Kind);
        Assert.True(saved.RestorePreviousAudioOnDeactivate);
        using var reopened = new RoutineEditorViewModel([], [], saved);
        Assert.Equal(2, reopened.TriggerEntries.Count);
        reopened.SelectedTriggerIndex = 1;
        Assert.Equal(new TimeOnly(9, 15), reopened.ScheduleTime);
        reopened.RemoveSelectedTrigger();
        Assert.Single(reopened.BuildRoutine().Triggers);
        Assert.Equal(@"C:\Apps\Player.exe", reopened.TriggerAppPath);
    }


    [Theory]
    [InlineData("Manual")]
    [InlineData("Scheduled")]
    [InlineData("Network")]
    [InlineData("Application")]
    public void RoutingTarget_IsIndependentOfTrigger_AndSurvivesEditorRoundTrip(string trigger)
    {
        using var viewModel = new RoutineEditorViewModel([new CycleDevice { Id = "out", Name = "Speakers" }], [],
            loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            Name = "Separate action",
            SelectedOutputIndex = 1,
            SelectedTriggerMode = trigger,
            TriggerAppPath = @"C:\Apps\Trigger.exe",
            NetworkTriggerDirection = NetworkTriggerDirection.Disconnect,
            ShowInTrayMenu = true,
            RoutingScopeIndex = 1,
            TargetAppPath = @"C:\Apps\Target.exe",
        };
        Assert.Null(viewModel.Validate());
        var routine = viewModel.BuildRoutine();
        Assert.True(routine.RouteToApplication);
        Assert.Equal(@"C:\Apps\Target.exe", routine.TargetAppPath);
        using var reopened = new RoutineEditorViewModel([new CycleDevice { Id = "out", Name = "Speakers" }], [], routine,
            loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync);
        Assert.Equal(1, reopened.RoutingScopeIndex);
        Assert.Equal(routine.TargetAppPath, reopened.TargetAppPath);
        reopened.TargetAppPath = "";
        Assert.NotNull(reopened.Validate());
        reopened.RoutingScopeIndex = 0;
        Assert.Null(reopened.Validate());
        Assert.Empty(reopened.BuildRoutine().TargetAppPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeviceRefresh_PreservesBoundSelectionThroughDisconnectAndReconnect(bool output)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            ObservableCollection<CycleDevice> devices = [new() { Id = "device-1", Name = "Headset" }];
            using var viewModel = new RoutineEditorViewModel(output ? devices : [], output ? [] : devices)
            {
                SelectedOutputIndex = output ? 1 : 0,
                SelectedInputIndex = output ? 0 : 1,
                SelectedTriggerMode = "AudioPilot startup",
            };
            var combo = new ComboBox { ItemsSource = output ? viewModel.OutputDevices : viewModel.InputDevices };
            combo.SetBinding(Selector.SelectedIndexProperty, new Binding(output ? nameof(viewModel.SelectedOutputIndex) : nameof(viewModel.SelectedInputIndex))
            {
                Source = viewModel,
                Mode = BindingMode.TwoWay,
            });

            devices.Add(new() { Id = "device-2", Name = "Other device" });
            Assert.Equal("device-1", Assert.IsType<CycleDevice>(combo.SelectedItem).Id);
            devices.Clear();
            Assert.True(output ? viewModel.IsSelectedOutputUnavailable : viewModel.IsSelectedInputUnavailable);
            Assert.Equal("device-1", Assert.IsType<CycleDevice>(combo.SelectedItem).Id);
            Assert.Null(viewModel.Validate());

            devices.Add(new() { Id = "DEVICE-1", Name = "Reconnected headset" });
            Assert.False(output ? viewModel.IsSelectedOutputUnavailable : viewModel.IsSelectedInputUnavailable);
            Assert.Equal("Reconnected headset", Assert.IsType<CycleDevice>(combo.SelectedItem).Name);
            AudioRoutine saved = viewModel.BuildRoutine();
            Assert.Equal("DEVICE-1", output ? saved.OutputDeviceId : saved.InputDeviceId);

            combo.SelectedIndex = 0;
            devices.Clear();
            Assert.Equal(0, combo.SelectedIndex);
            Assert.False(viewModel.HasAudioTargetSelected);
            saved = viewModel.BuildRoutine();
            Assert.Empty(output ? saved.OutputDeviceId : saved.InputDeviceId);
            BindingOperations.ClearAllBindings(combo);
        });
    }

    [Fact]
    public void ExistingRoutine_PreservesUnavailableTargetsWithoutChangingOriginalDraft()
    {
        var original = new AudioRoutine
        {
            Name = "Desk",
            OutputDeviceId = "out-offline",
            OutputDeviceName = "Desk speakers",
            InputDeviceId = "in-offline",
            InputDeviceName = "Desk microphone",
            TriggerKind = RoutineTriggerKind.AudioPilotStartup,
        };
        using var viewModel = new RoutineEditorViewModel([], [], original);
        Assert.True(viewModel.IsSelectedOutputUnavailable);
        Assert.True(viewModel.IsSelectedInputUnavailable);
        Assert.Null(viewModel.Validate());
        viewModel.Name = "Updated desk";
        AudioRoutine saved = viewModel.BuildRoutine();
        Assert.Equal(original.OutputDeviceId, saved.OutputDeviceId);
        Assert.Equal(original.OutputDeviceName, saved.OutputDeviceName);
        Assert.Equal(original.InputDeviceId, saved.InputDeviceId);
        Assert.Equal(original.InputDeviceName, saved.InputDeviceName);
        Assert.Equal("Desk", original.Name);
    }

    [Fact]
    public void RoutineName_PreservesTypedSpacesUntilSubmission()
    {
        using var viewModel = new RoutineEditorViewModel([], []);
        viewModel.Name = "Evening ";
        Assert.Equal("Evening ", viewModel.Name);
        viewModel.Name += "music ";
        Assert.Equal("Evening music ", viewModel.Name);
        Assert.Equal("Evening music", viewModel.BuildRoutine().Name);
        viewModel.Name = "   ";
        Assert.Equal("Routine name is required.", viewModel.Validate());
    }

    [Theory]
    [InlineData(RoutineTriggerKind.Scheduled, "Eastern Standard Time")]
    [InlineData(RoutineTriggerKind.Hotkey, "UTC")]
    public void EditingSchedule_PreservesExistingZoneAndUsesConfiguredZoneForNewSchedule(RoutineTriggerKind originalTrigger, string expectedZone)
    {
        var original = new AudioRoutine
        {
            Name = "Morning",
            TriggerKind = originalTrigger,
            ScheduleTime = new TimeOnly(8, 30),
            ScheduleTimeZoneId = "Eastern Standard Time",
            OutputVolumePercent = 40,
        };
        using var viewModel = new RoutineEditorViewModel([], [], original, scheduleTimeZoneId: "UTC")
        {
            Name = "Renamed morning",
            SelectedTriggerMode = "Scheduled",
        };
        AudioRoutine saved = viewModel.BuildRoutine();
        Assert.Equal(expectedZone, saved.ScheduleTimeZoneId);
        Assert.Equal(original.ScheduleTime, saved.ScheduleTime);
        Assert.Contains(expectedZone, viewModel.ScheduleTimeZoneDetails, StringComparison.Ordinal);
        Assert.Equal(originalTrigger == RoutineTriggerKind.Hotkey ? TimeZoneInfo.Local.Id : "Eastern Standard Time", original.ScheduleTimeZoneId);
    }

    [Theory]
    [InlineData("(", false)]
    [InlineData("(?<=Player).*", true)]
    [InlineData("(?:(?:Sample Window Title){0,1000000000})*X", true)]
    public void Validate_ChecksRegexSyntaxWithoutRequiringAMatch(string pattern, bool valid)
    {
        using var viewModel = new RoutineEditorViewModel([], [])
        {
            OutputVolumePercentText = "40",
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Player.exe",
            SelectedApplicationTriggerMode = "When application window is focused",
            SelectedApplicationTriggerTitleMatchMode = "Regex (e.g., '.*Chrome.*')",
            ApplicationTriggerTitlePattern = pattern,
        };
        Assert.Equal(valid ? null : "Title pattern regex is invalid.", viewModel.Validate());
    }

    [Fact]
    public void ScheduledReminder_LoadsExistingPreferenceAndOnlySavesForScheduledTrigger()
    {
        using var viewModel = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Scheduled,
            NotifyBeforeScheduledRun = true,
        });
        Assert.True(viewModel.NotifyBeforeScheduledRun);
        Assert.True(viewModel.BuildRoutine().NotifyBeforeScheduledRun);
        viewModel.SelectedTriggerMode = "Manual";
        Assert.False(viewModel.BuildRoutine().NotifyBeforeScheduledRun);
    }

    [Fact]
    public void PrimaryActionLabel_IsAdd_ForNewRoutine()
    {
        var viewModel = new RoutineEditorViewModel([], [], existingRoutine: null, suggestedName: "Routine 3", scheduleTimeZoneId: null);

        Assert.False(viewModel.IsEditingExistingRoutine);
        Assert.Equal("Add routine", viewModel.PrimaryActionLabel);
    }

    [Fact]
    public void PrimaryActionLabel_IsUpdate_ForExistingRoutine()
    {
        var viewModel = new RoutineEditorViewModel(
            [],
            [],
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Routine 1",
                Enabled = true,
                DisplayOrder = 1,
            },
            scheduleTimeZoneId: null);

        Assert.True(viewModel.IsEditingExistingRoutine);
        Assert.Equal("Update routine", viewModel.PrimaryActionLabel);
    }

    [Fact]
    public void Constructor_UsesSuggestedName_ForNewRoutine()
    {
        var viewModel = new RoutineEditorViewModel([], [], existingRoutine: null, suggestedName: "Routine 3", scheduleTimeZoneId: null);

        Assert.Equal("Routine 3", viewModel.Name);
        Assert.Equal(0, viewModel.SelectedOutputIndex);
        Assert.Equal(0, viewModel.SelectedInputIndex);
    }

    [Fact]
    public void Constructor_FallsBackToRoutineOne_WhenSuggestionMissing()
    {
        var viewModel = new RoutineEditorViewModel([], [], existingRoutine: null, suggestedName: null, scheduleTimeZoneId: null);

        Assert.Equal("Routine 1", viewModel.Name);
    }

    [Fact]
    public void Name_TruncatesToSharedLimit()
    {
        var viewModel = new RoutineEditorViewModel([], [], existingRoutine: null, suggestedName: null, scheduleTimeZoneId: null)
        {
            Name = new string('N', AudioRoutine.MaxNameLength + 1)
        };

        Assert.Equal(new string('N', AudioRoutine.MaxNameLength), viewModel.Name);

        string prefix = new('N', AudioRoutine.MaxNameLength - 1);
        viewModel.Name = prefix + "🎧";
        Assert.Equal(prefix, viewModel.Name);
        viewModel.Name = prefix + "e\u0301";
        Assert.Equal(prefix, viewModel.Name);
        viewModel.Name = prefix[..^1] + "🎧";
        Assert.Equal(prefix[..^1] + "🎧", viewModel.Name);
    }

    [Fact]
    public void RoutineNameCharactersRemainingText_UpdatesAsNameChanges()
    {
        using var viewModel = new RoutineEditorViewModel([], [], existingRoutine: null, suggestedName: null, scheduleTimeZoneId: null, preloadNetworks: false)
        {
            Name = "Routine"
        };

        Assert.Equal("57 characters remaining", LocalizationService.English.Format(viewModel.RoutineNameCharactersRemainingText));

        viewModel.Name = "AB";

        Assert.Equal("62 characters remaining", LocalizationService.English.Format(viewModel.RoutineNameCharactersRemainingText));
    }

    [Fact]
    public void BuildRoutine_ForNewRoutine_DefaultsEnabled_AndUsesSelectedTargets()
    {
        var outputDevices = new ObservableCollection<CycleDevice>
        {
            new() { Id = "out-1", Name = "Speakers" }
        };
        var inputDevices = new ObservableCollection<CycleDevice>
        {
            new() { Id = "in-1", Name = "Mic" }
        };

        var viewModel = new RoutineEditorViewModel(outputDevices, inputDevices, suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedInputIndex = 1,
        };
        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal("Routine 2", routine.Name);
        Assert.True(routine.Enabled);
        Assert.Equal("out-1", routine.OutputDeviceId);
        Assert.Equal("Speakers", routine.OutputDeviceName);
        Assert.Equal("in-1", routine.InputDeviceId);
        Assert.Equal("Mic", routine.InputDeviceName);
        Assert.Equal("Ctrl+Alt+R", routine.Hotkey);
    }

    [Fact]
    public void BuildRoutine_PersistsAppStartTriggerAndTrayMenu()
    {
        var viewModel = new RoutineEditorViewModel([new CycleDevice { Id = "out-1", Name = "Speakers" }], [], suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedInputIndex = 0,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            ShowInTrayMenu = true,
            RestorePreviousAudioOnDeactivate = true,
        };

        viewModel.EditorHotkey.LoadFromString(string.Empty);

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.Application, routine.TriggerKind);
        Assert.True(routine.UsesApplicationTrigger);
        Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", routine.TriggerAppPath);
        Assert.True(routine.RouteToApplication);
        Assert.True(routine.ShowInTrayMenu);
        Assert.True(routine.RestorePreviousAudioOnDeactivate);
        Assert.Equal(string.Empty, routine.Hotkey);
    }

    [Fact]
    public void BuildRoutine_PersistsProcessFocusModeAndTitleMetadata()
    {
        RoutineEditorViewModel viewModel = new([new() { Id = "out-1", Name = "Speakers" }], [], suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            ApplicationTriggerTitlePattern = "playlist",
            SelectedApplicationTriggerMode = "When application window is focused",
            SelectedApplicationTriggerTitleMatchMode = "Regex (e.g., '.*Chrome.*')",
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.Application, routine.TriggerKind);
        Assert.Equal(ApplicationTriggerMode.ProcessFocus, routine.ApplicationTriggerMode);
        Assert.Equal("playlist", routine.ApplicationTriggerTitlePattern);
        Assert.Equal(ApplicationTriggerTitleMatchMode.Regex, routine.ApplicationTriggerTitleMatchMode);
    }

    [Fact]
    public void BuildRoutine_PersistsVolumeTargets_WhenConfigured()
    {
        var viewModel = new RoutineEditorViewModel([new CycleDevice { Id = "out-1", Name = "Speakers" }], [], suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            OutputVolumePercentText = "60",
            InputVolumePercentText = "15",
        };

        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(60, routine.OutputVolumePercent);
        Assert.Equal(15, routine.InputVolumePercent);
    }

    [Fact]
    public void BuildRoutine_ConvertsScheduleTimeToConfiguredTimeZone()
    {
        using var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2",
            scheduleTimeZoneId: "Pacific Standard Time",
            loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Network",
            TriggerNetworkName = "Home WiFi",
            ScheduleTime = new TimeOnly(12, 0),
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal("Pacific Standard Time", routine.ScheduleTimeZoneId);
    }

    [Fact]
    public void Constructor_ConvertsScheduleTimeFromConfiguredTimeZoneToLocal()
    {
        var existingRoutine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Routine 1",
            Enabled = true,
            DisplayOrder = 1,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(12, 0),
            ScheduleTimeZoneId = "Pacific Standard Time",
        };

        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            existingRoutine,
            scheduleTimeZoneId: "Pacific Standard Time");

        var builtRoutine = viewModel.BuildRoutine();
        Assert.Equal("Pacific Standard Time", builtRoutine.ScheduleTimeZoneId);
    }

    [Fact]
    public void BuildRoutine_PresistsScheduleTimeZoneId()
    {
        using var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2",
            scheduleTimeZoneId: "Pacific Standard Time",
            loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Network",
            TriggerNetworkName = "Home WiFi",
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal("Pacific Standard Time", routine.ScheduleTimeZoneId);
    }

    [Fact]
    public void Constructor_UsesLocalTimeZoneId_WhenScheduleTimeZoneIdIsNull()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2",
            scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(TimeZoneInfo.Local.Id, routine.ScheduleTimeZoneId);
    }

    [Fact]
    public void ScheduleTimeZoneDisplayName_ReportsInvalidScheduleTimeZoneId()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2",
            scheduleTimeZoneId: "Invalid/Timezone");

        Assert.Equal("Invalid time zone", viewModel.ScheduleTimeZoneDisplayName);
        Assert.Contains("Invalid/Timezone", viewModel.ScheduleTimeZoneDetails, StringComparison.Ordinal);
    }

    [Fact]
    public void EditableTimeZones_SeedNewTriggersAndConditionsFromDefaultAndPersistOverrides()
    {
        var existing = new AudioRoutine
        {
            Name = "Morning",
            OutputDeviceId = "out-1",
            TriggerKind = RoutineTriggerKind.Scheduled,
            ScheduleTime = new TimeOnly(8, 0),
            ScheduleTimeZoneId = "Pacific Standard Time",
        };
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            existingRoutine: existing,
            scheduleTimeZoneId: "UTC");

        // Existing routine keeps its saved zone, while a new condition or new trigger seeds from current default ("UTC").
        Assert.Equal("Pacific Standard Time", viewModel.BuildRoutine().ScheduleTimeZoneId);
        Assert.Equal("UTC", viewModel.ConditionTimeZoneId);
        viewModel.RequireTimeWindow = true;
        viewModel.ConditionTimeZoneId = "Eastern Standard Time";

        viewModel.AddAutomaticTrigger();
        Assert.Equal("UTC", viewModel.ActiveTriggerDraft!.ScheduleTimeZoneId);
        viewModel.ActiveTriggerDraft.SelectedTriggerMode = "Scheduled";
        viewModel.ActiveTriggerDraft.ScheduleTime = new TimeOnly(9, 30);
        viewModel.ActiveTriggerDraft.ScheduleTimeZoneId = "Tokyo Standard Time";
        Assert.True(viewModel.ConfirmTriggerEdit());

        AudioRoutine saved = viewModel.BuildRoutine();
        Assert.Equal("Eastern Standard Time", saved.Conditions.TimeWindow!.TimeZoneId);
        Assert.Equal(2, saved.Triggers.Count);
        Assert.Equal("Pacific Standard Time", saved.Triggers[0].TimeZoneId);
        Assert.Equal("Tokyo Standard Time", saved.Triggers[1].TimeZoneId);
    }

    [Fact]
    public void LaunchOptionRequiresAStatefulTriggerAndAtLeastOneDevice()
    {
        using var editor = new RoutineEditorViewModel([], [new() { Id = "mic", Name = "Microphone" }], preloadNetworks: false);
        editor.NewAppAudioRuleInputIndex = 1;
        Assert.False(editor.CanRouteOnLaunch);
        editor.ApplyReviewedPreset(new() { Name = "Game", TriggerKind = RoutineTriggerKind.SteamBigPicture });
        Assert.False(editor.CanRouteOnLaunch);
        editor.NewAppAudioRulePath = @"C:\Apps\Chat.exe";
        editor.NewAppAudioRuleInputIndex = 1;
        Assert.True(editor.CanRouteOnLaunch);
        Assert.False(editor.NewAppAudioRuleRouteOnLaunch);
        editor.NewAppAudioRuleRouteOnLaunch = true;
        Assert.True(editor.AddAppAudioRule());
        Assert.True(Assert.Single(editor.BuildRoutine().AppAudioRules!).RouteOnLaunch);
        Assert.False(editor.NewAppAudioRuleRouteOnLaunch);
        editor.EditAppAudioRule(Assert.Single(editor.AppAudioRules));
        Assert.True(editor.NewAppAudioRuleRouteOnLaunch);
        editor.NewAppAudioRuleInputIndex = 0;
        editor.NewAppAudioRuleInputIndex = 1;
        Assert.False(editor.NewAppAudioRuleRouteOnLaunch);
        editor.CancelAppAudioRuleEdit();
        Assert.True(Assert.Single(editor.BuildRoutine().AppAudioRules!).RouteOnLaunch);
        editor.RemoveSelectedTrigger();
        Assert.False(Assert.Single(editor.BuildRoutine().AppAudioRules!).RouteOnLaunch);
    }

    [Fact]
    public void PerAppDeviceSelectionsSurviveRefreshEditingAndRoundTripWithDefaults()
    {
        ObservableCollection<CycleDevice> outputs =
        [
            new() { Id = "speakers", Name = "Speakers" },
            new() { Id = "headset", Name = "Headset", StableId = "stable" },
        ];
        var editor = new RoutineEditorViewModel(outputs, [new() { Id = "mic", Name = "Microphone" }])
        {
            SelectedOutputIndex = 1,
            NewAppAudioRulePath = @"C:\Apps\Chat.exe",
            NewAppAudioRuleOutputIndex = 2,
            NewAppAudioRuleInputIndex = 1,
        };
        outputs[1] = new() { Id = "replacement", Name = "Headset", StableId = "stable" };
        Assert.True(editor.AddAppAudioRule());
        Assert.False(editor.HasPendingAppAudioRuleDraft);
        var saved = editor.BuildRoutine();
        Assert.False(saved.RouteToApplication);
        Assert.Equal("speakers", saved.OutputDeviceId);
        var rule = Assert.Single(saved.AppAudioRules!);
        Assert.Equal("replacement", rule.Output?.Id);
        Assert.Equal("mic", rule.Input?.Id);
        Assert.False(rule.Input?.Playback);
        var reopened = new RoutineEditorViewModel(outputs, [], existingRoutine: saved);
        reopened.EditAppAudioRule(Assert.Single(reopened.AppAudioRules));
        Assert.True(reopened.NewAppAudioRuleInputIndex > 0);
        Assert.True(reopened.AddAppAudioRule());
        Assert.True(rule.ValueEquals(Assert.Single(reopened.BuildRoutine().AppAudioRules!)));
    }

    [Fact]
    public void EditAppAudioRuleCommand_LoadsExistingRuleIntoDraftFields()
    {
        var existing = new AudioRoutine
        {
            Name = "Focus",
            OutputVolumePercent = 40,
            AppAudioRules =
            [
                new RoutineAppAudioRule
                {
                    AppPath = @"C:\Apps\Music.exe",
                    VolumePercent = 25,
                    MuteAction = RoutineMuteAction.Mute,
                },
            ],
        };
        var viewModel = new RoutineEditorViewModel([], [], existingRoutine: existing);
        RoutineAppAudioRuleItem item = Assert.Single(viewModel.AppAudioRules);

        viewModel.EditAppAudioRuleCommand.Execute(item);

        Assert.Empty(viewModel.AppAudioRules);
        Assert.True(viewModel.IsEditingAppAudioRule);
        Assert.False(viewModel.EditAppAudioRuleCommand.CanExecute(item));
        Assert.Equal(@"C:\Apps\Music.exe", viewModel.NewAppAudioRulePath);
        Assert.Equal("25", viewModel.NewAppAudioRuleVolumeText);
        Assert.Equal(RoutineMuteAction.Mute, viewModel.NewAppAudioRuleMuteAction);

        viewModel.CancelAppAudioRuleEditCommand.Execute(null);
        Assert.False(viewModel.IsEditingAppAudioRule);
        RoutineAppAudioRuleItem restored = Assert.Single(viewModel.AppAudioRules);
        Assert.Equal(@"C:\Apps\Music.exe", restored.Rule.AppPath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BlankingAnEditedRuleCannotLoseItAndRemovingEarlierRulesPreservesItsPosition(bool cancel)
    {
        using var editor = new RoutineEditorViewModel([], [], new AudioRoutine
        {
            Name = "Music",
            AppAudioRules =
            [
                new() { AppPath = @"C:\Apps\A.exe", VolumePercent = 20 },
                new() { AppPath = @"C:\Apps\B.exe", VolumePercent = 25 },
                new() { AppPath = @"C:\Apps\C.exe", VolumePercent = 30 },
            ],
        });
        editor.EditAppAudioRule(editor.AppAudioRules[1]);
        editor.NewAppAudioRulePath = "";
        editor.NewAppAudioRuleVolumeText = "";
        Assert.True(editor.HasPendingAppAudioRuleDraft);
        Assert.False(editor.EditAppAudioRuleCommand.CanExecute(editor.AppAudioRules[0]));
        Assert.Equal("Routine_AppAudioRulePendingEdit", editor.ValidateMessage()?.Key);
        editor.RemoveAppAudioRule(editor.AppAudioRules[0]);
        if (cancel) editor.CancelAppAudioRuleEdit();
        else
        {
            editor.NewAppAudioRulePath = @"C:\Apps\B.exe";
            editor.NewAppAudioRuleVolumeText = "65";
            Assert.True(editor.AddAppAudioRule());
        }
        Assert.Null(editor.ValidateMessage());
        var rules = editor.BuildRoutine().AppAudioRules!;
        Assert.Equal(2, rules.Count);
        Assert.Equal(@"C:\Apps\B.exe", rules[0].AppPath);
        Assert.Equal(cancel ? 25 : 65, rules[0].VolumePercent);
        Assert.Equal(@"C:\Apps\C.exe", rules[1].AppPath);
    }

    [Fact]
    public void ScheduleEditor_UsesWindowsTwentyFourHourClockPreference()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";
        var viewModel = new RoutineEditorViewModel([], [], displayCulture: culture)
        {
            ScheduleTime = new TimeOnly(23, 5),
        };

        Assert.True(viewModel.Is24HourFormat);
        Assert.Equal(24, viewModel.HourOptions.Count);
        Assert.Equal("00", viewModel.HourOptions[0]);
        Assert.Equal("23", viewModel.HourOptions[23]);
        Assert.Equal(23, viewModel.ScheduleHourIndex);
    }

    [Fact]
    public void ScheduleEditor_AutomaticModeUsesLiveWindowsLocalePattern()
    {
        DateTimeFormatInfo dateTimeFormat = CultureInfo.CurrentCulture.DateTimeFormat;
        bool expected = RoutineEditorViewModel.GetHourFormat(
            WindowsTimeFormatPreference.GetCurrentTaskbarTimePattern(
                dateTimeFormat.ShortTimePattern,
                dateTimeFormat.LongTimePattern)).Is24Hour;

        var viewModel = new RoutineEditorViewModel([], []);

        Assert.Equal(expected, viewModel.Is24HourFormat);
    }

    [Fact]
    public void ScheduleEditor_UsesWindowsTwelveHourDesignators()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.DateTimeFormat.ShortTimePattern = "h:mm tt";
        culture.DateTimeFormat.AMDesignator = "a.m.";
        culture.DateTimeFormat.PMDesignator = "p.m.";
        var viewModel = new RoutineEditorViewModel([], [], displayCulture: culture)
        {
            ScheduleTime = new TimeOnly(13, 5),
        };

        Assert.False(viewModel.Is24HourFormat);
        Assert.Equal(["12", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11"], viewModel.HourOptions);
        Assert.Equal(["a.m.", "p.m."], viewModel.AmPmOptions);
        Assert.Equal(1, viewModel.ScheduleHourIndex);
        Assert.Equal(1, viewModel.ScheduleAmPmIndex);

        culture.DateTimeFormat.PMDesignator = culture.DateTimeFormat.AMDesignator;
        viewModel.RefreshTimeFormat(culture, "h:mm tt");
        Assert.Equal(["AM", "PM"], viewModel.AmPmOptions);
        Assert.Equal(new TimeOnly(13, 5), viewModel.ScheduleTime);
    }

    [Theory]
    [InlineData("HH:mm", true)]
    [InlineData("H:mm", true)]
    [InlineData("h:mm tt", false)]
    [InlineData("h 'H' mm", false)]
    [InlineData("h \\H mm", false)]
    public void GetHourFormat_IgnoresEscapedAndLiteralHourMarkers(string pattern, bool expected)
    {
        Assert.Equal(expected, RoutineEditorViewModel.GetHourFormat(pattern).Is24Hour);
    }

    [Theory]
    [InlineData("HH:mm", true)]
    [InlineData("H:mm", false)]
    [InlineData("hh:mm tt", true)]
    [InlineData("h:mm tt", false)]
    [InlineData("h 'HH' mm", false)]
    [InlineData("h \\HH mm", false)]
    public void GetHourFormat_RespectsHourTokenWidthAndLiterals(string pattern, bool expected)
    {
        Assert.Equal(expected, RoutineEditorViewModel.GetHourFormat(pattern).PadsHour);
    }

    [Fact]
    public void ScheduleEndPickerHandlesMidnightNoonAndClockChanges()
    {
        CultureInfo culture = CultureInfo.GetCultureInfo("en-US");
        using var editor = new RoutineEditorViewModel([], [], displayCulture: culture, preloadNetworks: false);
        editor.AddAutomaticTrigger();
        var draft = editor.ActiveTriggerDraft!;
        draft.SelectedTriggerMode = "Scheduled";
        draft.IsScheduleRange = true;
        draft.ScheduleTime = new(9, 0);
        editor.RefreshTimeFormat(culture, "hh:mm tt");

        draft.EndHourIndex = 0;
        draft.EndAmPmIndex = 0;
        draft.EndMinuteIndex = 5;
        Assert.Equal(new TimeOnly(0, 5), draft.ScheduleEnd);
        Assert.True(draft.EndsNextDay);
        draft.EndAmPmIndex = 1;
        Assert.Equal(new TimeOnly(12, 5), draft.ScheduleEnd);
        Assert.False(draft.EndsNextDay);
        editor.RefreshTimeFormat(culture, "HH:mm");
        Assert.Equal(12, draft.EndHourIndex);
        draft.EndHourIndex = 23;
        draft.IsScheduleRange = false;
        Assert.Null(draft.Capture().EndTime);
        draft.IsScheduleRange = true;
        Assert.Equal(new TimeOnly(23, 5), draft.Capture().EndTime);
    }

    [Fact]
    public void RefreshTimeFormat_PreservesScheduledTimeAndUpdatesVisibleClockConvention()
    {
        CultureInfo culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        var viewModel = new RoutineEditorViewModel([], [], displayCulture: culture)
        {
            ScheduleTime = new TimeOnly(13, 5),
        };
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        viewModel.RefreshTimeFormat(culture, "HH:mm");

        Assert.True(viewModel.Is24HourFormat);
        Assert.Equal("00", viewModel.HourOptions[0]);
        Assert.Equal("01", viewModel.HourOptions[1]);
        Assert.Equal(13, viewModel.ScheduleHourIndex);
        Assert.Equal(new TimeOnly(13, 5), viewModel.ScheduleTime);
        Assert.Contains(nameof(RoutineEditorViewModel.Is24HourFormat), changedProperties);
        Assert.Contains(nameof(RoutineEditorViewModel.HourOptions), changedProperties);

        viewModel.RefreshTimeFormat(culture, "hh:mm tt");

        Assert.False(viewModel.Is24HourFormat);
        Assert.Equal(["12", "01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "11"], viewModel.HourOptions);
        Assert.Equal(1, viewModel.ScheduleHourIndex);
        Assert.Equal(1, viewModel.ScheduleAmPmIndex);
        Assert.Equal(new TimeOnly(13, 5), viewModel.ScheduleTime);
    }

    [Fact]
    public void Validate_AllowsVolumeOnlyRoutineTargets()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            OutputVolumePercentText = "35",
        };

        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        string? validation = viewModel.Validate();

        Assert.Null(validation);
        AudioRoutine routine = viewModel.BuildRoutine();
        Assert.Equal(35, routine.OutputVolumePercent);
        Assert.True(routine.HasExecutionTarget);
    }

    [Fact]
    public void Validate_RequiresDeviceOrVolumeTarget()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null);

        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        string? validation = viewModel.Validate();

        Assert.Equal("Choose an output device, input device, volume target, mute action, or input monitoring action.", validation);
    }

    [Fact]
    public void Validate_RejectsInvalidVolumeTarget()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            OutputVolumePercentText = "150",
        };

        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        string? validation = viewModel.Validate();

        Assert.Equal("Enter volume levels from 0 to 100 with at most one decimal place.", validation);
    }

    [Fact]
    public void Constructor_ExpandsVolumeTargets_WhenExistingRoutineHasConfiguredLevels()
    {
        var viewModel = new RoutineEditorViewModel(
            [],
            [],
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Routine 1",
                Enabled = true,
                DisplayOrder = 1,
                OutputVolumePercent = 45,
            },
            scheduleTimeZoneId: null);

        Assert.True(viewModel.IsVolumeTargetsExpanded);
        Assert.Equal("45", viewModel.OutputVolumePercentText);
    }

    [Fact]
    public void RouteToApplication_RemainsSelectable_WhenOutputTargetIsRemoved()
    {
        var viewModel = new RoutineEditorViewModel([new CycleDevice { Id = "out-1", Name = "Speakers" }], [], suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
        };

        viewModel.SelectedOutputIndex = 0;

        Assert.True(viewModel.RouteToApplication);
        Assert.False(viewModel.HasAudioTargetSelected);
    }

    [Fact]
    public void RouteToApplication_CanBeCheckedBeforeTarget_WhenAppStartupSelected()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true
        };

        Assert.True(viewModel.RouteToApplication);
        Assert.False(viewModel.HasAudioTargetSelected);
        Assert.Equal("Application audio routing requires a target .exe path or packaged app AUMID and at least one output device, input device, app volume, or app mute action.", viewModel.Validate());
    }

    [Fact]
    public void RouteToApplication_AllowsInputTarget()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [new CycleDevice { Id = "in-1", Name = "Microphone" }],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedInputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true
        };

        Assert.Equal(1, viewModel.SelectedInputIndex);
        Assert.True(viewModel.HasAudioTargetSelected);
    }

    [Fact]
    public void RouteToApplication_SupportsInputOnlyTarget_WhenAppStartupSelected()
    {
        var viewModel = new RoutineEditorViewModel(
            [],
            [new CycleDevice { Id = "in-1", Name = "Microphone" }],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 0,
            SelectedInputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true
        };

        Assert.True(viewModel.RouteToApplication);
    }

    [Fact]
    public void Validate_AllowsManualOnlyRoutineWithoutShortcutOrTrayEntry()
    {
        using var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void Validate_AllowsTrayOnlyRoutineWithoutHotkey()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            ShowInTrayMenu = true,
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
        AudioRoutine routine = viewModel.BuildRoutine();
        Assert.True(routine.ShowInTrayMenu);
        Assert.Empty(routine.Hotkey);
    }

    [Theory]
    [InlineData("Manual")]
    [InlineData("AudioPilot startup")]
    public void Validate_RejectsDuplicateRoutineHotkey(string triggerMode)
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4",
            reservedHotkeyKeys: ["Ctrl+Alt+R"],
            scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = triggerMode,
        };

        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");

        string? validation = viewModel.Validate();

        Assert.Equal("Routine shortcut must be unique and cannot conflict with another app shortcut.", validation);
    }

    [Fact]
    public void Validate_AllowsExistingRoutineToKeepItsCurrentHotkey()
    {
        var existingRoutine = new AudioRoutine
        {
            Id = "routine-1",
            Name = "Routine 1",
            Enabled = true,
            DisplayOrder = 1,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            Hotkey = "Ctrl+Alt+R",
        };

        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            existingRoutine,
            reservedHotkeyKeys: ["Ctrl+Alt+P"],
            scheduleTimeZoneId: null);

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void Validate_RequiresFullExePathWhenAppStartTriggerEnabled()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = "spotify",
        };

        string? validation = viewModel.Validate();

        Assert.Equal("Application trigger requires a full .exe path or packaged app AUMID.", validation);
    }

    [Fact]
    public void Validate_AllowsPackagedAppAumid_WhenAppStartTriggerEnabled()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void ResolvedTriggerAppTargetDisplayName_UsesExecutableFileName_ForDesktopApp()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
        };

        Assert.True(viewModel.HasResolvedTriggerAppTarget);
        Assert.Equal("Spotify", viewModel.ResolvedTriggerAppTargetDisplayName);
    }

    [Fact]
    public void ResolvedTriggerAppTargetDisplayName_UsesResolvedPackagedAppDisplayName_WhenAvailable()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedTriggerMode = "Application",
            TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
        };

        viewModel.SetResolvedPackagedAppDisplayName("Spotify");

        Assert.True(viewModel.HasResolvedTriggerAppTarget);
        Assert.Equal("Spotify", viewModel.ResolvedTriggerAppTargetDisplayName);
    }

    [Fact]
    public void ResolvedTriggerAppTargetDisplayName_IsHidden_WhenNotAppStartupTrigger()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedTriggerMode = "Manual",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
        };

        Assert.False(viewModel.HasResolvedTriggerAppTarget);
        Assert.Equal(string.Empty, viewModel.ResolvedTriggerAppTargetDisplayName);
    }

    [Fact]
    public void Validate_AllowsPerAppRouting_ForPackagedAppTarget()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            RouteToApplication = true,
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void Validate_AllowsAppStartupTriggerWithoutHotkey()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void BuildRoutine_PreservesPackagedAppAumidTrigger()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Application",
            TriggerAppPath = "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
            ShowInTrayMenu = true,
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", routine.TriggerAppPath);
        Assert.Equal(RoutineTriggerKind.Application, routine.TriggerKind);
        Assert.True(routine.UsesApplicationTrigger);
    }

    [Fact]
    public void Constructor_PreservesStatefulFlags_ForExistingAppStartRoutine()
    {
        var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Routine 1",
                Enabled = true,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
                RestorePreviousAudioOnDeactivate = true,
            },
            scheduleTimeZoneId: null);

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.True(routine.RestorePreviousAudioOnDeactivate);
    }

    [Fact]
    public void BuildRoutine_SupportsSteamBigPictureTrigger()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Steam Big Picture",
            RestorePreviousAudioOnDeactivate = true,
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.SteamBigPicture, routine.TriggerKind);
        Assert.False(routine.UsesApplicationTrigger);
        Assert.Equal(string.Empty, routine.TriggerAppPath);
        Assert.True(routine.RestorePreviousAudioOnDeactivate);
    }

    [Fact]
    public void BuildRoutine_SupportsDeviceChangeTrigger()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Device change",
            ShowInTrayMenu = true,
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.DeviceChange, routine.TriggerKind);
        Assert.False(routine.UsesApplicationTrigger);
        Assert.Equal(string.Empty, routine.TriggerAppPath);
        Assert.False(routine.RestorePreviousAudioOnDeactivate);
        Assert.Equal(RoutineTriggerKind.DeviceChange, Assert.Single(routine.Triggers).Kind);
    }

    [Fact]
    public void BuildRoutine_SupportsAudioPilotStartupTrigger()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 2", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "AudioPilot startup",
            TriggerAppPath = @"C:\Apps\Spotify\Spotify.exe",
            RouteToApplication = true,
            RestorePreviousAudioOnDeactivate = true,
            ShowInTrayMenu = true,
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.AudioPilotStartup, routine.TriggerKind);
        Assert.False(routine.UsesApplicationTrigger);
        Assert.Equal(string.Empty, routine.TriggerAppPath);
        Assert.True(routine.RouteToApplication);
        Assert.Equal(@"C:\Apps\Spotify\Spotify.exe", routine.TargetAppPath);
        Assert.False(routine.RestorePreviousAudioOnDeactivate);
        Assert.True(routine.ShowInTrayMenu);
    }

    [Fact]
    public void BuildRoutine_SupportsWifiTrigger()
    {
        using var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 3", loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Network",
            TriggerNetworkName = "Home WiFi",
        };

        AudioRoutine routine = viewModel.BuildRoutine();

        Assert.Equal(RoutineTriggerKind.Network, routine.TriggerKind);
        Assert.Equal("Home WiFi", routine.TriggerNetworkName);
        Assert.Equal(string.Empty, routine.TriggerAppPath);
        Assert.False(routine.RestorePreviousAudioOnDeactivate);
    }

    [Fact]
    public void Validate_AllowsAudioPilotStartupTriggerWithoutAppPath()
    {
        var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "AudioPilot startup",
        };

        string? validation = viewModel.Validate();

        Assert.Null(validation);
    }

    [Fact]
    public void Validate_RequiresWifiSsid_ForWifiTrigger()
    {
        using var viewModel = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine 5", loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            SelectedOutputIndex = 1,
            SelectedTriggerMode = "Network",
            TriggerNetworkName = string.Empty,
        };

        string? validation = viewModel.Validate();

        Assert.Equal("Network trigger requires a network name when direction is Connect or Both.", validation);
    }

    [Fact]
    public void Constructor_PreservesAudioPilotStartupTrigger_ForExistingRoutine()
    {
        var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "Routine 1",
                Enabled = true,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                TriggerKind = RoutineTriggerKind.AudioPilotStartup,
                ShowInTrayMenu = true,
            },
            scheduleTimeZoneId: null);

        Assert.Equal("AudioPilot startup", viewModel.SelectedTriggerMode);
        Assert.True(viewModel.IsAudioPilotStartupTriggerSelected);
        Assert.False(viewModel.IsStatefulTriggerSelected);
        Assert.True(viewModel.ShowInTrayMenu);
    }

    [Fact]
    public void Constructor_PreservesWifiTrigger_ForExistingRoutine()
    {
        int scans = 0;
        using var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            new AudioRoutine
            {
                Id = "routine-2",
                Name = "Routine WiFi",
                Enabled = true,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                TriggerKind = RoutineTriggerKind.Network,
                TriggerNetworkName = "Office WiFi",
            },
            loadAvailableNetworkNamesAsync: token => { scans++; return DiscoverNoNetworksAsync(token); });

        Assert.Equal(0, scans);
        Assert.Equal("Network", viewModel.SelectedTriggerMode);
        Assert.True(viewModel.IsNetworkTriggerSelected);
        Assert.Equal("Office WiFi", viewModel.TriggerNetworkName);
    }

    [Fact]
    public async Task NetworkDiscoveryRetriesEmptyOrDeniedScansAndReusesSuccessfulChoices()
    {
        int scans = 0;
        using var editor = new RoutineEditorViewModel([], [], loadAvailableNetworkNamesAsync: _ =>
            Task.FromResult(++scans switch
            {
                1 => new NetworkDiscoveryResult([]),
                2 => new NetworkDiscoveryResult(["LAN"], new WifiScanResult([], 5).Warning),
                _ => new NetworkDiscoveryResult(["LAN", "Studio"]),
            }));
        Assert.Equal(0, scans);
        editor.SelectedTriggerMode = "Network";
        Assert.Equal(1, scans);
        Assert.Contains("No networks", editor.NetworkDiscoveryWarning);
        await editor.RefreshNetworksAsync();
        Assert.Equal("LAN", Assert.Single(editor.AvailableNetworkNames));
        Assert.Contains("Location", editor.NetworkDiscoveryWarning);
        await editor.RefreshNetworksAsync();
        await editor.RefreshNetworksAsync();
        Assert.Equal(3, scans);
        Assert.Empty(editor.NetworkDiscoveryWarning);
        Assert.Equal(["LAN", "Studio"], editor.AvailableNetworkNames);
    }

    [Fact]
    public async Task SelectedTriggerMode_Network_ReusesLoadedNetworksWithoutForcingRefresh()
    {
        int discoveryCalls = 0;
        using var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine WiFi",
            loadAvailableNetworkNamesAsync: _ =>
            {
                discoveryCalls++;
                return Task.FromResult(new NetworkDiscoveryResult(["Office WiFi"]));
            });

        await viewModel.RefreshNetworksAsync();
        viewModel.SelectedTriggerMode = "Network";

        Assert.True(viewModel.IsNetworkTriggerSelected);
        Assert.False(viewModel.IsScanningNetworks);
        Assert.Equal(1, discoveryCalls);
        Assert.Equal("Office WiFi", Assert.Single(viewModel.AvailableNetworkNames));
    }

    [Fact]
    public async Task SelectedTriggerMode_Network_ForceRefreshesWhenCurrentNetworkMissingFromCache()
    {
        int loadCalls = 0;
        var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine WiFi",
            scheduleTimeZoneId: null,
            preloadNetworks: false,
            loadAvailableNetworkNamesAsync: _ =>
            {
                loadCalls++;
                return Task.FromResult(new NetworkDiscoveryResult(["Guest WiFi", "Home WiFi"]));
            });

        viewModel.AvailableNetworkNames.Add("Office WiFi");
        SetNetworksLoaded(viewModel, true);
        viewModel.TriggerNetworkName = "Home WiFi";

        viewModel.SelectedTriggerMode = "Network";
        await WaitForConditionAsync(() => !viewModel.IsScanningNetworks);

        Assert.Equal(1, loadCalls);
        Assert.Equal(["Guest WiFi", "Home WiFi"], viewModel.AvailableNetworkNames);
        Assert.Equal("Home WiFi", viewModel.TriggerNetworkName);
    }

    [Fact]
    public async Task RefreshNetworksAsync_PreservesTypedNetworkNameWhileRefreshIsInFlight()
    {
        var refreshCompletion = new TaskCompletionSource<NetworkDiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine WiFi",
            scheduleTimeZoneId: null,
            preloadNetworks: false,
            loadAvailableNetworkNamesAsync: _ => refreshCompletion.Task);

        viewModel.AvailableNetworkNames.Add("Office WiFi");
        SetNetworksLoaded(viewModel, true);
        viewModel.TriggerNetworkName = "Office WiFi";
        Assert.Equal("Office WiFi", viewModel.SelectedAvailableNetworkName);

        Task refreshTask = viewModel.RefreshNetworksAsync(forceRefresh: true);
        await WaitForConditionAsync(() => viewModel.IsScanningNetworks);

        Assert.Equal("Office WiFi", viewModel.TriggerNetworkName);
        Assert.Equal("Office WiFi", viewModel.SelectedAvailableNetworkName);
        Assert.Equal(["Office WiFi"], viewModel.AvailableNetworkNames);

        refreshCompletion.SetResult(new(["Home WiFi", "Office WiFi"]));
        await refreshTask;

        Assert.Equal("Office WiFi", viewModel.TriggerNetworkName);
        Assert.Equal("Office WiFi", viewModel.SelectedAvailableNetworkName);
        Assert.Equal(["Home WiFi", "Office WiFi"], viewModel.AvailableNetworkNames);
    }

    [Fact]
    public async Task RefreshNetworksAsync_CancelsStaleRefreshAndAppliesLatestResult()
    {
        int loadCalls = 0;
        var firstRefreshReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new RoutineEditorViewModel(
            [new() { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Routine WiFi",
            scheduleTimeZoneId: null,
            preloadNetworks: false,
            loadAvailableNetworkNamesAsync: async cancellationToken =>
            {
                loadCalls++;
                if (loadCalls == 1)
                {
                    using CancellationTokenRegistration registration = cancellationToken.Register(
                        static state => ((TaskCompletionSource)state!).TrySetResult(),
                        firstRefreshReleased);
                    await firstRefreshReleased.Task;
                    cancellationToken.ThrowIfCancellationRequested();
                    return new NetworkDiscoveryResult(["Stale WiFi"], "Stale permission warning");
                }

                return new NetworkDiscoveryResult(["Fresh WiFi"]);
            });

        Task firstRefresh = viewModel.RefreshNetworksAsync(forceRefresh: true);
        await WaitForConditionAsync(() => viewModel.IsScanningNetworks);

        await viewModel.RefreshNetworksAsync(forceRefresh: true);
        await WaitForConditionAsync(() => loadCalls >= 2 && !viewModel.IsScanningNetworks);
        await firstRefresh;

        Assert.Equal(2, loadCalls);
        Assert.Equal(["Fresh WiFi"], viewModel.AvailableNetworkNames);
        Assert.Empty(viewModel.NetworkDiscoveryWarning);
    }

    [Fact]
    public async Task QueuedNetworkRetryDoesNotRestartANewerScan()
    {
        int calls = 0;
        var first = new TaskCompletionSource<NetworkDiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = new RoutineEditorViewModel([], [], preloadNetworks: false,
            loadAvailableNetworkNamesAsync: _ => ++calls == 1 ? first.Task : Task.FromResult(new NetworkDiscoveryResult(["Current"])));
        Task? newer = null;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.IsScanningNetworks) && !model.IsScanningNetworks && calls == 1)
                newer = model.RefreshNetworksAsync(true);
        };
        var initial = model.RefreshNetworksAsync(true);
        await model.RefreshNetworksAsync(true);
        first.SetResult(new(["Old"]));
        await initial;
        Assert.NotNull(newer);
        await newer;
        Assert.Equal(2, calls);
        Assert.Equal(["Current"], model.AvailableNetworkNames);
    }

    [Fact]
    public async Task NetworkDirectionChange_JoinsManualRefreshWithoutDiscardingItsResults()
    {
        int calls = 0;
        var completion = new TaskCompletionSource<NetworkDiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = new RoutineEditorViewModel([], [], loadAvailableNetworkNamesAsync: _ =>
            ++calls == 1 ? Task.FromResult(new NetworkDiscoveryResult(["Cached network"])) : completion.Task);
        await model.RefreshNetworksAsync(true);
        model.TriggerNetworkName = "Cached network";
        model.SelectedTriggerMode = "Network";
        Task scan = model.RefreshNetworksAsync(true);
        Assert.True(model.IsScanningNetworks);

        model.NetworkTriggerDirection = NetworkTriggerDirection.Disconnect;
        completion.SetResult(new(["Cached network", "New network"]));
        await scan;

        Assert.False(model.IsScanningNetworks);
        Assert.Equal(2, calls);
        Assert.Equal(["Cached network", "New network"], model.AvailableNetworkNames);
    }

    [Fact]
    public async Task UnconfirmedWifiResultsCanRetryOnDemandWithoutLosingTypedNames()
    {
        int calls = 0;
        using var model = new RoutineEditorViewModel([], [], preloadNetworks: false, loadAvailableNetworkNamesAsync: _ =>
            Task.FromResult(NetworkDiscovery.Merge(new WifiScanResult(["Cached"], ++calls == 1 ? 1460u : null), ["Wired"])));
        model.TriggerNetworkName = "Manual ";
        await model.RefreshNetworksAsync();
        Assert.NotEmpty(model.NetworkDiscoveryWarning);
        Assert.Equal(["Cached", "Wired"], model.AvailableNetworkNames);
        await model.RefreshNetworksAsync();
        await model.RefreshNetworksAsync();
        Assert.Equal(2, calls);
        Assert.Equal("Manual ", model.TriggerNetworkName);
        Assert.Empty(model.NetworkDiscoveryWarning);
    }

    [Fact]
    public async Task NetworkRefreshShowsPermissionWarningAndClearsItAfterRecovery()
    {
        bool denied = true;
        string warning = new WifiScanResult([], 5).Warning!;
        using var model = new RoutineEditorViewModel([], [], loadAvailableNetworkNamesAsync: _ =>
            Task.FromResult(new NetworkDiscoveryResult(["Connected profile"], denied ? warning : null)));
        model.TriggerNetworkName = "Typed network";
        await model.RefreshNetworksAsync(true);
        Assert.Equal(warning, model.NetworkDiscoveryWarning);
        Assert.Equal(["Connected profile"], model.AvailableNetworkNames);
        Assert.Equal("Typed network", model.TriggerNetworkName);
        denied = false;
        await model.RefreshNetworksAsync(true);
        Assert.Empty(model.NetworkDiscoveryWarning);
    }

    [Fact]
    public async Task Dispose_DuringPendingNetworkRefresh_DoesNotStartReplacementScan()
    {
        int loadCalls = 0;
        var firstRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel = new RoutineEditorViewModel(
            [],
            [],
            preloadNetworks: false,
            loadAvailableNetworkNamesAsync: async cancellationToken =>
            {
                Interlocked.Increment(ref loadCalls);
                firstRefreshStarted.TrySetResult();
                using CancellationTokenRegistration registration = cancellationToken.Register(
                    static state => ((TaskCompletionSource)state!).TrySetResult(),
                    cancellationObserved);
                await releaseFirstRefresh.Task;
                cancellationToken.ThrowIfCancellationRequested();
                return new NetworkDiscoveryResult([]);
            });

        Task firstRefresh = viewModel.RefreshNetworksAsync(forceRefresh: true);
        await firstRefreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await viewModel.RefreshNetworksAsync(forceRefresh: true);
        await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        viewModel.Dispose();
        releaseFirstRefresh.TrySetResult();
        await firstRefresh.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(1, Volatile.Read(ref loadCalls));
        Assert.False(viewModel.IsScanningNetworks);

        await viewModel.RefreshNetworksAsync(forceRefresh: true);
        Assert.Equal(1, Volatile.Read(ref loadCalls));
    }

    private static void SetNetworksLoaded(RoutineEditorViewModel viewModel, bool loaded)
    {
        typeof(RoutineEditorViewModel)
            .GetField("_networksLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewModel, loaded);
    }

    private static async Task WaitForConditionAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        await TestExecutionGuards.WaitUntilAsync(
            predicate,
            "Condition was not reached within the allotted time.",
            timeout: TimeSpan.FromMilliseconds(timeoutMs),
            pollInterval: TimeSpan.FromMilliseconds(25));
    }

    [Theory]
    [InlineData("Application")]
    [InlineData("AudioPilot startup")]
    [InlineData("Device change")]
    [InlineData("Steam Big Picture")]
    [InlineData("OBS Studio")]
    [InlineData("Scheduled")]
    [InlineData("Network")]
    public void AutomaticTriggerModes_PreserveManualAccess(string triggerMode)
    {
        using var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine",
            loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync)
        {
            ShowInTrayMenu = true,
            SelectedTriggerMode = triggerMode,
        };
        viewModel.EditorHotkey.LoadFromString("Ctrl+Alt+R");
        AudioRoutine routine = viewModel.BuildRoutine();
        using var reopened = new RoutineEditorViewModel([], [], routine, loadAvailableNetworkNamesAsync: DiscoverNoNetworksAsync);
        AudioRoutine savedAgain = reopened.BuildRoutine();

        Assert.Equal(triggerMode, reopened.SelectedTriggerMode);
        Assert.True(savedAgain.ShowInTrayMenu);
        Assert.Equal("Ctrl+Alt+R", savedAgain.Hotkey);
    }

    [Fact]
    public void TriggerAppPath_PreservesTypedPeriodWhileEditing()
    {
        var viewModel = new RoutineEditorViewModel([], [], suggestedName: "Routine 4", scheduleTimeZoneId: null)
        {
            TriggerAppPath = @"C:\Apps\Spotify\Spotify."
        };

        Assert.Equal(@"C:\Apps\Spotify\Spotify.", viewModel.TriggerAppPath);
    }

    [Fact]
    public void EditorValidation_HandlesRequiredAppKey_EmptyCycleGroup_ReservedAndNonCanonicalHotkeys()
    {
        AudioRoutine ungrouped = new() { Id = "ungrouped", Name = "Other", Hotkey = "Ctrl+Alt+G", HotkeyCycleGroup = string.Empty, Enabled = true, OutputVolumePercent = 50 };
        AudioRoutine existing = new() { Id = "existing", Name = "Gaming", Hotkey = "Ctrl+Alt+H", HotkeyCycleGroup = "Gaming", Enabled = true, OutputVolumePercent = 60 };

        using var editor = new RoutineEditorViewModel([], [], existing, reservedHotkeyKeys: ["Ctrl+Alt+R"], otherRoutines: [ungrouped]);

        // Clearing HotkeyCycleGroup must NOT overwrite EditorHotkey with an ungrouped routine's hotkey.
        editor.HotkeyCycleGroup = string.Empty;
        Assert.Equal("Ctrl+Alt+H", editor.EditorHotkey.ToHotkeyString());

        // Invalid required application path must resolve to a real localized string, not "Text unavailable."
        editor.RequiredApplicationPath = "notepad.exe";
        var appIssue = Assert.Single(editor.ValidationIssues, issue => issue.FieldKey == "RequiredApplication");
        string localizedMessage = AudioPilot.Localization.LocalizationService.English.Format(appIssue.Message);
        Assert.DoesNotContain("Text unavailable", localizedMessage, StringComparison.OrdinalIgnoreCase);
        editor.RequiredApplicationPath = string.Empty;

        // Non-canonical modifier order ("Alt+Ctrl+R") must match canonical reserved "Ctrl+Alt+R".
        editor.EditorHotkey.Reset();
        editor.EditorHotkey.AddModifier(System.Windows.Input.Key.LeftAlt);
        editor.EditorHotkey.AddModifier(System.Windows.Input.Key.LeftCtrl);
        editor.EditorHotkey.SetMain(AudioPilot.Services.Hotkeys.HotkeyMainInput.FromKeyboard(System.Windows.Input.Key.R));
        Assert.NotNull(editor.HotkeyConflictMessage);
        Assert.NotNull(editor.Validate());

        // Reserved Windows shortcut (Win+L) must be rejected by both live validation and Save validation.
        editor.EditorHotkey.SetRejectedHotkey(
            AudioPilot.Services.Hotkeys.HotkeyMainInput.FromKeyboard(System.Windows.Input.Key.L),
            [System.Windows.Input.Key.LWin]);
        Assert.NotNull(editor.HotkeyConflictMessage);
        Assert.NotNull(editor.Validate());
    }

    [Fact]
    public void DuplicateRoutine_ClearsHotkeyWarnings_AndHiddenFieldsDoNotCauseFalseDirtyState()
    {
        AudioRoutine source = new()
        {
            Id = "src",
            Name = "Desk",
            OutputVolumePercent = 40,
            Hotkey = "Ctrl+Alt+G",
            HotkeyWarningKind = HotkeyWarningKind.ExternalConflict,
            HotkeyWarningSummary = "Registered by another app.",
        };

        AudioRoutine duplicate = AppViewModel.CreateRoutineDuplicate(source, [source], () => "Copy");
        Assert.Equal(HotkeyWarningKind.None, duplicate.HotkeyWarningKind);
        Assert.Equal(string.Empty, duplicate.HotkeyWarningSummary);

        using var editor = new RoutineEditorViewModel([], [], source, preloadNetworks: false);
        Assert.False(editor.HasUnsavedChanges);
        editor.RouteToApplication = true;
        editor.SetAppVolumeEnabled = true;
        editor.AppVolumePercentText = "25";
        editor.RouteToApplication = false;
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void EditorPolish_ReportsAllVolumeErrors_DeduplicatesSummaryAndPreview_AndClearsStaleTriggerError()
    {
        using var editor = new RoutineEditorViewModel(
            [new CycleDevice { Id = "out-1", Name = "Speakers" }],
            [],
            suggestedName: "Polish Routine",
            preloadNetworks: false)
        {
            SelectedOutputIndex = 1,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Game.exe",
            OutputVolumePercentText = "999",
            InputVolumePercentText = "-5",
            AppVolumePercentText = "abc",
            RequireDevice = true,
            RequiredApplicationPath = @"C:\Apps\Discord.exe",
            SelectedTriggerMode = "Application",
            TriggerAppPath = @"C:\Apps\Game.exe",
            RestorePreviousAudioOnDeactivate = true,
        };

        Assert.Contains(editor.ValidationIssues, issue => issue.FieldKey == "OutputVolume");
        Assert.Contains(editor.ValidationIssues, issue => issue.FieldKey == "InputVolume");
        Assert.Contains(editor.ValidationIssues, issue => issue.FieldKey == "AppVolume");

        int requiredDeviceOccurrences = editor.EditorSummary.Split("Choose the required audio device", StringSplitOptions.None).Length - 1;
        Assert.Equal(1, requiredDeviceOccurrences);

        Assert.DoesNotContain("Restore on exit", editor.PreviewWhenPresentation(LocalizationService.English), StringComparison.Ordinal);
        Assert.Contains("Restore previous audio", editor.PreviewThenPresentation(LocalizationService.English), StringComparison.OrdinalIgnoreCase);

        editor.CurrentTriggerDraft.SetError(new LocalizedText("Message_ApplicationTriggerRequiresAFullExePath"));
        Assert.NotNull(editor.CurrentTriggerDraft.TriggerEditorError);
        editor.CurrentTriggerDraft.SelectedTriggerMode = "Device change";
        Assert.Null(editor.CurrentTriggerDraft.TriggerEditorError);

        editor.CurrentTriggerDraft.SelectedTriggerMode = "Application";
        editor.CurrentTriggerDraft.SetError(new LocalizedText("Message_ApplicationTriggerRequiresAFullExePath"));
        editor.CurrentTriggerDraft.TriggerAppPath = @"C:\Apps\Music.exe";
        Assert.Null(editor.CurrentTriggerDraft.TriggerEditorError);

        string spanishTooltip = editor.ConditionTimeZoneDetailsPresentation(new LocalizationService("es"));
        Assert.Contains("ID de zona horaria de Windows:", spanishTooltip, StringComparison.Ordinal);

        AudioRoutine warned = new()
        {
            Id = "warned",
            Name = "Warned",
            Hotkey = "Ctrl+Alt+K",
            OutputVolumePercent = 50,
            HotkeyWarningKind = HotkeyWarningKind.ExternalConflict,
            HotkeyWarningSummary = "Already in use.",
        };
        AudioRoutine otherGroupMember = new()
        {
            Id = "other",
            Name = "Work Group Member",
            Hotkey = "Ctrl+Alt+W",
            HotkeyCycleGroup = "Work",
            OutputVolumePercent = 50,
        };
        using var existingEditor = new RoutineEditorViewModel([], [], warned, preloadNetworks: false, otherRoutines: [otherGroupMember]);
        Assert.Equal(HotkeyWarningKind.ExternalConflict, existingEditor.EditorHotkey.WarningKind);
        existingEditor.HotkeyCycleGroup = "Work";
        Assert.Equal("Ctrl+Alt+W", existingEditor.EditorHotkey.ToHotkeyString());
        existingEditor.HotkeyCycleGroup = "Work Calls";
        Assert.Equal("Ctrl+Alt+K", existingEditor.EditorHotkey.ToHotkeyString());
    }

    private static Task<NetworkDiscoveryResult> DiscoverNoNetworksAsync(CancellationToken _) =>
        Task.FromResult(new NetworkDiscoveryResult([]));
}
