using System.Collections.ObjectModel;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

public sealed class AppViewModelRoutineSaveTests : IDisposable
{
    private readonly TestSettingsWorkspace _workspace;

    public AppViewModelRoutineSaveTests()
    {
        _workspace = new TestSettingsWorkspace(nameof(AppViewModelRoutineSaveTests));
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("cancel")]
    [InlineData("replace")]
    [InlineData("change-conditions")]
    public void ConfirmedConditionRepairOnlyAppliesToTheOriginalRoutine(string outcome)
    {
        TestExecutionGuards.RunSta(() =>
        {
            var dialogs = new RecordingAppDialogService { YesNoResponse = AppDialogResult.Confirmed };
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance, dialogs);
            var model = harness.ViewModel;
            var original = new AudioRoutine
            {
                Id = "guarded",
                Name = "Guarded",
                Enabled = true,
                MasterVolumePercent = 40,
                Conditions = new() { DeviceAvailable = false },
                Triggers = [new() { Kind = RoutineTriggerKind.AudioPilotStartup }],
            };
            model.SetCachedSettingsForTests(new Settings { Routines = new() { Items = [original.Clone()] } });
            model.Routines.Add(original);
            AudioRoutine? reset = null, edited = null, replacement = null;
            RoutineEditorSection? section = null;
            model.PresentRoutineEditorForTests = editor =>
            {
                section = editor.SelectedSection;
                editor.Enabled = true;
                editor.ResetToInitialState();
                reset = editor.BuildRoutine();
                editor.RequiredNetworkName = "Office";
                edited = editor.BuildRoutine();
                if (outcome == "replace") model.Routines[0] = replacement = original.Clone();
                if (outcome == "change-conditions") original.Conditions = new() { ConnectedNetwork = "Home" };
                return outcome == "cancel" ? null : edited;
            };

            model.EditRoutine(original, owner: null);

            Assert.Single(dialogs.YesNoMessages);
            Assert.Equal(RoutineEditorSection.Conditions, section);
            Assert.NotNull(reset);
            Assert.False(reset.Enabled);
            Assert.False(reset.Conditions.HasRequirements);
            Assert.NotNull(edited);
            Assert.Equal(original.Id, edited.Id);
            Assert.False(edited.Enabled);
            Assert.Equal("Office", edited.Conditions.ConnectedNetwork);
            Assert.Equal(RoutineTriggerKind.AudioPilotStartup, Assert.Single(edited.Triggers).Kind);
            Assert.True(original.Enabled);
            if (outcome == "change-conditions") Assert.Equal("Home", original.Conditions.ConnectedNetwork);
            else Assert.True(original.Conditions.RequiresRepair);
            Assert.Same(outcome == "accept" ? edited : replacement ?? original, Assert.Single(model.Routines));
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ConditionRepairDoesNotReplaceACanceledOrSupersededRoutine(bool superseded, bool missingDevice)
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            var model = harness.ViewModel;
            var routine = System.Text.Json.JsonSerializer.Deserialize<AudioRoutine>(
                """{"Name":"Guarded","Enabled":true,"Conditions":{"Typo":"private-value"}}""", SettingsJson.Options)!;
            if (missingDevice) routine.Conditions = new() { DeviceMustBeDefault = true };
            var original = routine.Conditions;
            model.Routines.Add(routine);
            var dialogs = new RecordingAppDialogService
            {
                YesNoResponse = superseded ? AppDialogResult.Confirmed : AppDialogResult.Declined,
                OnConfirmation = _ =>
                {
                    if (superseded) routine.Conditions = new() { ConnectedNetwork = "Home" };
                },
            };
            TestPrivateAccess.SetField(model, "_dialogs", dialogs);
            model.EditRoutine(routine, owner: null);
            Assert.DoesNotContain("private-value", Assert.Single(dialogs.YesNoMessages).message, StringComparison.Ordinal);
            Assert.Same(routine, Assert.Single(model.Routines));
            Assert.True(routine.Enabled);
            if (superseded) Assert.Equal("Home", routine.Conditions.ConnectedNetwork);
            else Assert.Same(original, routine.Conditions);
        });
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void AutomaticRoutineAvailability_UsesSavedEnabledTriggersRegardlessOfTrayVisibility(bool hasTrigger, bool enabled, bool showInTray)
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            AppViewModel viewModel = harness.ViewModel;
            var saved = new AudioRoutine
            {
                Enabled = enabled,
                ShowInTrayMenu = showInTray,
                Triggers = hasTrigger ? [new() { Kind = RoutineTriggerKind.AudioPilotStartup }] : [],
            };
            var committed = new Settings { Routines = new() { Items = [saved] } };
            TestPrivateAccess.SetField(viewModel, "_cachedSettings", committed);
            viewModel.Routines.Add(new() { Enabled = true, Triggers = hasTrigger ? [] : [new() { Kind = RoutineTriggerKind.AudioPilotStartup }] });
            var runtime = new AppViewModelTrayRuntimeActions(viewModel);
            Assert.Equal(enabled && hasTrigger, runtime.HasAutomaticRoutines);
            Assert.Equal(enabled && showInTray, runtime.Routines.Count != 0);
            committed.Routines.Items.Clear();
            Assert.False(runtime.HasAutomaticRoutines);
        });
    }

    [Fact]
    public void TrayRoutines_ShowOnlyDirectShortcutsWithoutChangingSavedCycleBindings()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            var settings = new Settings();
            settings.Routines.Items =
            [
                new() { Id = "desk", Name = "Desk", ShowInTrayMenu = true, Hotkey = "Ctrl+Alt+D" },
                new() { Id = "day", Name = "Day", ShowInTrayMenu = true, Hotkey = "Ctrl+Alt+R", HotkeyCycleGroup = "Scenes" },
                new() { Id = "night", Name = "Night", ShowInTrayMenu = true, Hotkey = "Ctrl+Alt+R", HotkeyCycleGroup = "Scenes" },
            ];
            TestPrivateAccess.SetField(harness.ViewModel, "_cachedSettings", settings);

            var routines = new AppViewModelTrayRuntimeActions(harness.ViewModel).Routines;
            Assert.Equal(["desk", "day", "night"], routines.Select(static routine => routine.Id));
            Assert.Equal(["Ctrl+Alt+D", "", ""], routines.Select(static routine => routine.Hotkey));
            Assert.Equal("Ctrl+Alt+R", settings.Routines.Items[1].Hotkey);
        });
    }

    [Fact]
    public void RoutineEdits_PreserveComparisonSemanticsWithoutMutatingDrafts()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            AppViewModel viewModel = harness.ViewModel;
            var saved = new AudioRoutine
            {
                Id = "scheduled",
                Name = "Schedule",
                Hotkey = "Ctrl+Alt+R",
                OutputDeviceStableId = "Opaque-ID",
                Triggers = [new() { Id = "schedule", Kind = RoutineTriggerKind.Scheduled, Days = [DayOfWeek.Monday, DayOfWeek.Friday] }],
            };
            AudioRoutine draft = saved.Clone();
            draft.Hotkey = "Control+Alt+R";
            draft.Triggers[0] = draft.Triggers[0] with { Days = [DayOfWeek.Friday, DayOfWeek.Monday] };
            TestPrivateAccess.SetField(viewModel, "_cachedSettings", new Settings { Routines = new() { Items = [saved] } });
            viewModel.Routines.Add(draft);
            draft.DisplayOrder = 99;
            int notifications = 0;
            draft.PropertyChanged += (_, _) => notifications++;
            Assert.False(viewModel.HasRoutineEdits());
            Assert.Equal(0, notifications);
            Assert.Equal(99, draft.DisplayOrder);
            draft.OutputDeviceStableId = "opaque-id";
            Assert.True(viewModel.HasRoutineEdits());
            draft.OutputDeviceStableId = saved.OutputDeviceStableId;
            draft.Triggers[0] = draft.Triggers[0] with { Days = [DayOfWeek.Tuesday] };
            Assert.True(viewModel.HasRoutineEdits());
            draft.Triggers[0] = draft.Triggers[0] with { Days = [DayOfWeek.Friday, DayOfWeek.Monday], Time = new(13, 0) };
            Assert.True(viewModel.HasRoutineEdits());

            draft.Triggers = [new() { Id = "app", Kind = RoutineTriggerKind.Application, AppPath = "example.exe" }];
            draft.RestorePreviousAudioOnDeactivate = true;
            draft.Triggers.Clear();
            saved.Triggers.Clear();
            Assert.True(draft.RestorePreviousAudioOnDeactivate);
            Assert.False(viewModel.HasRoutineEdits());
            Assert.True(draft.RestorePreviousAudioOnDeactivate);
        });
    }

    [Fact]
    public void RoutineEdits_DetectGroupOnlyChangeAndIgnoreEquivalentReopenedTimeCondition()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            AppViewModel viewModel = harness.ViewModel;
            var saved = new AudioRoutine
            {
                Id = "desk",
                Name = "Desk",
                DisplayOrder = 1,
                MasterVolumePercent = 35,
                Hotkey = "Ctrl+Alt+R",
                Conditions = new()
                {
                    TimeWindow = new() { Start = new(22, 0), End = new(2, 0), Days = [DayOfWeek.Friday, DayOfWeek.Monday], TimeZoneId = "UTC" },
                },
            };
            TestPrivateAccess.SetField(viewModel, "_cachedSettings", new Settings { Routines = new() { Items = [saved] } });
            using var editor = new RoutineEditorViewModel([], [], saved);
            viewModel.Routines.Add(editor.BuildRoutine());
            Assert.False(viewModel.HasRoutineEdits());
            viewModel.Routines[0].HotkeyCycleGroup = "Desk setups";
            Assert.True(viewModel.HasRoutineEdits());
            viewModel.Routines[0].HotkeyCycleGroup = "";
            Assert.False(viewModel.HasRoutineEdits());
            editor.ConditionTuesday = true;
            viewModel.Routines[0] = editor.BuildRoutine();
            Assert.True(viewModel.HasRoutineEdits());
        });
    }

    [Fact]
    public void SaveRoutinesAsync_UpdatesCachedAndPersistedSettings_AndRefreshesRoutineHotkeys()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            SettingsService settingsService = harness.SettingsService;
            HotkeyService hotkeys = harness.Hotkeys;
            AppViewModel viewModel = harness.ViewModel;

            var cachedSettings = new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "old-routine",
                            Name = "Old Routine",
                            Enabled = true,
                            OutputDeviceId = "out-old",
                            OutputDeviceName = "Old Speakers",
                            Hotkey = "Ctrl+Alt+O"
                        }
                    ]
                }
            };

            TestPrivateAccess.SetField(viewModel, "_cachedSettings", cachedSettings);

            ObservableCollection<AudioRoutine> routines = viewModel.Routines;
            routines.Add(new AudioRoutine
            {
                Id = "routine-2",
                Name = "Routine 2",
                Enabled = true,
                DisplayOrder = 2,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
                InputDeviceId = "in-2",
                InputDeviceName = "Studio Mic",
                Hotkey = string.Empty,
                UsesApplicationTrigger = true,
                TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                RouteToApplication = true,
            });
            routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "Routine 1",
                Enabled = true,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                Hotkey = "Ctrl+Alt+T",
                ShowInTrayMenu = true
            });

            var native = new RecordingAppDialogService();
            TestPrivateAccess.SetField(viewModel, "_dialogs", native);
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(viewModel.SaveRoutinesAsync());

                Settings? currentSettings = viewModel.CurrentSettings;
                Assert.NotNull(currentSettings);
                Assert.False(viewModel.HasUnsavedRoutineChanges);

                Assert.Collection(
                    currentSettings!.Routines.Items,
                    first =>
                    {
                        Assert.Equal("routine-2", first.Id);
                        Assert.Equal("Routine 2", first.Name);
                        Assert.Equal(1, first.DisplayOrder);
                        Assert.True(first.UsesApplicationTrigger);
                        Assert.Equal(@"C:\Apps\Discord\Discord.exe", first.TriggerAppPath);
                        Assert.True(first.RouteToApplication);
                    },
                    second =>
                    {
                        Assert.Equal("routine-1", second.Id);
                        Assert.Equal("Routine 1", second.Name);
                        Assert.Equal(2, second.DisplayOrder);
                        Assert.Equal("Ctrl+Alt+T", second.Hotkey);
                        Assert.True(second.ShowInTrayMenu);
                    });

                Settings persisted = settingsService.LoadSettings();
                Assert.Collection(
                    persisted.Routines.Items,
                    first =>
                    {
                        Assert.Equal("routine-2", first.Id);
                        Assert.True(first.UsesApplicationTrigger);
                        Assert.Equal(@"C:\Apps\Discord\Discord.exe", first.TriggerAppPath);
                        Assert.True(first.RouteToApplication);
                    },
                    second =>
                    {
                        Assert.Equal("routine-1", second.Id);
                        Assert.Equal("Ctrl+Alt+T", second.Hotkey);
                        Assert.True(second.ShowInTrayMenu);
                    });

                List<(int Id, string Description)> registrations = TestPrivateAccess.GetRegisteredHotkeys(hotkeys);
                Assert.DoesNotContain(registrations, entry => entry.Description.Contains("Discord.exe", StringComparison.OrdinalIgnoreCase));
                Assert.Contains(registrations, entry => entry.Id == 10000 && entry.Description.Contains("Ctrl+Alt+T", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(registrations, entry => entry.Description.Contains("Ctrl+Alt+O", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveRoutinesAsync_DoesNotPersist_WhenConflictConfirmationIsDeclinedOrOutdated(bool editDuringConfirmation)
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            SettingsService settingsService = harness.SettingsService;
            AppViewModel viewModel = harness.ViewModel;

            Settings cachedSettings = new() { Routines = new RoutinesSettings { Items = [] } };
            TestPrivateAccess.SetField(viewModel, "_cachedSettings", cachedSettings);

            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            });
            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            });

            var native = new RecordingAppDialogService
            {
                YesNoResponse = editDuringConfirmation ? AppDialogResult.Confirmed : AppDialogResult.Declined,
                OnConfirmation = _ =>
                {
                    if (editDuringConfirmation) viewModel.Routines.RemoveAt(1);
                },
            };
            TestPrivateAccess.SetField(viewModel, "_dialogs", native);
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(viewModel.SaveRoutinesAsync());

                Assert.Single(native.YesNoMessages);
                Assert.Empty(settingsService.LoadSettings().Routines.Items);
                Assert.True(viewModel.HasUnsavedRoutineChanges);
            }
            finally
            {
            }
        });
    }

    [Fact]
    public void SaveRoutinesAsync_AutoSaveMode_SkipsConflictPrompt_AndLeavesEditsPending()
    {
        TestExecutionGuards.RunSta(() =>
        {
            using var harness = AppViewModelHarnessBuilder.CreateRoutineSaveHarness(_workspace, Dispatcher.CurrentDispatcher, Logger.Instance);
            SettingsService settingsService = harness.SettingsService;
            AppViewModel viewModel = harness.ViewModel;

            Settings cachedSettings = new() { Routines = new RoutinesSettings { Items = [] } };
            TestPrivateAccess.SetField(viewModel, "_cachedSettings", cachedSettings);

            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
            });
            viewModel.Routines.Add(new AudioRoutine
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.DeviceChange,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
            });

            var native = new RecordingAppDialogService();
            TestPrivateAccess.SetField(viewModel, "_dialogs", native);
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(
                    TestPrivateAccess.InvokeNonPublicTask(viewModel, "SaveRoutinesAsync", false, true));

                Assert.Empty(native.YesNoMessages);
                Assert.Empty(native.SuccessMessages);
                Assert.Empty(native.WarningMessages);
                Assert.Empty(settingsService.LoadSettings().Routines.Items);
                Assert.True(viewModel.HasUnsavedRoutineChanges);
            }
            finally
            {
            }
        });
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
