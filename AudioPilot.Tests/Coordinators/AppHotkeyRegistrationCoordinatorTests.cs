using System.Diagnostics;
using System.Threading.Channels;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Coordinators;

public sealed class AppHotkeyRegistrationCoordinatorTests : IDisposable
{
    private static readonly TimeSpan HotkeyActivationTimeout = TimeSpan.FromSeconds(10);
    private long _utcNowTicks = TimeSpan.TicksPerSecond;
    private FakeKeyboardHotkeyMessageHost _messageHost = null!;
    private readonly HotkeyService _hotkeys;

    public AppHotkeyRegistrationCoordinatorTests()
    {
        _hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => _messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        _hotkeys.InitializeInfrastructure();
    }

    [Fact]
    public async Task SpecificApp_SwappingAndRemovingRowsCancelsOldDispatch()
    {
        var calls = Channel.CreateUnbounded<(SpecificAppBinding Binding, Func<bool> Current)>();
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance,
            (binding, current) => calls.Writer.TryWrite((binding, current)));
        Settings initial = new();
        initial.Hotkeys.Volume.SpecificApps = [new(@"C:\Music.exe", Down: "Ctrl+Alt+F20")];
        initial.Hotkeys.Volume.OutputUp = "Ctrl+Alt+F21";
        Assert.Equal(0, coordinator.RegisterAll(initial).FailedCount);
        int id = SpecificAppBinding.Enumerate(initial).Single().Id;
        InvokeHotkeyById(id);
        var token = TestContext.Current.CancellationToken;
        var (firstBinding, firstCurrent) = await calls.Reader.ReadAsync(token).AsTask().WaitAsync(HotkeyActivationTimeout, token);
        Assert.Equal(-1, firstBinding.Direction);
        Assert.True(firstCurrent());
        _messageHost.ResetCounts();
        Assert.Equal(0, coordinator.RegisterChangedGlobalHotkeys(initial, initial.Clone()).FailedCount);
        Assert.Equal(0, _messageHost.RegisterCount);
        Assert.True(firstCurrent());
        Settings updated = initial.Clone();
        updated.Hotkeys.Volume.SpecificApps = [new(@"C:\Chat.exe", Down: "Ctrl+Alt+F21")];
        updated.Hotkeys.Volume.OutputUp = "Ctrl+Alt+F20";
        Assert.Equal(0, coordinator.RegisterChangedGlobalHotkeys(initial, updated).FailedCount);
        Assert.False(firstCurrent());
        _utcNowTicks += TimeSpan.TicksPerSecond;
        InvokeHotkeyById(id);
        var (secondBinding, secondCurrent) = await calls.Reader.ReadAsync(token).AsTask().WaitAsync(HotkeyActivationTimeout, token);
        Assert.Equal(@"C:\Chat.exe", secondBinding.Target);
        Assert.Equal(0, coordinator.RegisterChangedGlobalHotkeys(updated, new Settings()).FailedCount);
        Assert.False(secondCurrent());
        Assert.False(_messageHost.Trigger(id));
    }

    [Fact]
    public void MixerShortcut_CanSwapWithPickerAndDoesNotReregisterOnAnUnchangedApply()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        Settings initial = new();
        initial.Hotkeys.App.QuickDevicePicker = "Ctrl+Alt+F20";
        initial.Hotkeys.App.VolumeMixer = "Ctrl+Alt+F21";
        Assert.Equal(0, coordinator.RegisterAll(initial).FailedCount);
        Settings swapped = initial.Clone();
        swapped.Hotkeys.App.QuickDevicePicker = initial.Hotkeys.App.VolumeMixer;
        swapped.Hotkeys.App.VolumeMixer = initial.Hotkeys.App.QuickDevicePicker;
        _messageHost.ResetCounts();
        var result = coordinator.RegisterChangedGlobalHotkeys(initial, swapped);
        Assert.True(result.VolumeMixer.Attempted); Assert.True(result.VolumeMixer.Registered);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(2, _messageHost.RegisterCount); Assert.Equal(2, _messageHost.UnregisterCount);
        _messageHost.ResetCounts();
        result = coordinator.RegisterChangedGlobalHotkeys(swapped, swapped.Clone());
        Assert.False(result.VolumeMixer.Attempted); Assert.True(result.VolumeMixer.Registered);
        Assert.Equal(0, _messageHost.RegisterCount); Assert.Equal(0, _messageHost.UnregisterCount);
    }

    [Fact]
    public void Apply_SwapsGlobalAndRoutineBindingsWithoutReinstallingAnUnchangedShortcut()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        Settings initial = new();
        initial.Hotkeys.Volume.OutputUp = "Ctrl+Alt+F20";
        initial.Hotkeys.Volume.OutputDown = "Ctrl+Alt+F21";
        initial.Routines.Items = [new AudioRoutine { Id = "routine", Hotkey = "Ctrl+Alt+F22" }];
        Assert.Equal(0, coordinator.RegisterAll(initial).FailedCount);
        Assert.False(coordinator.RegisterRoutineHotkeys(initial.Routines.Items, _ => { }).HasFailures);
        _messageHost.ResetCounts();

        Settings updated = initial.Clone();
        updated.Hotkeys.Volume.OutputUp = "Ctrl+Alt+F21";
        updated.Hotkeys.Volume.OutputDown = "Ctrl+Alt+F22";
        updated.Routines.Items[0].Hotkey = "Ctrl+Alt+F20";
        Assert.Equal(0, coordinator.RegisterChangedGlobalHotkeys(initial, updated).FailedCount);
        Assert.Equal(1, coordinator.RegisterRoutineHotkeys(updated.Routines.Items, _ => { }).RegisteredGroupCount);
        Assert.Equal(3, _messageHost.RegisterCount);
        Assert.Equal(3, _messageHost.UnregisterCount);
    }

    [Fact]
    public void RegisterRoutineHotkeys_SwapsTwoRoutineBindings()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var first = new AudioRoutine { Id = "first", Hotkey = "Ctrl+Alt+F20" };
        var second = new AudioRoutine { Id = "second", Hotkey = "Ctrl+Alt+F21" };
        Assert.Equal(2, coordinator.RegisterRoutineHotkeys([first, second], _ => { }).RegisteredGroupCount);

        (first.Hotkey, second.Hotkey) = (second.Hotkey, first.Hotkey);

        var result = coordinator.RegisterRoutineHotkeys([first, second], _ => { });
        Assert.Equal(2, result.RegisteredGroupCount);
        Assert.False(result.HasFailures);
    }

    [Fact]
    public void SharedGroup_MapsRegistrationFailureToEveryMember()
    {
        Assert.True(_hotkeys.RegisterToggleAppVisibilityHotkey("Ctrl+Alt+R"));
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var first = new AudioRoutine { Id = "first", Hotkey = "Ctrl+Alt+R", HotkeyCycleGroup = "Desk", OutputVolumePercent = 30 };
        var second = first.Clone();
        second.Id = "second";
        var result = coordinator.RegisterRoutineHotkeys([first, second], _ => { });
        Assert.True(result.HasFailures);
        Assert.Equal(0, result.RegisteredGroupCount);
        Assert.Equal(result.AttemptedHotkeyIdsByRoutineId[first.Id], result.AttemptedHotkeyIdsByRoutineId[second.Id]);
    }

    [Fact]
    public async Task SharedGroup_RegistersOnceMapsEveryMemberAndRefreshesAfterRepresentativeRemoval()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var activations = Channel.CreateUnbounded<string>();
        var first = new AudioRoutine { Id = "first", Hotkey = "Ctrl+Alt+R", HotkeyCycleGroup = "Desk", OutputVolumePercent = 30, DisplayOrder = 1 };
        var second = new AudioRoutine { Id = "second", Hotkey = "Ctrl+Alt+R", HotkeyCycleGroup = "desk", OutputVolumePercent = 50, DisplayOrder = 2 };
        var disabled = second.Clone();
        disabled.Id = "disabled";
        disabled.Enabled = false;
        var result = coordinator.RegisterRoutineHotkeys([first, second, disabled], routine => activations.Writer.TryWrite(routine.HotkeyCycleGroup));
        Assert.Equal(1, result.RegisteredGroupCount);
        Assert.Equal(0, result.FailedGroupCount);
        Assert.Equal(1, _messageHost.RegisterCount);
        Assert.Equal(result.AttemptedHotkeyIdsByRoutineId[first.Id], result.AttemptedHotkeyIdsByRoutineId[second.Id]);
        Assert.False(result.AttemptedHotkeyIdsByRoutineId.ContainsKey(disabled.Id));
        InvokeHotkeyById(result.AttemptedHotkeyIdsByRoutineId[first.Id]);
        Assert.Equal("Desk", await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken));
        _messageHost.ResetCounts();
        coordinator.RegisterRoutineHotkeys([first, second], _ => { });
        Assert.Equal(0, _messageHost.RegisterCount);
        result = coordinator.RegisterRoutineHotkeys([second], routine => activations.Writer.TryWrite(routine.Id));
        _utcNowTicks += TimeSpan.TicksPerSecond;
        InvokeHotkeyById(result.AttemptedHotkeyIdsByRoutineId[second.Id]);
        Assert.Equal("second", await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken));
        second.Hotkey = "Ctrl+Alt+T";
        result = coordinator.RegisterRoutineHotkeys([first, second], _ => { });
        Assert.True(result.HasFailures);
        Assert.Equal(0, result.RegisteredGroupCount);
        Assert.False(_messageHost.Trigger(AppConstants.Hotkeys.RoutineHotkeyIdBase));
    }

    [Fact]
    public void SwitchHotkeyRegistrationResult_HasFailures_ReflectsAnyFailure()
    {
        var allSucceeded = SwitchHotkeyRegistrationResult.AllRegistered;

        var partialFailure = new SwitchHotkeyRegistrationResult(
            Output: new(true),
            Input: new(false),
            OutputReverse: new(true),
            InputReverse: new(true));

        Assert.False(allSucceeded.HasFailures);
        Assert.True(partialFailure.HasFailures);
    }

    [Fact]
    public void RegisterChangedGlobalHotkeys_AudioStatusBindingIsIndependentAndCanBeCleared()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var initial = new Settings();
        coordinator.RegisterAll(initial);
        _messageHost.ResetCounts();
        Settings updated = initial.Clone();
        updated.Hotkeys.App.ShowAudioStatus = "Ctrl+Alt+A";

        HotkeyRegistrationResult result = coordinator.RegisterChangedGlobalHotkeys(initial, updated);

        Assert.True(result.ShowAudioStatus.Attempted);
        Assert.True(result.ShowAudioStatus.Registered);
        Assert.False(result.ToggleAppVisibility.Attempted);
        Assert.False(result.Media.Attempted);
        Assert.Equal(1, _messageHost.RegisterCount);
        Assert.Equal(0, _messageHost.UnregisterCount);

        _messageHost.ResetCounts();
        result = coordinator.RegisterChangedGlobalHotkeys(updated, updated.Clone());
        Assert.False(result.ShowAudioStatus.Attempted);
        Assert.True(result.ShowAudioStatus.Registered);
        Assert.Equal(0, _messageHost.RegisterCount);

        Settings cleared = updated.Clone();
        cleared.Hotkeys.App.ShowAudioStatus = "";
        result = coordinator.RegisterChangedGlobalHotkeys(updated, cleared);
        Assert.True(result.ShowAudioStatus.Attempted);
        Assert.True(result.ShowAudioStatus.Registered);
        Assert.Equal(1, _messageHost.UnregisterCount);
        Assert.False(_messageHost.Trigger(AppConstants.Hotkeys.ShowAudioStatusHotkeyId));
    }

    [Fact]
    public void RegisterChangedGlobalHotkeys_DevicePickerBindingIsIndependentAndCanBeCleared()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var initial = new Settings();
        coordinator.RegisterAll(initial);
        _messageHost.ResetCounts();
        Settings updated = initial.Clone();
        updated.Hotkeys.App.QuickDevicePicker = "Ctrl+Alt+D";

        HotkeyRegistrationResult result = coordinator.RegisterChangedGlobalHotkeys(initial, updated);

        Assert.True(result.QuickDevicePicker.Attempted);
        Assert.True(result.QuickDevicePicker.Registered);
        Assert.False(result.ToggleAppVisibility.Attempted);
        Assert.False(result.Media.Attempted);
        Assert.Equal(1, _messageHost.RegisterCount);
        Assert.Equal(0, _messageHost.UnregisterCount);

        _messageHost.ResetCounts();
        result = coordinator.RegisterChangedGlobalHotkeys(updated, updated.Clone());
        Assert.False(result.QuickDevicePicker.Attempted);
        Assert.True(result.QuickDevicePicker.Registered);
        Assert.Equal(0, _messageHost.RegisterCount);

        Settings cleared = updated.Clone();
        cleared.Hotkeys.App.QuickDevicePicker = "";
        result = coordinator.RegisterChangedGlobalHotkeys(updated, cleared);
        Assert.True(result.QuickDevicePicker.Attempted);
        Assert.True(result.QuickDevicePicker.Registered);
        Assert.Equal(1, _messageHost.UnregisterCount);
        Assert.False(_messageHost.Trigger(AppConstants.Hotkeys.QuickDevicePickerHotkeyId));
    }

    [Fact]
    public void HotkeyRegistrationResult_FailedCount_AndSwitchResult_AggregateCorrectly()
    {
        var result = new HotkeyRegistrationResult(
            ToggleAppVisibility: new(false),
            Media: new(true),
            Mute: new(false),
            ListenToInput: new(true),
            VolumeStep: new(false),
            Switch: new SwitchHotkeyRegistrationResult(
                Output: new(true),
                Input: new(false),
                OutputReverse: new(true),
                InputReverse: new(true)));

        Assert.Equal(4, result.FailedCount);

        var switchResult = result.Switch;
        Assert.True(switchResult.HasFailures);
        Assert.True(switchResult.Output.Registered);
        Assert.False(switchResult.Input.Registered);
        Assert.True(switchResult.OutputReverse.Registered);
        Assert.True(switchResult.InputReverse.Registered);
    }

    [Fact]
    public async Task RegisterRoutineHotkeys_SkipsDuplicateRoutineHotkeys_AndRegistersUniqueHotkeys()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var activations = Channel.CreateUnbounded<string>();
        var routines = new[]
        {
            new AudioRoutine
            {
                Id = "routine-2",
                Name = "Second",
                Enabled = true,
                DisplayOrder = 2,
                OutputDeviceId = "out-2",
                Hotkey = "Ctrl+Alt+R"
            },
            new AudioRoutine
            {
                Id = "routine-1",
                Name = "First",
                Enabled = true,
                DisplayOrder = 1,
                OutputDeviceId = "out-1",
                Hotkey = "Ctrl+Alt+R"
            }
        };

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(routines, routine => activations.Writer.TryWrite(routine.Id));

        Assert.Equal(1, result.RegisteredGroupCount);
        Assert.Equal(1, result.FailedGroupCount);
        Assert.Equal(2, result.ActiveRoutineCount);

        InvokeHotkeyById(10000);
        string firstActivation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);

        InvokeHotkeyById(10000);
        _utcNowTicks += AppConstants.Timing.HotkeyDebounceTicks + TimeSpan.TicksPerMillisecond;
        InvokeHotkeyById(10000);
        string secondActivation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);

        Assert.Equal("routine-1", firstActivation);
        Assert.Equal("routine-1", secondActivation);
    }

    [Fact]
    public async Task RegisterRoutineHotkeys_ReplacesPreviousRegistrations_WhenCalledAgain()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var activations = Channel.CreateUnbounded<string>();

        coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-old",
                    Name = "Old",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+R"
                }
            ],
            routine => activations.Writer.TryWrite(routine.Id));

        coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-new",
                    Name = "New",
                    Enabled = true,
                    DisplayOrder = 1,
                    InputDeviceId = "in-1",
                    Hotkey = "Ctrl+Alt+T"
                }
            ],
            routine => activations.Writer.TryWrite(routine.Id));

        InvokeHotkeyById(10000);
        string activation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);

        Assert.Equal("routine-new", activation);
    }

    [Fact]
    public void RegisterRoutineHotkeys_AssignsDistinctAttemptedIds_WhenEarlierRegistrationsFail()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);

        bool appHotkeyRegistered = _hotkeys.RegisterOutputSwitchHotkey("Ctrl+Alt+R");
        Assert.True(appHotkeyRegistered);

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-alpha",
                    Name = "Alpha",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+R"
                },
                new AudioRoutine
                {
                    Id = "routine-beta",
                    Name = "Beta",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "Ctrl+Alt+T"
                }
            ],
            static _ => { });

        Assert.Equal(2, result.AttemptedHotkeyIdsByRoutineId.Count);
        Assert.Equal(10000, result.AttemptedHotkeyIdsByRoutineId["routine-alpha"]);
        Assert.Equal(10001, result.AttemptedHotkeyIdsByRoutineId["routine-beta"]);
        Assert.Equal(HotkeyRegistrationOutcomeKind.Duplicate, _hotkeys.GetLastRegistrationOutcome(10000).Kind);
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, _hotkeys.GetLastRegistrationOutcome(10001).Kind);
    }

    [Fact]
    public void RegisterAll_WithFullReset_RecreatesUnchangedRoutineHotkeys()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var routine = new AudioRoutine
        {
            Id = "resume-routine",
            Name = "Resume routine",
            Enabled = true,
            TriggerKind = RoutineTriggerKind.Hotkey,
            OutputDeviceId = "out-1",
            Hotkey = "Ctrl+Alt+F10"
        };

        RoutineHotkeyRegistrationResult initial = coordinator.RegisterRoutineHotkeys([routine], static _ => { });
        int hotkeyId = initial.AttemptedHotkeyIdsByRoutineId[routine.Id];
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, _hotkeys.GetLastRegistrationOutcome(hotkeyId).Kind);

        coordinator.RegisterAll(new Settings(), unregisterAllFirst: true);
        Assert.Equal(HotkeyRegistrationOutcomeKind.None, _hotkeys.GetLastRegistrationOutcome(hotkeyId).Kind);

        RoutineHotkeyRegistrationResult restored = coordinator.RegisterRoutineHotkeys([routine], static _ => { });

        Assert.Equal(1, restored.RegisteredGroupCount);
        Assert.Equal(0, restored.FailedGroupCount);
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, _hotkeys.GetLastRegistrationOutcome(hotkeyId).Kind);
    }

    [Fact]
    public void RegisterRoutineHotkeys_IgnoresDisabledAndInvalidRoutines_InActiveCounts()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "enabled-valid",
                    Name = "Valid",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+Y"
                },
                new AudioRoutine
                {
                    Id = "enabled-invalid",
                    Name = "Invalid",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "Ctrl+NotAKey"
                },
                new AudioRoutine
                {
                    Id = "disabled-valid",
                    Name = "Disabled",
                    Enabled = false,
                    DisplayOrder = 3,
                    OutputDeviceId = "out-3",
                    Hotkey = "Ctrl+Alt+U"
                }
            ],
            _ => { });

        Assert.Equal(1, result.RegisteredGroupCount);
        Assert.Equal(0, result.FailedGroupCount);
        Assert.Equal(2, result.ActiveRoutineCount);
    }

    [Fact]
    public void RegisterRoutineHotkeys_RedactsHotkeyAndRoutineIdentifiers_InFailureLogs()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppHotkeyRegistrationCoordinatorTests), "routine-hotkey-registration.log", LogLevel.Warning);
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, loggerScope.Logger);

        _ = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-alpha",
                    Name = "Alpha",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+R"
                },
                new AudioRoutine
                {
                    Id = "routine-beta",
                    Name = "Beta",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "Ctrl+Alt+R"
                }
            ],
            static _ => { });

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains($"hotkey={LogPrivacy.Label("Ctrl+Alt+R")}", logText, StringComparison.Ordinal);
        Assert.Contains($"routineId={LogPrivacy.Id("routine-beta")}", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("hotkey=Ctrl+Alt+R", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("routineId=routine-beta", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterRoutineHotkeys_LogsDegradedDeliverySummary_WhenFallbackIsUsed()
    {
        using var loggerScope = new TestLoggerScope(nameof(AppHotkeyRegistrationCoordinatorTests), "routine-hotkey-fallback.log", LogLevel.Info);
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(hotkeys, "_logger", loggerScope.Logger);
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, loggerScope.Logger);

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-alpha",
                    Name = "Alpha",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "F8"
                },
                new AudioRoutine
                {
                    Id = "routine-beta",
                    Name = "Beta",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "F9"
                }
            ],
            static _ => { });

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Equal(2, result.RegisteredGroupCount);
        Assert.Equal(0, result.FailedGroupCount);
        Assert.Contains("hotkey-register-group-delivery", logText, StringComparison.Ordinal);
        Assert.Contains("group=routine", logText, StringComparison.Ordinal);
        Assert.Contains("hookOnlyFallback=2", logText, StringComparison.Ordinal);
        Assert.Contains("degraded=true", logText, StringComparison.Ordinal);
        Assert.Contains("hybrid=0", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterChangedGlobalHotkeys_ReRegistersOnlyChangedGroup()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, Logger.Instance);

        Settings initial = new()
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O",
                    ReverseSwitchHotkey = "Ctrl+Shift+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+I",
                    ReverseSwitchHotkey = "Ctrl+Shift+I"
                }
            },
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = "Ctrl+Alt+H"
                },
                Media = new HotkeysMediaSettings
                {
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+J",
                    PreviousTrack = "Ctrl+Alt+K"
                },
                Mute = new HotkeysMuteSettings
                {
                    Input = "Ctrl+Alt+M",
                    Output = "Ctrl+Alt+U",
                    Deafen = "Ctrl+Alt+G"
                },
                Listen = new HotkeysListenSettings
                {
                    ListenToInput = "Ctrl+Alt+L"
                },
                Volume = new HotkeysVolumeSettings
                {
                    OutputUp = "Ctrl+Shift+D1",
                    OutputDown = "Ctrl+Shift+D2",
                    InputUp = "Ctrl+Shift+D3",
                    InputDown = "Ctrl+Shift+D4"
                }
            }
        };

        HotkeyRegistrationResult initialResult = coordinator.RegisterAll(initial);
        Assert.NotNull(messageHost);
        Assert.Equal(16, messageHost!.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        Assert.Equal(0, initialResult.FailedCount);
        messageHost.ResetCounts();

        Settings updated = AppSettingsWorkflowCoordinator.CloneSettings(initial);
        updated.Hotkeys.App.ToggleAppVisibility = "Ctrl+Alt+Y";

        HotkeyRegistrationResult result = coordinator.RegisterChangedGlobalHotkeys(initial, updated);

        Assert.Equal(1, messageHost.RegisterCount);
        Assert.Equal(1, messageHost.UnregisterCount);
        Assert.True(result.ToggleAppVisibility.Attempted);
        Assert.False(result.Media.Attempted);
        Assert.False(result.Mute.Attempted);
        Assert.False(result.ListenToInput.Attempted);
        Assert.False(result.VolumeStep.Attempted);
        Assert.False(result.Switch.Output.Attempted);
        Assert.False(result.Switch.Input.Attempted);
        Assert.False(result.Switch.OutputReverse.Attempted);
        Assert.False(result.Switch.InputReverse.Attempted);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void RegisterChangedGlobalHotkeys_ReRegistersMediaGroup_WhenShowCurrentTrackBindingChanges()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, Logger.Instance);

        Settings initial = new()
        {
            Hotkeys = new HotkeysSettings
            {
                App = new HotkeysAppSettings
                {
                    ToggleAppVisibility = string.Empty
                },
                Media = new HotkeysMediaSettings
                {
                    ShowCurrentTrack = string.Empty,
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+J",
                    PreviousTrack = "Ctrl+Alt+K"
                }
            }
        };

        HotkeyRegistrationResult initialResult = coordinator.RegisterAll(initial);
        Assert.NotNull(messageHost);
        Assert.Equal(3, messageHost!.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        Assert.Equal(0, initialResult.FailedCount);
        messageHost.ResetCounts();

        Settings updated = AppSettingsWorkflowCoordinator.CloneSettings(initial);
        updated.Hotkeys.Media.ShowCurrentTrack = "Ctrl+Alt+Y";

        HotkeyRegistrationResult result = coordinator.RegisterChangedGlobalHotkeys(initial, updated);

        Assert.Equal(1, messageHost.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        Assert.False(result.ToggleAppVisibility.Attempted);
        Assert.True(result.Media.Attempted);
        Assert.False(result.Mute.Attempted);
        Assert.False(result.ListenToInput.Attempted);
        Assert.False(result.VolumeStep.Attempted);
        Assert.False(result.Switch.Output.Attempted);
        Assert.False(result.Switch.Input.Attempted);
        Assert.False(result.Switch.OutputReverse.Attempted);
        Assert.False(result.Switch.InputReverse.Attempted);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void RegisterChangedGlobalHotkeys_ReRegistersMediaGroup_WhenShowCurrentTrackChanges()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, Logger.Instance);

        Settings initial = new()
        {
            Hotkeys = new HotkeysSettings
            {
                Media = new HotkeysMediaSettings
                {
                    ShowCurrentTrack = "Ctrl+Alt+Y",
                    PlayPause = "Ctrl+Alt+P",
                    NextTrack = "Ctrl+Alt+J",
                    PreviousTrack = "Ctrl+Alt+K",
                }
            }
        };

        HotkeyRegistrationResult initialResult = coordinator.RegisterAll(initial);
        Assert.NotNull(messageHost);
        Assert.Equal(5, messageHost!.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        Assert.Equal(0, initialResult.FailedCount);
        messageHost.ResetCounts();

        Settings updated = AppSettingsWorkflowCoordinator.CloneSettings(initial);
        updated.Hotkeys.Media.ShowCurrentTrack = "Ctrl+Alt+Shift+Y";

        HotkeyRegistrationResult result = coordinator.RegisterChangedGlobalHotkeys(initial, updated);

        Assert.Equal(1, messageHost.RegisterCount);
        Assert.Equal(1, messageHost.UnregisterCount);
        Assert.False(result.ToggleAppVisibility.Attempted);
        Assert.True(result.Media.Attempted);
        Assert.False(result.Mute.Attempted);
        Assert.False(result.ListenToInput.Attempted);
        Assert.False(result.VolumeStep.Attempted);
        Assert.False(result.Switch.Output.Attempted);
        Assert.False(result.Switch.Input.Attempted);
        Assert.False(result.Switch.OutputReverse.Attempted);
        Assert.False(result.Switch.InputReverse.Attempted);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void RegisterChangedSwitchHotkeys_ReRegistersOnlyChangedSwitchBinding()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, Logger.Instance);

        Settings initial = new()
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                Output = new DeviceSwitchingOutputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+O",
                    ReverseSwitchHotkey = "Ctrl+Shift+O"
                },
                Input = new DeviceSwitchingInputSettings
                {
                    HotkeysEnabled = true,
                    SwitchHotkey = "Ctrl+Alt+I",
                    ReverseSwitchHotkey = "Ctrl+Shift+I"
                }
            }
        };

        SwitchHotkeyRegistrationResult initialResult = coordinator.RegisterChangedSwitchHotkeys(null, initial);
        Assert.False(initialResult.HasFailures);
        Assert.NotNull(messageHost);
        Assert.Equal(4, messageHost!.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        messageHost.ResetCounts();

        Settings updated = AppSettingsWorkflowCoordinator.CloneSettings(initial);
        updated.DeviceSwitching.Input.ReverseSwitchHotkey = "Ctrl+Alt+U";

        SwitchHotkeyRegistrationResult result = coordinator.RegisterChangedSwitchHotkeys(initial, updated);

        Assert.Equal(1, messageHost.RegisterCount);
        Assert.Equal(1, messageHost.UnregisterCount);
        Assert.False(result.Output.Attempted);
        Assert.False(result.Input.Attempted);
        Assert.False(result.OutputReverse.Attempted);
        Assert.True(result.InputReverse.Attempted);
        Assert.False(result.HasFailures);
    }

    [Fact]
    public async Task RegisterRoutineHotkeys_RetainsUnchangedRegistrations_AndRefreshesChangedRoutinePayload()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var hotkeys = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        hotkeys.InitializeInfrastructure();
        var coordinator = new AppHotkeyRegistrationCoordinator(hotkeys, Logger.Instance);
        var activations = Channel.CreateUnbounded<string>();

        coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-alpha",
                    Name = "Alpha",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+F8"
                },
                new AudioRoutine
                {
                    Id = "routine-beta",
                    Name = "Beta",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "Ctrl+Alt+F9"
                }
            ],
            routine => activations.Writer.TryWrite(routine.Name));

        Assert.NotNull(messageHost);
        Assert.Equal(2, messageHost!.RegisterCount);
        Assert.Equal(0, messageHost.UnregisterCount);
        messageHost.ResetCounts();

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-alpha",
                    Name = "Alpha",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "Ctrl+Alt+F8"
                },
                new AudioRoutine
                {
                    Id = "routine-beta",
                    Name = "Beta Updated",
                    Enabled = true,
                    DisplayOrder = 2,
                    OutputDeviceId = "out-2",
                    Hotkey = "Ctrl+Alt+F9"
                }
            ],
            routine => activations.Writer.TryWrite(routine.Name));

        Assert.Equal(1, messageHost.RegisterCount);
        Assert.Equal(1, messageHost.UnregisterCount);
        Assert.Equal(10000, result.AttemptedHotkeyIdsByRoutineId["routine-alpha"]);
        Assert.Equal(10001, result.AttemptedHotkeyIdsByRoutineId["routine-beta"]);

        Assert.NotNull(messageHost);
        Assert.True(messageHost!.Trigger(10000));
        string alphaActivation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);
        Assert.Equal("Alpha", alphaActivation);

        _utcNowTicks += AppConstants.Timing.HotkeyDebounceTicks + TimeSpan.TicksPerMillisecond;
        Assert.True(messageHost.Trigger(10001));
        string betaActivation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);
        Assert.Equal("Beta Updated", betaActivation);
    }

    [Fact]
    public async Task RegisterRoutineHotkeys_AllowsStandaloneSpecialKeys()
    {
        var coordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, Logger.Instance);
        var activations = Channel.CreateUnbounded<string>();

        RoutineHotkeyRegistrationResult result = coordinator.RegisterRoutineHotkeys(
            [
                new AudioRoutine
                {
                    Id = "routine-printscreen",
                    Name = "PrintScreen",
                    Enabled = true,
                    DisplayOrder = 1,
                    OutputDeviceId = "out-1",
                    Hotkey = "PrintScreen"
                }
            ],
            routine => activations.Writer.TryWrite(routine.Id));

        Assert.Equal(1, result.RegisteredGroupCount);
        Assert.Equal(0, result.FailedGroupCount);

        InvokeHotkeyById(10000);
        string activation = await activations.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(HotkeyActivationTimeout, TestContext.Current.CancellationToken);

        Assert.Equal("routine-printscreen", activation);
    }

    private void InvokeHotkeyById(int id)
    {
        Assert.True(_messageHost.Trigger(id));
    }

    public void Dispose()
    {
        _hotkeys.Dispose();
    }

    private sealed class FakeKeyboardHotkeyMessageHost(Action<int, KeyboardHotkeyEvent> dispatchHotkeyId) : IKeyboardHotkeyMessageHost
    {
        private readonly Action<int, KeyboardHotkeyEvent> _dispatchHotkeyId = dispatchHotkeyId;
        private readonly HashSet<int> _registeredHotkeyIds = [];

        public int RegisterCount { get; private set; }
        public int UnregisterCount { get; private set; }
        public bool IsRunning { get; private set; }

        public bool TryStart()
        {
            IsRunning = true;
            return true;
        }

        public HotkeyOsRegistrationResult RegisterHotkey(int id, uint fsModifiers, uint vk)
        {
            RegisterCount++;
            _registeredHotkeyIds.Add(id);
            return new HotkeyOsRegistrationResult(Succeeded: true);
        }

        public void UnregisterHotkey(int id)
        {
            UnregisterCount++;
            _registeredHotkeyIds.Remove(id);
        }

        public void Stop()
        {
            IsRunning = false;
            _registeredHotkeyIds.Clear();
        }

        public void Dispose()
        {
            Stop();
        }

        public void ResetCounts()
        {
            RegisterCount = 0;
            UnregisterCount = 0;
        }

        public bool Trigger(int id)
        {
            if (!_registeredHotkeyIds.Contains(id))
            {
                return false;
            }

            _dispatchHotkeyId(id, new(Stopwatch.GetTimestamp(), unchecked((uint)Environment.TickCount)));
            return true;
        }
    }
}
