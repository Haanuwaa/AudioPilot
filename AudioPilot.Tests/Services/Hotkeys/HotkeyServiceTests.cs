using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class HotkeyServiceTests : IDisposable
{
    private long _utcNowTicks = TimeSpan.TicksPerSecond;
    private FakeKeyboardHotkeyMessageHost _messageHost = null!;
    private readonly HotkeyService _service;

    public HotkeyServiceTests()
    {
        _service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            keyboardMessageHostFactory: dispatch => _messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
    }

    [Fact]
    public void VolumeWheelAccumulatesPartialDetentsAndMergesOnlyAdjacentCompatibleSteps()
    {
        long debounceTime = TimeSpan.TicksPerSecond;
        long timestamp = Stopwatch.GetTimestamp();
        Queue<Action> queued = [];
        FakeMouseHotkeyCaptureHost? mouse = null;
        using var service = new HotkeyService(null, new HotkeyDispatchCoordinator(Logger.Instance, () => debounceTime, queued.Enqueue),
            keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
            mouseCaptureHostFactory: dispatch => mouse = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        List<int> volumes = [];
        List<int> mute = [];
        service.OnOutputVolumeUpPressed += () => volumes.Add(service.VolumeDispatchSteps);
        service.OnOutputVolumeDownPressed += () => volumes.Add(-service.VolumeDispatchSteps);
        service.OnDeafenPressed += () => mute.Add(service.VolumeDispatchSteps);
        Assert.True(service.RegisterVolumeStepHotkeys("Alt+WheelUp", "Alt+WheelDown", null, null));
        Assert.True(service.RegisterMuteHotkeys(null, null, "Alt+WheelLeft"));
        service.InitializeInfrastructure();

        void Scroll(HotkeyMainInput input, int delta)
        {
            Assert.True(mouse!.Trigger(input, HotkeyModifierMask.Alt, delta, timestamp));
            timestamp += Stopwatch.Frequency / 100;
            debounceTime += TimeSpan.TicksPerMillisecond * 10;
        }
        for (int i = 0; i < 4; i++) Scroll(HotkeyMainInput.WheelUp, 30);
        Scroll(HotkeyMainInput.WheelUp, 360);
        Scroll(HotkeyMainInput.WheelDown, -120);
        Scroll(HotkeyMainInput.WheelUp, 120);
        Scroll(HotkeyMainInput.WheelLeft, -360);
        debounceTime += TimeSpan.TicksPerMillisecond * 100;
        Scroll(HotkeyMainInput.WheelLeft, -120);
        while (queued.TryDequeue(out var drain)) drain();

        Assert.Equal([4, -1, 1], volumes);
        Assert.Equal([1, 1], mute);
    }

    [Fact]
    public void RepeatableKeyboardVolumeHotkey_DoesNotDropFastRepeatsToToggleDebounce()
    {
        long debounceTime = TimeSpan.TicksPerSecond;
        Queue<Action> queued = [];
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        using var service = new HotkeyService(
            null,
            new HotkeyDispatchCoordinator(Logger.Instance, () => debounceTime, queued.Enqueue),
            keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        int volumeUps = 0;
        int outputSwitches = 0;
        service.OnOutputVolumeUpPressed += () => volumeUps++;
        service.OnOutputSwitchHotkeyPressed += () => outputSwitches++;
        Assert.True(service.RegisterVolumeStepHotkeys("F23", null, null, null));
        Assert.True(service.RegisterOutputSwitchHotkey("F24"));
        service.InitializeInfrastructure();

        // Two 33ms key repeats (below 50ms debounce) both dispatch for repeatable volume hotkeys,
        // while a non-repeatable switch hotkey still debounces within 50ms.
        Assert.True(keyboard!.Trigger(HotkeyMainInput.FromKeyboard(Key.F23), HotkeyModifierMask.None));
        debounceTime += TimeSpan.TicksPerMillisecond * 33;
        Assert.True(keyboard.Trigger(HotkeyMainInput.FromKeyboard(Key.F23), HotkeyModifierMask.None));

        Assert.True(keyboard.Trigger(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None));
        debounceTime += TimeSpan.TicksPerMillisecond * 33;
        Assert.True(keyboard.Trigger(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None));

        while (queued.TryDequeue(out var drain)) drain();
        Assert.Equal(2, volumeUps);
        Assert.Equal(1, outputSwitches);
    }

    [Fact]
    public void RuntimeSnapshotReportsCaptureAndRegistrationStateWithoutKeyValues()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            var capture = new HotkeyCaptureSession(_ => false);
            using var service = new HotkeyService(null, new HotkeyDispatchCoordinator(Logger.Instance, () => TimeSpan.TicksPerSecond),
                keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
                keyboardCaptureHostFactory: dispatch => new FakeKeyboardHotkeyCaptureHost(dispatch),
                mouseCaptureHostFactory: dispatch => new FakeMouseHotkeyCaptureHost(dispatch), captureSession: capture);
            service.InitializeInfrastructure();
            Assert.True(service.RegisterOutputSwitchHotkey("F23"));
            Assert.True(service.RegisterInputSwitchHotkey("MouseX1"));
            var before = service.CaptureRuntimeSnapshot();
            Assert.True(before.Initialized);
            Assert.Equal(2, before.BindingCount);
            Assert.False(before.CaptureSuspended);
            using (capture.Acquire())
            {
                var suspended = service.CaptureRuntimeSnapshot();
                Assert.True(suspended.CaptureSuspended);
                Assert.Equal(2, suspended.BindingCount);
                string json = AudioPilot.Cli.CliOutputFormatter.SerializeCliJson(suspended);
                Assert.DoesNotContain("F23", json, StringComparison.Ordinal);
                Assert.DoesNotContain("MouseX1", json, StringComparison.Ordinal);
                Assert.Contains(suspended.Registrations, item => item.ActionId == AppConstants.Hotkeys.OutputSwitchHotkeyId && item.LastOutcome == "Registered");
            }
            Assert.False(service.CaptureRuntimeSnapshot().CaptureSuspended);
        });
    }

    [Fact]
    public void Capture_SuspendsAllDeliveryPathsAcrossRegistrationAndDiscardsQueuedActions()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            var down = new HashSet<int> { 0x77 };
            var capture = new HotkeyCaptureSession(down.Contains);
            var queued = new List<Action>();
            FakeKeyboardHotkeyMessageHost? messages = null;
            FakeKeyboardHotkeyCaptureHost? keyboard = null;
            FakeMouseHotkeyCaptureHost? mouse = null;
            using var service = new HotkeyService(null,
                new HotkeyDispatchCoordinator(Logger.Instance, () => TimeSpan.TicksPerSecond, queued.Add),
                keyboardMessageHostFactory: dispatch => messages = new FakeKeyboardHotkeyMessageHost(dispatch),
                keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
                mouseCaptureHostFactory: dispatch => mouse = new FakeMouseHotkeyCaptureHost(dispatch),
                captureSession: capture);
            service.InitializeInfrastructure();
            int calls = 0;
            service.OnOutputSwitchHotkeyPressed += () => calls++;
            service.OnInputSwitchHotkeyPressed += () => calls++;
            Assert.True(service.RegisterOutputSwitchHotkey("F23"));
            Assert.True(service.RegisterInputSwitchHotkey("MouseX1"));
            Assert.True(messages!.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
            Action queuedBeforeCapture = Assert.Single(queued);
            using (capture.Acquire())
            {
                Assert.False(messages.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
                Assert.False(keyboard!.Trigger(HotkeyMainInput.FromKeyboard(Key.F23), HotkeyModifierMask.None));
                Assert.False(mouse!.Trigger(HotkeyMainInput.FromMouseButton(MouseButton.XButton1), HotkeyModifierMask.None));
                down.Add(0x87);
                capture.TrackKeyDown(0x87);
                // Auto-save replaces registrations while the capture field still owns focus.
                Assert.True(service.RegisterOutputSwitchHotkey("F24"));
                Assert.False(messages.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
                Assert.False(keyboard.Trigger(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None));
            }
            Assert.True(capture.IsActive);
            Assert.False(messages.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
            down.Remove(0x87);
            Assert.True(capture.TryResume());
            Assert.Contains(0x77, down);
            queuedBeforeCapture();
            Assert.Equal(0, calls);
            queued.Clear();
            Assert.True(messages.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
            Assert.True(mouse!.Trigger(HotkeyMainInput.FromMouseButton(MouseButton.XButton1), HotkeyModifierMask.None));
            foreach (Action action in queued) action();
            Assert.Equal(2, calls);
        });
    }

    [Fact]
    public void Capture_ReleasesMicrophoneHoldBeforeCancellationAndKeepsItsBinding()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            var capture = new HotkeyCaptureSession(_ => false);
            FakeKeyboardHotkeyCaptureHost? keyboard = null;
            using var service = new HotkeyService(null, null,
                keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
                keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
                captureSession: capture);
            service.InitializeInfrastructure();
            Assert.True(service.RegisterMuteHotkeys("", "", "", "F24", ""));
            Assert.True(keyboard!.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out var binding));
            var held = Assert.IsType<HotkeyHeldInputState>(binding.HoldState);
            Assert.True(held.Press());
            bool cancelled = false;
            service.OnMicrophoneHoldCancelled += () => { Assert.False(held.IsHeld()); cancelled = true; };
            using (capture.Acquire())
            {
                Assert.True(cancelled);
                Assert.False(keyboard.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out _));
            }
            Assert.True(keyboard.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out var resumed));
            Assert.Same(held, resumed.HoldState);
        });
    }

    [Fact]
    public void Capture_ResumeHonorsAConflictAcquiredWhileEditing()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            var capture = new HotkeyCaptureSession(_ => false);
            bool available = true;
            FakeKeyboardHotkeyCaptureHost? keyboard = null;
            using var service = new HotkeyService(null, null,
                keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch,
                    () => new HotkeyOsRegistrationResult(available, available ? 0 : 1409)),
                keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
                captureSession: capture);
            service.InitializeInfrastructure();
            Assert.True(service.RegisterOutputSwitchHotkey("F24"));
            int reported = 0;
            int completed = 0;
            service.CaptureRegistrationFailed += () => reported++;
            service.CaptureRegistrationCompleted += () => completed++;
            using (capture.Acquire()) available = false;
            Assert.Equal(1, reported);
            Assert.Equal(1, completed);
            Assert.Equal(HotkeyRegistrationOutcomeKind.ExternalConflict,
                service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId).Kind);
            Assert.False(keyboard!.Trigger(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None));
            available = true;
            using (capture.Acquire()) Assert.True(service.RegisterOutputSwitchHotkey("F24"));
            Assert.Equal(2, completed);
            Assert.Equal(1, reported);
            Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId).Kind);
        });
    }

    [Fact]
    public void Capture_WhenNeitherDeliveryPathRecovers_ReportsKeyboardHookUnavailable()
    {
        var capture = new HotkeyCaptureSession(_ => false);
        bool available = true;
        using var service = new HotkeyService(null, null,
            keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch,
                () => new HotkeyOsRegistrationResult(available, available ? 0 : 1409)),
            keyboardCaptureHostFactory: dispatch => new FakeKeyboardHotkeyCaptureHost(dispatch) { CanStart = false },
            captureSession: capture);
        service.InitializeInfrastructure();
        int id = AppConstants.Hotkeys.RoutineHotkeyIdBase;
        Assert.True(service.RegisterDynamicHotkey(id, "Ctrl+Alt+F24", static () => { }, "Routine"));
        int failures = 0;
        service.CaptureRegistrationFailed += () => failures++;

        using (capture.Acquire()) available = false;

        Assert.Equal(HotkeyRegistrationOutcomeKind.KeyboardHookUnavailable, service.GetLastRegistrationOutcome(id).Kind);
        Assert.Equal(1, failures);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_ReturnsFalse_WhenHotkeyStringInvalid()
    {
        bool registered = _service.RegisterOutputSwitchHotkey("Ctrl+NotARealKey");

        Assert.False(registered);
    }

    [Theory]
    [InlineData("Ctrl+WheelUp")]
    [InlineData("Pause")]
    [InlineData("PrintScreen")]
    public void RegisterMicrophoneHolds_RejectsInputsWithoutUsableHoldState(string hotkey)
    {
        Assert.False(_service.RegisterMuteHotkeys("", "", "", hotkey, ""));
        Assert.Equal(HotkeyRegistrationOutcomeKind.Unsupported, _service.GetLastRegistrationOutcome(AppConstants.Hotkeys.PushToTalkHotkeyId).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnregisterHold_InvalidatesDelayedPressBeforeCancellationNotification(bool unregisterAll)
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null, dispatchCoordinator: null,
            keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        Assert.True(service.RegisterMuteHotkeys("", "", "", "F24", ""));
        Assert.True(host!.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out var binding));
        var held = Assert.IsType<HotkeyHeldInputState>(binding.HoldState);
        held.Press();
        Action delayed = held.CapturePressCallback();
        int presses = 0;
        service.OnMicrophoneHoldPressed += (_, _) => presses++;
        service.OnMicrophoneHoldCancelled += () =>
        {
            Assert.False(held.IsHeld());
            delayed();
        };
        if (unregisterAll) service.UnregisterAllHotkeys();
        else service.UnregisterHotkey(AppConstants.Hotkeys.PushToTalkHotkeyId);
        Assert.Equal(0, presses);
    }

    [Theory]
    [InlineData("Pause")]
    [InlineData("Scroll")]
    [InlineData("PrintScreen")]
    [InlineData("Insert")]
    [InlineData("NumLock")]
    public void RegisterOutputSwitchHotkey_AllowsStandaloneSpecialKeysAndDetectsDuplicates(string key)
    {
        Assert.True(_service.RegisterOutputSwitchHotkey(key));
        Assert.False(_service.RegisterInputSwitchHotkey(key));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("Home")]
    [InlineData("Delete")]
    [InlineData("MouseLeft")]
    public void RegisterOutputSwitchHotkey_ReturnsFalse_WhenHotkeyNeedsModifier(string key)
    {
        bool registered = _service.RegisterOutputSwitchHotkey(key);

        Assert.False(registered);
    }

    [Theory]
    [InlineData("Alt+Tab")]
    [InlineData("Ctrl+Esc")]
    [InlineData("Ctrl+Shift+Esc")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Win+R")]
    [InlineData("Win+Shift+S")]
    [InlineData("Win+Space")]
    [InlineData("Win+P")]
    [InlineData("Alt+F4")]
    [InlineData("Alt+Space")]
    [InlineData("Win+K")]
    [InlineData("Win+S")]
    [InlineData("Win+A")]
    [InlineData("Win+V")]
    [InlineData("Win+G")]
    [InlineData("Win+Left")]
    [InlineData("Win+Shift+Right")]
    [InlineData("Ctrl+Win+Down")]
    [InlineData("Win+Tab")]
    [InlineData("Ctrl+Win+Tab")]
    [InlineData("Win+Shift+Tab")]
    public void RegisterOutputSwitchHotkey_ReturnsFalse_WhenHotkeyUsesReservedWindowsShortcut(string hotkey)
    {
        bool registered = _service.RegisterOutputSwitchHotkey(hotkey);

        Assert.False(registered);
    }

    [Theory]
    [InlineData("Ctrl+Win+E")]
    [InlineData("Shift+Win+R")]
    [InlineData("Alt+Win+X")]
    [InlineData("Ctrl+Shift+Win+Tab")]
    public void RegisterOutputSwitchHotkey_ReturnsTrue_ForModifiedWinShortcutsOutsideReservedSet(string hotkey)
    {
        bool registered = _service.RegisterOutputSwitchHotkey(hotkey);

        Assert.True(registered);
    }

    [Fact]
    public void RegisterVolumeStepHotkeys_ReturnsFalse_WhenAnyHotkeyRegistrationFails()
    {
        bool registered = _service.RegisterVolumeStepHotkeys("Ctrl+Alt+1", "Ctrl+Alt+1", "Ctrl+Alt+2", "Ctrl+Alt+3");

        Assert.False(registered);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_ReturnsFalse_WhenComboAlreadyRegistered()
    {
        bool mainRegistered = _service.RegisterHotkey([Key.LeftCtrl, Key.LeftAlt], Key.H);
        bool outputRegistered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");

        Assert.True(mainRegistered);
        Assert.False(outputRegistered);
    }

    [Fact]
    public void RegisterOutputReverseSwitchHotkey_ReturnsFalse_WhenComboAlreadyRegistered()
    {
        bool outputRegistered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        bool reverseRegistered = _service.RegisterOutputReverseSwitchHotkey("Ctrl+Alt+H");

        Assert.True(outputRegistered);
        Assert.False(reverseRegistered);
    }

    [Fact]
    public void RegisterMediaHotkeys_ReturnsFalse_WhenAnyHotkeyRegistrationFails()
    {
        bool registered = _service.RegisterMediaHotkeys(null, "Ctrl+Alt+P", "Ctrl+Alt+P", "Ctrl+Alt+,", null);

        Assert.False(registered);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void RegisterMediaHotkeys_DoesNotAssignShortcutsWhenUnconfigured(string? hotkey)
    {
        Assert.True(_service.RegisterMediaHotkeys(hotkey, hotkey, hotkey, hotkey, seekForward: hotkey, seekBackward: hotkey));
        Assert.Empty(TestPrivateAccess.GetRegisteredHotkeys(_service));
    }

    [Fact]
    public void RegisterMediaHotkeys_UsesHookOnlyFallback_WhenOsRegistrationUnavailable()
    {
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterMediaHotkeys("F7", "F8", "F9", "F10", seekForward: "F11", seekBackward: "F12", cycleSeekStep: "F6");

        Assert.True(registered);
        List<(int Id, string Description)> hotkeys = TestPrivateAccess.GetRegisteredHotkeys(service);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaShowCurrentTrackId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaPlayPauseId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaNextTrackId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaPrevTrackId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaSeekForwardId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaSeekBackwardId);
        Assert.Contains(hotkeys, hotkey => hotkey.Id == AppConstants.Hotkeys.MediaCycleSeekStepId);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_ReturnsFalse_WhenOsRegistrationUnavailable_AndFallbackNotAllowed()
    {
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterOutputSwitchHotkey("F8");

        Assert.False(registered);
        Assert.Empty(TestPrivateAccess.GetRegisteredHotkeys(service));
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_LogsExternalConflictWithWin32Code_WithoutRawHotkeyText()
    {
        using var loggerScope = new TestLoggerScope("hotkey-external-conflict", "app.log");
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(service, "_logger", loggerScope.Logger);
        service.InitializeInfrastructure();

        bool registered = service.RegisterOutputSwitchHotkey("F8");

        Assert.False(registered);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.DoesNotContain("hotkey=F8", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Output Switch (F8)", logText, StringComparison.Ordinal);
        Assert.Contains("hotkey-register-conflict", logText, StringComparison.Ordinal);
        Assert.Contains("scope=external", logText, StringComparison.Ordinal);
        Assert.Contains("win32=1409", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterDynamicHotkey_UsesHookOnlyFallback_WhenOsRegistrationUnavailable()
    {
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterDynamicHotkey(10000, "F8", static () => { }, "Routine");

        Assert.True(registered);
        Assert.Contains(TestPrivateAccess.GetRegisteredHotkeys(service), hotkey => hotkey.Id == 10000);
    }

    [Fact]
    public void InitializeInfrastructure_CalledTwice_StartsKeyboardFallbackHostOnlyOnce_WhenFallbackHotkeysExist()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        Assert.True(service.RegisterDynamicHotkey(10020, "F8", static () => { }, "Fallback Test"));

        service.InitializeInfrastructure();
        service.InitializeInfrastructure();

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.Equal(1, host.StartCount);
    }

    [Fact]
    public async Task InitializeInfrastructure_ConcurrentCalls_StartKeyboardFallbackHostOnlyOnce_WhenFallbackHotkeysExist()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        Assert.True(service.RegisterDynamicHotkey(10021, "F8", static () => { }, "Fallback Test"));

        using var start = new ManualResetEventSlim(false);
        Task first = Task.Run(() =>
        {
            start.Wait();
            service.InitializeInfrastructure();
        }, TestContext.Current.CancellationToken);
        Task second = Task.Run(() =>
        {
            start.Wait();
            service.InitializeInfrastructure();
        }, TestContext.Current.CancellationToken);

        start.Set();
        await Task.WhenAll(first, second);

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.Equal(1, host.StartCount);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_AfterInitialize_RegistersThroughMessageHost()
    {
        IntPtr usedWindowHandle = IntPtr.Zero;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: (windowHandle, _, _, _) =>
            {
                usedWindowHandle = windowHandle;
                return new HotkeyOsRegistrationResult(Succeeded: true);
            },
            unregisterHotKeyInvoker: static (_, _) => { },
            setKeyboardHookInvoker: static () => (IntPtr)1,
            captureSession: new HotkeyCaptureSession(_ => false));

        service.InitializeInfrastructure();

        bool registered = service.RegisterOutputSwitchHotkey("F8");

        Assert.True(registered);
        Assert.NotEqual(IntPtr.Zero, usedWindowHandle);
        Assert.NotEqual((IntPtr)1234, usedWindowHandle);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_BeforeInitialize_ActivatesThroughMessageHostOnInitializeInfrastructure()
    {
        IntPtr usedWindowHandle = IntPtr.Zero;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: (windowHandle, _, _, _) =>
            {
                usedWindowHandle = windowHandle;
                return new HotkeyOsRegistrationResult(Succeeded: true);
            },
            unregisterHotKeyInvoker: static (_, _) => { },
            setKeyboardHookInvoker: static () => (IntPtr)1,
            captureSession: new HotkeyCaptureSession(_ => false));

        bool registered = service.RegisterOutputSwitchHotkey("F8");

        Assert.True(registered);
        Assert.Equal(IntPtr.Zero, usedWindowHandle);

        service.InitializeInfrastructure();

        Assert.NotEqual(IntPtr.Zero, usedWindowHandle);
        Assert.NotEqual((IntPtr)1234, usedWindowHandle);
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId).Kind);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_BeforeInitialize_UpdatesOutcomeWhenOsRegistrationFails()
    {
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));

        bool registered = service.RegisterOutputSwitchHotkey("F8");

        Assert.True(registered);
        Assert.Contains(TestPrivateAccess.GetRegisteredHotkeys(service), hotkey => hotkey.Id == AppConstants.Hotkeys.OutputSwitchHotkeyId);

        service.InitializeInfrastructure();

        Assert.Empty(TestPrivateAccess.GetRegisteredHotkeys(service));
        HotkeyRegistrationOutcome outcome = service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId);
        Assert.Equal(HotkeyRegistrationOutcomeKind.ExternalConflict, outcome.Kind);
        Assert.Equal(1409, outcome.Win32Error);
    }

    [Fact]
    public async Task RegisterHotkey_UsesKeyboardHostCompatibilityPath()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        var activation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnHotkeyPressed += () => activation.TrySetResult(true);

        Assert.True(service.RegisterHotkey([Key.LeftCtrl, Key.LeftAlt], Key.H));
        Assert.NotNull(messageHost);
        Assert.True(messageHost!.IsRunning);
        Assert.Equal(1, messageHost.RegisterCount);
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        _utcNowTicks += AppConstants.Timing.HotkeyDebounceTicks + TimeSpan.TicksPerMillisecond;
        Assert.True(host.Trigger(HotkeyMainInput.FromKeyboard(Key.H), HotkeyModifierMask.Ctrl | HotkeyModifierMask.Alt));
        await Task.Yield();

        await activation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void ParseHotkeyString_AcceptsSlashSymbolAlias()
    {
        var parsed = HotkeyParsingService.ParseHotkeyString("Ctrl+Alt+/");

        Assert.True(parsed.HasValue);
        Assert.Equal(Key.Oem2, parsed.Value.mainInput.Key);
        Assert.Contains(Key.LeftCtrl, parsed.Value.modifiers);
        Assert.Contains(Key.LeftAlt, parsed.Value.modifiers);
    }

    [Theory]
    [InlineData("Ctrl++", Key.OemPlus, "Ctrl++")]
    [InlineData("Ctrl + +", Key.OemPlus, "Ctrl++")]
    public void ParseHotkeyString_AcceptsLiteralPlusMainKey(string value, Key expectedKey, string expectedCanonical)
    {
        var parsed = HotkeyParsingService.ParseHotkeyString(value);

        Assert.True(parsed.HasValue);
        Assert.Equal(expectedKey, parsed.Value.mainInput.Key);
        Assert.Equal(expectedCanonical, HotkeyParsingService.BuildComboKey(parsed.Value.modifiers, parsed.Value.mainInput));
    }

    [Fact]
    public void ParseHotkeyString_AcceptsMouseAliases()
    {
        var parsed = HotkeyParsingService.ParseHotkeyString("Ctrl+Mouse4");

        Assert.True(parsed.HasValue);
        Assert.True(parsed.Value.mainInput.IsMouseInput);
        Assert.Contains(Key.LeftCtrl, parsed.Value.modifiers);
        Assert.Equal("Ctrl+MouseX1", HotkeyParsingService.BuildComboKey(parsed.Value.modifiers, parsed.Value.mainInput));
    }

    [Theory]
    [InlineData("Ctrl+WheelLeft", "Ctrl+WheelLeft")]
    [InlineData("Ctrl+ScrollRight", "Ctrl+WheelRight")]
    public void ParseHotkeyString_AcceptsHorizontalWheelAliases(string value, string expectedCanonical)
    {
        var parsed = HotkeyParsingService.ParseHotkeyString(value);

        Assert.True(parsed.HasValue);
        Assert.Equal(expectedCanonical, HotkeyParsingService.BuildComboKey(parsed.Value.modifiers, parsed.Value.mainInput));
    }

    [Fact]
    public void RegisterMediaKeyMainInput_UsesHookOnlySoSyntheticFallbackCanPassThrough()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? captureHost = null;
        Queue<Action> queued = [];
        List<Key> delivered = [];
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, queued.Enqueue),
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => captureHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        service.OnMediaPlayPausePressed += () => delivered.Add(Key.MediaPlayPause);
        service.OnMediaNextTrackPressed += () => delivered.Add(Key.MediaNextTrack);
        service.OnMediaPrevTrackPressed += () => delivered.Add(Key.MediaPreviousTrack);
        bool registered = service.RegisterMediaHotkeys(null, "MediaPlayPause", "MediaNextTrack", "MediaPreviousTrack");

        Assert.True(registered);
        Assert.NotNull(captureHost);
        Assert.True(captureHost!.IsRunning);
        Assert.NotNull(messageHost);
        Assert.Equal(0, messageHost!.RegisterCount);
        Assert.False(messageHost.IsRunning);

        Key[] keys = [Key.MediaPlayPause, Key.MediaNextTrack, Key.MediaPreviousTrack];
        foreach (var key in keys)
        {
            var input = HotkeyMainInput.FromKeyboard(key);
            Assert.False(captureHost.Trigger(input, HotkeyModifierMask.Alt));
            Assert.True(captureHost.Trigger(input, HotkeyModifierMask.None));
            _utcNowTicks += TimeSpan.TicksPerSecond;
            while (queued.TryDequeue(out var drain)) drain();
        }
        Assert.Equal(keys, delivered);
        Assert.True(service.RegisterMediaHotkeys(null, null, null, null));
        foreach (var key in keys)
            Assert.False(captureHost.Trigger(HotkeyMainInput.FromKeyboard(key), HotkeyModifierMask.None));
    }

    [Fact]
    public void RegisterDynamicHotkey_RegistersMouseHotkeyAsHookOnly()
    {
        bool registered = _service.RegisterDynamicHotkey(10002, "Ctrl+WheelUp", static () => { }, "Wheel Test");

        Assert.True(registered);
        Assert.Contains(TestPrivateAccess.GetRegisteredHotkeys(_service), hotkey => hotkey.Id == 10002);
    }

    [Fact]
    public void RegisterVolumeStepHotkeys_LogsMouseHookInstalled_WhenWheelHotkeysAreRegisteredAfterInitialization()
    {
        using var loggerScope = new TestLoggerScope(nameof(RegisterVolumeStepHotkeys_LogsMouseHookInstalled_WhenWheelHotkeysAreRegisteredAfterInitialization), "hotkey-mouse-hook-installed.log", LogLevel.Debug);
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            registerHotKeyInvoker: null,
            unregisterHotKeyInvoker: null,
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(service, "_logger", loggerScope.Logger);
        service.InitializeInfrastructure();

        bool registered = service.RegisterVolumeStepHotkeys("Alt+WheelUp", "Alt+WheelDown", null, null);

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.True(registered);
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.Contains("mouse-hook-installed | type=WH_MOUSE_LL reason=registered-mouse-hotkeys", logText, StringComparison.Ordinal);
        Assert.Contains("hotkey-register-success", logText, StringComparison.Ordinal);
        Assert.Contains("delivery=hook-only", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_DoesNotStartMouseHook()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => new FakeKeyboardHotkeyCaptureHost(dispatch),
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");

        Assert.True(registered);
        Assert.NotNull(messageHost);
        Assert.Equal(1, messageHost.RegisterCount);
        Assert.NotNull(host);
        Assert.False(host!.IsRunning);
        Assert.Equal(0, host.StartCount);
    }

    [Fact]
    public void UnregisterHotkey_ReleasesMouseHookWhenLastMouseHotkeyIsRemoved()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterDynamicHotkey(10003, "Ctrl+WheelUp", static () => { }, "Wheel Test");

        Assert.True(registered);
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        service.UnregisterHotkey(10003);

        Assert.False(host.IsRunning);
        Assert.Equal(1, host.StopCount);
        Assert.Empty(TestPrivateAccess.GetRegisteredHotkeys(service));
    }

    [Fact]
    public void UnregisterAllHotkeys_ReleasesMouseHookWhenLastMouseHotkeyIsRemoved()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterDynamicHotkey(10007, "Ctrl+WheelUp", static () => { }, "Wheel Test");

        Assert.True(registered);
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        service.UnregisterAllHotkeys();

        Assert.False(host.IsRunning);
        Assert.Equal(1, host.StopCount);
        Assert.Empty(TestPrivateAccess.GetRegisteredHotkeys(service));
    }

    [Fact]
    public void InitializeInfrastructure_DoesNotStartMouseHook_WhenNoMouseHotkeysAreRegistered()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));

        service.InitializeInfrastructure();

        Assert.NotNull(host);
        Assert.False(host!.IsRunning);
        Assert.Equal(0, host.StartCount);
    }

    [Fact]
    public void RegisterDynamicMouseHotkey_DefersHookStartUntilInitialization()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        bool registered = service.RegisterDynamicHotkey(10004, "Ctrl+WheelUp", static () => { }, "Wheel Test");

        Assert.True(registered);
        Assert.NotNull(host);
        Assert.False(host!.IsRunning);
        Assert.Equal(0, host.StartCount);
    }

    [Fact]
    public void RegisterDynamicMouseHotkey_StartsHookAfterInitialization()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        bool registered = service.RegisterDynamicHotkey(10009, "Ctrl+WheelUp", static () => { }, "Wheel Test");

        Assert.True(registered);
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.Equal(1, host.StartCount);
    }

    [Fact]
    public async Task MouseHotkeyHost_DispatchesWheelHotkeyAndPreservesConsumptionSemantics()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        int activationCount = 0;
        Assert.True(service.RegisterDynamicHotkey(10010, "Alt+WheelUp", () => Interlocked.Increment(ref activationCount), "Wheel Test"));

        Assert.NotNull(host);
        Assert.True(host!.Trigger(HotkeyMainInput.WheelUp, HotkeyModifierMask.Alt));
        Assert.False(host.Trigger(HotkeyMainInput.WheelUp, HotkeyModifierMask.None));

        await TestExecutionGuards.WaitUntilAsync(
            () => Volatile.Read(ref activationCount) == 1,
            "Mouse wheel hotkey callback did not complete within the allotted timeout.");
        Assert.Equal(1, activationCount);
    }

    [Fact]
    public async Task MouseHotkeyHost_UsesStableRegistrationOrder_ForSharedMainInput()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        int callbackCount = 0;
        Assert.True(service.RegisterDynamicHotkey(10011, "Ctrl+WheelUp", () => Interlocked.Increment(ref callbackCount), "First Wheel"));
        Assert.True(service.RegisterDynamicHotkey(10012, "Alt+WheelUp", () => Interlocked.Add(ref callbackCount, 10), "Second Wheel"));

        Assert.NotNull(host);
        Assert.True(host!.Trigger(HotkeyMainInput.WheelUp, HotkeyModifierMask.Ctrl));
        Assert.True(host.Trigger(HotkeyMainInput.WheelUp, HotkeyModifierMask.Alt));

        await TestExecutionGuards.WaitUntilAsync(
            () => Volatile.Read(ref callbackCount) == 11,
            "Mouse hotkey callbacks did not complete within the allotted timeout.");
        Assert.Equal(11, callbackCount);
    }

    [Theory]
    [InlineData("Ctrl+MouseX1", "Alt+MouseX2", 2)]
    [InlineData("Mouse4", "Mouse5", 0)]
    public async Task RegisteringAdditionalMouseHotkey_UpdatesRunningHostSnapshot(string first, string second, int modifiers)
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        int callbackCount = 0;
        Assert.True(service.RegisterDynamicHotkey(10014, first, () => Interlocked.Increment(ref callbackCount), "Mouse One"));
        Assert.True(service.RegisterDynamicHotkey(10015, second, () => Interlocked.Add(ref callbackCount, 10), "Mouse Two"));
        Assert.False(service.RegisterDynamicHotkey(10016, second, static () => { }, "Duplicate"));

        Assert.NotNull(host);
        Assert.True(host!.UpdateCount >= 1);
        Assert.False(host.Trigger(HotkeyMainInput.FromMouseButton(MouseButton.XButton2), HotkeyModifierMask.Ctrl));
        Assert.True(host.Trigger(HotkeyMainInput.FromMouseButton(MouseButton.XButton2), (HotkeyModifierMask)modifiers));

        await TestExecutionGuards.WaitUntilAsync(
            () => Volatile.Read(ref callbackCount) == 10,
            "Updated mouse host snapshot did not dispatch the new binding within the allotted timeout.");
        Assert.Equal(10, callbackCount);
        service.UnregisterHotkey(10015);
        Assert.False(host.Trigger(HotkeyMainInput.FromMouseButton(MouseButton.XButton2), (HotkeyModifierMask)modifiers));
    }

    [Fact]
    public void Dispose_StopsMouseHotkeyHost()
    {
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        Assert.True(service.RegisterDynamicHotkey(10013, "Ctrl+MouseX1", static () => { }, "Mouse Test"));

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        service.Dispose();

        Assert.True(host.Disposed);
        Assert.False(host.IsRunning);
        Assert.True(host.StopCount >= 1);
    }

    [Fact]
    public async Task RapidOutputSwitchHotkeyBurst_IsDebounced()
    {
        _service.InitializeInfrastructure();
        bool registered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        Assert.True(registered);

        int callbackCount = 0;
        var firstActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.OnOutputSwitchHotkeyPressed += () =>
        {
            int count = Interlocked.Increment(ref callbackCount);
            if (count == 1)
            {
                firstActivation.TrySetResult(true);
            }
            else if (count == 2)
            {
                secondActivation.TrySetResult(true);
            }
        };

        for (int i = 0; i < 100; i++)
        {
            Assert.True(_messageHost.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
        }

        await firstActivation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(1, callbackCount);

        _utcNowTicks += AppConstants.Timing.HotkeyDebounceTicks + TimeSpan.TicksPerMillisecond;
        Assert.True(_messageHost.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
        await secondActivation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(2, callbackCount);
    }

    [Fact]
    public async Task KeyboardHost_PreservesHybridGameCompatibility_WithoutDoubleDispatch()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        int callbackCount = 0;
        var firstActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondActivation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnOutputSwitchHotkeyPressed += () =>
        {
            int count = Interlocked.Increment(ref callbackCount);
            if (count == 1)
            {
                firstActivation.TrySetResult(true);
            }
            else if (count == 2)
            {
                secondActivation.TrySetResult(true);
            }
        };

        Assert.True(service.RegisterOutputSwitchHotkey("F8"));

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.True(host.Trigger(HotkeyMainInput.FromKeyboard(Key.F8), HotkeyModifierMask.None));
        Assert.NotNull(messageHost);
        Assert.True(messageHost!.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
        await Task.Yield();

        await firstActivation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await TestExecutionGuards.AssertDoesNotCompleteWithinAsync(
            secondActivation.Task,
            TimeSpan.FromMilliseconds(150),
            "Hybrid keyboard delivery unexpectedly dispatched a duplicate activation before debounce expiry.", TestContext.Current.CancellationToken);

        Assert.Equal(1, callbackCount);
        Assert.False(secondActivation.Task.IsCompleted);

        _utcNowTicks += AppConstants.Timing.HotkeyDebounceTicks + TimeSpan.TicksPerMillisecond;
        Assert.True(messageHost.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
        await Task.Yield();
        await secondActivation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(2, callbackCount);
    }

    [Fact]
    public async Task KeyboardFallbackHost_DispatchesRegisteredHotkey_WhenOsRegistrationUnavailable()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        var activation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(service.RegisterDynamicHotkey(10005, "F8", () => activation.TrySetResult(true), "Keyboard Cache Test"));

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);
        Assert.True(host.Trigger(HotkeyMainInput.FromKeyboard(Key.F8), HotkeyModifierMask.None));
        Assert.False(host.Trigger(HotkeyMainInput.FromKeyboard(Key.F8), HotkeyModifierMask.Ctrl));

        await activation.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void TryParseMouseHookInput_ReturnsLeftButtonWithoutPointerData()
    {
        bool parsed = LowLevelMouseHotkeyThreadHost.TryParseMouseHookInput(
            (IntPtr)0x0201,
            IntPtr.Zero,
            out HotkeyMainInput mainInput);

        Assert.True(parsed);
        Assert.Equal(HotkeyMainInput.FromMouseButton(MouseButton.Left), mainInput);
    }

    [Fact]
    public void MouseSnapshot_ReadsModifiersOnlyForAssignedInputs_OncePerMatchAttempt()
    {
        MouseHotkeySnapshot snapshot = MouseHotkeySnapshot.Create(
        [
            new(1, HotkeyMainInput.WheelUp, HotkeyModifierMask.Ctrl, null, "Ctrl wheel"),
            new(2, HotkeyMainInput.WheelUp, HotkeyModifierMask.Alt, null, "Alt wheel")
        ]);
        int modifierReads = 0;
        HotkeyModifierMask modifiers = HotkeyModifierMask.Alt;
        HotkeyModifierMask ReadModifiers()
        {
            modifierReads++;
            return modifiers;
        }

        Assert.False(snapshot.TryMatch(HotkeyMainInput.FromMouseButton(MouseButton.Left), ReadModifiers, out _));
        Assert.False(snapshot.TryMatch(HotkeyMainInput.WheelDown, ReadModifiers, out _));
        Assert.Equal(0, modifierReads);

        Assert.True(snapshot.TryMatch(HotkeyMainInput.WheelUp, ReadModifiers, out var binding));
        Assert.Equal(2, binding.Id);
        Assert.Equal(1, modifierReads);

        modifiers = HotkeyModifierMask.Alt | HotkeyModifierMask.Shift;
        Assert.False(snapshot.TryMatch(HotkeyMainInput.WheelUp, ReadModifiers, out _));
        Assert.Equal(2, modifierReads);
    }

    [Theory]
    [InlineData(120, "WheelRight")]
    [InlineData(-120, "WheelLeft")]
    public void TryParseMouseHookInput_ParsesHorizontalWheel(short delta, string expectedToken)
    {
        IntPtr hookData = Marshal.AllocHGlobal(32);
        try
        {
            for (int offset = 0; offset < 32; offset += sizeof(int))
            {
                Marshal.WriteInt32(hookData, offset, 0);
            }

            Marshal.WriteInt32(hookData, 8, unchecked((ushort)delta << 16));

            Assert.True(LowLevelMouseHotkeyThreadHost.TryParseMouseHookInput((IntPtr)0x020E, hookData, out HotkeyMainInput input));
            Assert.Equal(expectedToken, input.SerializationToken);
        }
        finally
        {
            Marshal.FreeHGlobal(hookData);
        }
    }

    [Fact]
    public void RegisterDynamicHotkey_ReturnsFalse_WhenComboAlreadyRegistered()
    {
        bool outputRegistered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        bool routineRegistered = _service.RegisterDynamicHotkey(10000, "Ctrl+Alt+H", () => { }, "Routine");

        Assert.True(outputRegistered);
        Assert.False(routineRegistered);
    }

    [Fact]
    public void RegisterMuteHotkeys_KeyboardPushToTalkAndHoldToMute_UseHookOnlyWithoutOsRegisterHotKey()
    {
        int osRegisterCalls = 0;
        FakeKeyboardHotkeyCaptureHost? hookHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: (_, _, _, _) =>
            {
                osRegisterCalls++;
                return new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409);
            },
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardCaptureHostFactory: dispatch => hookHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        // Even though OS RegisterHotKey always fails with ERROR_HOTKEY_ALREADY_REGISTERED (1409),
        // keyboard Push-to-Talk and Hold-to-Mute must register hook-only without calling RegisterHotKey.
        bool registered = service.RegisterMuteHotkeys(
            muteInput: "",
            muteOutput: "",
            deafen: "",
            pushToTalk: "F9",
            holdToMute: "F10");

        Assert.True(registered);
        Assert.Equal(0, osRegisterCalls);
        Assert.NotNull(hookHost);
        Assert.True(hookHost!.IsRunning);
    }

    [Fact]
    public void MessageHost_AfterDispose_DoesNotDispatchHotkey()
    {
        _service.InitializeInfrastructure();
        bool registered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        Assert.True(registered);

        int callbackCount = 0;
        _service.OnOutputSwitchHotkeyPressed += () => callbackCount++;

        _service.Dispose();
        Assert.False(_messageHost.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));

        Assert.Equal(0, callbackCount);
    }

    [Fact]
    public void Dispose_WithoutWindowHandle_ClearsRegistrationState()
    {
        bool registered = _service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        Assert.True(registered);
        Assert.NotEmpty(TestPrivateAccess.GetField<Dictionary<int, string>>(_service, "_registrationDeliveryById"));
        Assert.NotEqual(HotkeyRegistrationOutcomeKind.None, _service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId).Kind);

        _service.Dispose();

        Assert.Empty(TestPrivateAccess.GetField<Dictionary<int, string>>(_service, "_registrationDeliveryById"));
        Assert.Empty(TestPrivateAccess.GetField<Dictionary<int, HotkeyRegistrationOutcome>>(_service, "_registrationOutcomeById"));
        HotkeyDispatchCoordinator dispatchCoordinator = TestPrivateAccess.GetField<HotkeyDispatchCoordinator>(_service, "_dispatchCoordinator");
        Assert.Equal(0, dispatchCoordinator.DebounceTimestampCountForTests);
    }

    [Fact]
    public void RegisterOutputSwitchHotkey_RedactsHotkeyValues_InServiceAndDispatchLogs()
    {
        using var loggerScope = new TestLoggerScope(nameof(RegisterOutputSwitchHotkey_RedactsHotkeyValues_InServiceAndDispatchLogs), "hotkey-service-privacy.log");
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(service, "_logger", loggerScope.Logger);
        service.InitializeInfrastructure();

        bool registered = service.RegisterOutputSwitchHotkey("Ctrl+Alt+H");
        bool duplicateRegistered = service.RegisterOutputReverseSwitchHotkey("Ctrl+Alt+H");
        bool invalidRegistered = service.RegisterInputSwitchHotkey("Ctrl+NotARealKey");
        Assert.NotNull(messageHost);
        Assert.True(messageHost!.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.True(registered);
        Assert.False(duplicateRegistered);
        Assert.False(invalidRegistered);
        Assert.Contains("hotkey-register-success", logText, StringComparison.Ordinal);
        Assert.Contains("hotkey-register-skipped", logText, StringComparison.Ordinal);
        Assert.Contains("hotkey-register-failed", logText, StringComparison.Ordinal);
        Assert.Contains(AppConstants.Audio.LogEvents.Hotkey.Execute, logText, StringComparison.Ordinal);
        Assert.Contains("hotkey=len=10 hash=", logText, StringComparison.Ordinal);
        Assert.Contains($"{AppConstants.Audio.LogEvents.Hotkey.Execute} | id={AppConstants.Hotkeys.OutputSwitchHotkeyId} description=len=", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+Alt+H", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+NotARealKey", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void RegisterMediaHotkeys_LogsDegradedDeliverySummary_WhenFallbackIsUsed()
    {
        using var loggerScope = new TestLoggerScope(nameof(RegisterMediaHotkeys_LogsDegradedDeliverySummary_WhenFallbackIsUsed), "hotkey-media-fallback.log", LogLevel.Info);
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(service, "_logger", loggerScope.Logger);
        service.InitializeInfrastructure();

        bool registered = service.RegisterMediaHotkeys("F7", "F8", "F9", "F10");

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.True(registered);
        Assert.Contains("hotkey-register-group-delivery", logText, StringComparison.Ordinal);
        Assert.Contains("group=media", logText, StringComparison.Ordinal);
        Assert.Contains("hookOnlyFallback=4", logText, StringComparison.Ordinal);
        Assert.Contains("degraded=true", logText, StringComparison.Ordinal);
        Assert.Contains("hybrid=0", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void UnregisterHotkey_LogsMouseHookUninstalled_WithMouseSpecificEventName()
    {
        using var loggerScope = new TestLoggerScope(nameof(UnregisterHotkey_LogsMouseHookUninstalled_WithMouseSpecificEventName), "hotkey-mouse-uninstalled.log", LogLevel.Info);
        FakeMouseHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(loggerScope.Logger, () => _utcNowTicks),
            setKeyboardHookInvoker: static () => (IntPtr)1,
            mouseCaptureHostFactory: dispatch => host = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        TestPrivateAccess.SetField(service, "_logger", loggerScope.Logger);
        service.InitializeInfrastructure();

        Assert.True(service.RegisterDynamicHotkey(10016, "Ctrl+WheelUp", static () => { }, "Wheel Test"));
        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        service.UnregisterHotkey(10016);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains(AppConstants.Audio.LogEvents.Hotkey.MouseHookUninstalled, logText, StringComparison.Ordinal);
        Assert.DoesNotContain($"{AppConstants.Audio.LogEvents.Hotkey.KeyboardHookUninstalled} | type=WH_MOUSE_LL", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void UnregisterHotkey_ReleasesKeyboardFallbackHostWhenLastFallbackHotkeyIsRemoved()
    {
        FakeKeyboardHotkeyCaptureHost? host = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardCaptureHostFactory: dispatch => host = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        Assert.True(service.RegisterDynamicHotkey(10017, "F8", static () => { }, "Keyboard Test"));

        Assert.NotNull(host);
        Assert.True(host!.IsRunning);

        service.UnregisterHotkey(10017);

        Assert.False(host.IsRunning);
        Assert.Equal(1, host.StopCount);
    }

    [Fact]
    public void RegisterMediaHotkeys_FallbackOnly_DoesNotKeepMessageHostAlive()
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? keyboardHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch, () => new HotkeyOsRegistrationResult(Succeeded: false, ErrorCode: 1409)),
            keyboardCaptureHostFactory: dispatch => keyboardHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        bool registered = service.RegisterMediaHotkeys("F7", "F8", "F9", "F10");

        Assert.True(registered);
        Assert.NotNull(messageHost);
        Assert.False(messageHost!.IsRunning);
        Assert.True(messageHost.StartCount >= 1);
        Assert.True(messageHost.StopCount >= 1);
        Assert.NotNull(keyboardHost);
        Assert.True(keyboardHost!.IsRunning);
    }

    [Fact]
    public void RegisterDynamicHotkey_HybridToFallback_ReleasesMessageHost()
    {
        bool osRegistrationSucceeds = true;
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? keyboardHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: osRegistrationSucceeds, ErrorCode: osRegistrationSucceeds ? 0 : 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch, () => new HotkeyOsRegistrationResult(Succeeded: osRegistrationSucceeds, ErrorCode: osRegistrationSucceeds ? 0 : 1409)),
            keyboardCaptureHostFactory: dispatch => keyboardHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        Assert.True(service.RegisterDynamicHotkey(10030, "F8", static () => { }, "Lifecycle Test"));
        Assert.NotNull(messageHost);
        Assert.True(messageHost!.IsRunning);

        osRegistrationSucceeds = false;
        Assert.True(service.RegisterDynamicHotkey(10030, "F9", static () => { }, "Lifecycle Test"));

        Assert.False(messageHost.IsRunning);
        Assert.True(messageHost.StopCount >= 1);
        Assert.NotNull(keyboardHost);
        Assert.True(keyboardHost!.IsRunning);
    }

    [Fact]
    public void RegisterDynamicHotkey_FallbackToHybrid_StartsMessageHostAgain()
    {
        bool osRegistrationSucceeds = false;
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? keyboardHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks),
            registerHotKeyInvoker: (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: osRegistrationSucceeds, ErrorCode: osRegistrationSucceeds ? 0 : 1409),
            unregisterHotKeyInvoker: static (_, _) => { },
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch, () => new HotkeyOsRegistrationResult(Succeeded: osRegistrationSucceeds, ErrorCode: osRegistrationSucceeds ? 0 : 1409)),
            keyboardCaptureHostFactory: dispatch => keyboardHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        Assert.True(service.RegisterDynamicHotkey(10031, "F8", static () => { }, "Lifecycle Test"));
        Assert.NotNull(messageHost);
        Assert.False(messageHost!.IsRunning);
        int initialStartCount = messageHost.StartCount;

        osRegistrationSucceeds = true;
        Assert.True(service.RegisterDynamicHotkey(10031, "F9", static () => { }, "Lifecycle Test"));

        Assert.True(messageHost.IsRunning);
        Assert.True(messageHost.StartCount > initialStartCount);
        Assert.NotNull(keyboardHost);
        Assert.True(keyboardHost!.IsRunning);
    }

    public void Dispose()
    {
        _service.Dispose();
    }

    [Theory]
    [InlineData("message", false)]
    [InlineData("keyboard", false)]
    [InlineData("mouse", false)]
    [InlineData("message", true)]
    [InlineData("keyboard", true)]
    [InlineData("mouse", true)]
    public void QueuedHotkey_RemovedOrReplacedBeforeExecution_DoesNotRunOldAction(string route, bool replace)
    {
        var queued = new Queue<Action>();
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? keyboardHost = null;
        FakeMouseHotkeyCaptureHost? mouseHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, queued.Enqueue),
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboardHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            mouseCaptureHostFactory: dispatch => mouseHost = new FakeMouseHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        int oldCalls = 0;
        int newCalls = 0;
        string shortcut = route == "mouse" ? "Alt+WheelUp" : "Ctrl+Alt+K";
        Assert.True(service.RegisterDynamicHotkey(10100, shortcut, () => oldCalls++, "Old action"));
        Assert.True(route switch
        {
            "message" => messageHost!.Trigger(10100),
            "keyboard" => keyboardHost!.Trigger(HotkeyMainInput.FromKeyboard(Key.K), HotkeyModifierMask.Ctrl | HotkeyModifierMask.Alt),
            _ => mouseHost!.Trigger(HotkeyMainInput.WheelUp, HotkeyModifierMask.Alt),
        });
        Assert.Single(queued);

        service.UnregisterHotkey(10100);
        if (replace) Assert.True(service.RegisterDynamicHotkey(10100, shortcut, () => newCalls++, "New action"));
        queued.Dequeue()();

        Assert.Equal(0, oldCalls);
        Assert.Equal(0, newCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowShortcut_UsesOsDeliveryAndRetainsHookDeliveryAfterRebinding(bool picker)
    {
        FakeKeyboardHotkeyMessageHost? messageHost = null;
        FakeKeyboardHotkeyCaptureHost? keyboardHost = null;
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, action => action()),
            keyboardMessageHostFactory: dispatch => messageHost = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboardHost = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        int calls = 0;
        if (picker) service.OnQuickDevicePickerPressed += () => calls++;
        else service.OnToggleAppVisibilityHotkeyPressed += () => calls++;
        Func<string, bool> register = picker ? service.RegisterQuickDevicePickerHotkey : service.RegisterToggleAppVisibilityHotkey;
        int id = picker ? AppConstants.Hotkeys.QuickDevicePickerHotkeyId : AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId;

        Assert.True(register("Ctrl+Alt+H"));
        Assert.False(keyboardHost!.Trigger(HotkeyMainInput.FromKeyboard(Key.H), HotkeyModifierMask.Ctrl | HotkeyModifierMask.Alt));
        Assert.True(messageHost!.Trigger(id));
        Assert.Equal(1, calls);

        Assert.True(register("MediaPlayPause"));
        _utcNowTicks += TimeSpan.TicksPerSecond;
        Assert.False(messageHost.Trigger(id));
        Assert.True(keyboardHost.Trigger(HotkeyMainInput.FromKeyboard(Key.MediaPlayPause), HotkeyModifierMask.None));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(AppConstants.Hotkeys.ToggleAppVisibilityHotkeyId)]
    [InlineData(AppConstants.Hotkeys.QuickDevicePickerHotkeyId)]
    [InlineData(AppConstants.Hotkeys.VolumeMixerHotkeyId)]
    public void WindowShortcut_PrefersNativeAndIgnoresLateDeliveryOfTheSamePress(int id)
    {
        const nint foreground = 123;
        FakeKeyboardHotkeyMessageHost? messages = null;
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        var waitForNative = new Queue<Action>();
        var calls = new List<nint>();
        using var service = new HotkeyService(null,
            new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, action => action()),
            keyboardMessageHostFactory: dispatch => messages = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false), scheduleWindowFallback: waitForNative.Enqueue,
            getForegroundWindow: () => foreground);
        service.InitializeInfrastructure();
        Assert.True(service.RegisterDynamicHotkey(id, "Ctrl+F24", () => calls.Add(service.WindowShortcutFallbackForeground), "Window"));
        var input = HotkeyMainInput.FromKeyboard(Key.F24);
        uint firstPress = unchecked((uint)Environment.TickCount - 600);
        uint secondPress = unchecked(firstPress + 110);
        Assert.False(keyboard!.Trigger(input, HotkeyModifierMask.Ctrl, firstPress, foreground));
        Assert.Empty(calls);
        Assert.True(messages!.Trigger(id, unchecked(firstPress + 10)));
        waitForNative.Dequeue()();
        Assert.Equal([(nint)0], calls);
        keyboard.Release(input, HotkeyModifierMask.Ctrl, firstPress, unchecked(firstPress + 50));

        _utcNowTicks += TimeSpan.TicksPerSecond;
        Assert.False(keyboard.Trigger(input, HotkeyModifierMask.Ctrl, secondPress, foreground));
        waitForNative.Dequeue()();
        Assert.Equal([(nint)0, foreground], calls);

        keyboard.Release(input, HotkeyModifierMask.Ctrl, secondPress, unchecked(secondPress + 160));
        uint thirdPress = unchecked(secondPress + 165);
        keyboard.Trigger(input, HotkeyModifierMask.Ctrl, thirdPress, foreground);
        _utcNowTicks += TimeSpan.TicksPerSecond;
        Assert.True(messages.Trigger(id, unchecked(secondPress + 155)));
        Assert.Equal([(nint)0, foreground], calls);
        Assert.True(messages.Trigger(id, unchecked(thirdPress + 5)));
        waitForNative.Dequeue()();
        Assert.Equal([(nint)0, foreground, (nint)0], calls);
        Assert.True(messages.Trigger(id, unchecked(secondPress + 250)));
        Assert.Equal([(nint)0, foreground, (nint)0, (nint)0], calls);
        Assert.Empty(waitForNative);
    }

    [Theory]
    [InlineData(30, false, 1)]
    [InlineData(110, false, 2)]
    [InlineData(110, true, 2)]
    public void WindowShortcut_DebouncesByPressTimeAcrossBothDeliveryPaths(uint pressGapMs, bool nativeFirst, int expectedCalls)
    {
        const int id = AppConstants.Hotkeys.QuickDevicePickerHotkeyId;
        const nint foreground = 123;
        FakeKeyboardHotkeyMessageHost? messages = null;
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        var waitForNative = new Queue<Action>();
        int calls = 0;
        using var service = new HotkeyService(null,
            new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, action => action()),
            keyboardMessageHostFactory: dispatch => messages = new(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false), scheduleWindowFallback: waitForNative.Enqueue,
            getForegroundWindow: () => foreground);
        service.InitializeInfrastructure();
        Assert.True(service.RegisterDynamicHotkey(id, "Ctrl+F24", () => calls++, "Window"));
        var input = HotkeyMainInput.FromKeyboard(Key.F24);
        uint first = unchecked((uint)Environment.TickCount - 500);
        uint second = unchecked(first + pressGapMs);
        keyboard!.Trigger(input, HotkeyModifierMask.Ctrl, first, foreground);
        keyboard.Release(input, HotkeyModifierMask.Ctrl, first, unchecked(first + 15));
        keyboard.Trigger(input, HotkeyModifierMask.Ctrl, second, foreground);
        var fallback = waitForNative.Dequeue();
        if (nativeFirst) messages!.Trigger(id, unchecked(second + 5)); else fallback();
        _utcNowTicks += 10 * TimeSpan.TicksPerMillisecond;
        if (nativeFirst) fallback(); else messages!.Trigger(id, unchecked(second + 5));
        waitForNative.Dequeue()();
        Assert.Equal(expectedCalls, calls);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("queued-focus")]
    [InlineData("capture")]
    [InlineData("rebind")]
    [InlineData("dispose")]
    public void WindowShortcut_DiscardsDeferredFallbackWhenInputContextChanges(string change)
    {
        nint foreground = 123;
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        var waitForNative = new Queue<Action>();
        var queued = new Queue<Action>();
        var capture = new HotkeyCaptureSession(_ => false);
        using var service = new HotkeyService(null,
            new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, queued.Enqueue),
            keyboardMessageHostFactory: dispatch => new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: capture, scheduleWindowFallback: waitForNative.Enqueue, getForegroundWindow: () => foreground);
        service.InitializeInfrastructure();
        const int id = AppConstants.Hotkeys.QuickDevicePickerHotkeyId;
        int calls = 0;
        Assert.True(service.RegisterDynamicHotkey(id, "Ctrl+F24", () => calls++, "Window"));
        Assert.False(keyboard!.Trigger(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.Ctrl, foreground: foreground));
        var fallback = waitForNative.Dequeue();

        switch (change)
        {
            case "focus": foreground++; break;
            case "queued-focus": fallback(); foreground++; Assert.Single(queued)(); break;
            case "capture": using (capture.Acquire()) { } break;
            case "rebind": Assert.True(service.RegisterDynamicHotkey(id, "Ctrl+F23", () => calls++, "Window")); break;
            case "dispose": service.Dispose(); break;
        }
        if (change != "queued-focus") { fallback(); Assert.Empty(queued); }
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Registration_DoesNotBlockMessageThreadDeliveringAnExistingHotkey()
    {
        FakeKeyboardHotkeyMessageHost? messages = null;
        bool deliverDuringRegistration = false;
        var queued = new List<Action>();
        using var service = new HotkeyService(null,
            new HotkeyDispatchCoordinator(Logger.Instance, () => _utcNowTicks, queued.Add),
            keyboardMessageHostFactory: dispatch => messages = new FakeKeyboardHotkeyMessageHost(dispatch, () =>
            {
                if (!deliverDuringRegistration) return new(true);
                Task delivery = Task.Run(() => messages!.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
                return new(delivery.Wait(TimeSpan.FromSeconds(5)), 1460);
            }),
            keyboardCaptureHostFactory: dispatch => new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();
        int calls = 0;
        service.OnOutputSwitchHotkeyPressed += () => calls++;
        Assert.True(service.RegisterOutputSwitchHotkey("F23"));

        deliverDuringRegistration = true;
        Assert.True(service.RegisterInputSwitchHotkey("F22"));
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered,
            service.GetLastRegistrationOutcome(AppConstants.Hotkeys.InputSwitchHotkeyId).Kind);
        Assert.Single(queued)();
        Assert.Equal(1, calls);

        deliverDuringRegistration = false;
        _utcNowTicks += TimeSpan.TicksPerSecond;
        queued.Clear();
        Assert.True(messages!.Trigger(AppConstants.Hotkeys.OutputSwitchHotkeyId));
        service.UnregisterHotkey(AppConstants.Hotkeys.OutputSwitchHotkeyId);
        Assert.Single(queued)();
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(AppConstants.Hotkeys.OutputVolumeUpHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.OutputVolumeDownHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.InputVolumeUpHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.InputVolumeDownHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.ForegroundVolumeUpHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.ForegroundVolumeDownHotkeyId, true)]
    [InlineData(AppConstants.Hotkeys.MediaSeekForwardId, true)]
    [InlineData(AppConstants.Hotkeys.MediaSeekBackwardId, true)]
    [InlineData(AppConstants.Hotkeys.MediaCycleSeekStepId, false)]
    [InlineData(AppConstants.Hotkeys.MediaPlayPauseId, false)]
    [InlineData(AppConstants.Hotkeys.MediaNextTrackId, false)]
    [InlineData(AppConstants.Hotkeys.MediaPrevTrackId, false)]
    [InlineData(AppConstants.Hotkeys.MuteInputId, false)]
    [InlineData(AppConstants.Hotkeys.OutputSwitchHotkeyId, false)]
    [InlineData(10100, false)]
    public void KeyboardRepeatPolicy_IsConsistentAcrossHookAndOsRegistration(int id, bool allowRepeat)
    {
        FakeKeyboardHotkeyMessageHost? messages = null;
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        using var service = new HotkeyService(null, null,
            keyboardMessageHostFactory: dispatch => messages = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        Assert.True(service.RegisterDynamicHotkey(id, "F24", static () => { }, "Action"));
        Assert.True(keyboard!.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out var binding));
        Assert.Equal(allowRepeat, binding.AllowRepeat);
        Assert.Equal(!allowRepeat, (messages!.LastRegisteredModifiers & 0x4000) != 0);
    }

    [Fact]
    public void BeginRegistrationBatch_CoalescesSnapshotRebuildsAndPreventsHostChurn()
    {
        FakeKeyboardHotkeyMessageHost? messages = null;
        FakeKeyboardHotkeyCaptureHost? keyboard = null;
        using var service = new HotkeyService(null, null,
            keyboardMessageHostFactory: dispatch => messages = new FakeKeyboardHotkeyMessageHost(dispatch),
            keyboardCaptureHostFactory: dispatch => keyboard = new FakeKeyboardHotkeyCaptureHost(dispatch),
            captureSession: new HotkeyCaptureSession(_ => false));
        service.InitializeInfrastructure();

        using (service.BeginRegistrationBatch())
        {
            Assert.True(service.RegisterOutputSwitchHotkey("F20"));
            Assert.True(service.RegisterInputSwitchHotkey("F21"));
            Assert.True(service.RegisterShowAudioStatusHotkey("F22"));
            Assert.True(service.RegisterQuickDevicePickerHotkey("F23"));

            Assert.Equal(1, keyboard!.StartCount);
            Assert.Equal(0, keyboard.UpdateCount);
        }

        Assert.Equal(1, keyboard!.StartCount);
        Assert.Equal(1, keyboard.UpdateCount);
        Assert.Equal(1, messages!.StartCount);
        Assert.Equal(0, messages.StopCount);
        Assert.True(keyboard.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F23), HotkeyModifierMask.None, out _));

        // Replacing all bindings inside a batch must not stop and restart the hook/message host threads.
        using (service.BeginRegistrationBatch())
        {
            service.UnregisterAllHotkeys();
            Assert.True(service.RegisterOutputSwitchHotkey("F24"));
        }

        Assert.Equal(1, keyboard.StartCount);
        Assert.Equal(0, keyboard.StopCount);
        Assert.Equal(2, keyboard.UpdateCount);
        Assert.Equal(1, messages.StartCount);
        Assert.Equal(0, messages.StopCount);
        Assert.True(keyboard.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F24), HotkeyModifierMask.None, out _));
        Assert.False(keyboard.Snapshot.TryMatch(HotkeyMainInput.FromKeyboard(Key.F20), HotkeyModifierMask.None, out _));
    }

    private sealed class FakeKeyboardHotkeyMessageHost(Action<int, KeyboardHotkeyEvent> dispatchHotkeyId, Func<HotkeyOsRegistrationResult>? registerResultProvider = null) : IKeyboardHotkeyMessageHost
    {
        private readonly Action<int, KeyboardHotkeyEvent> _dispatchHotkeyId = dispatchHotkeyId;
        private readonly Func<HotkeyOsRegistrationResult> _registerResultProvider = registerResultProvider ?? (() => new HotkeyOsRegistrationResult(Succeeded: true));
        private readonly HashSet<int> _registeredHotkeyIds = [];

        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int RegisterCount { get; private set; }
        public int UnregisterCount { get; private set; }
        public uint LastRegisteredModifiers { get; private set; }
        public bool IsRunning { get; private set; }

        public bool TryStart()
        {
            if (IsRunning)
            {
                return true;
            }

            StartCount++;
            IsRunning = true;
            return true;
        }

        public HotkeyOsRegistrationResult RegisterHotkey(int id, uint fsModifiers, uint vk)
        {
            RegisterCount++;
            LastRegisteredModifiers = fsModifiers;
            HotkeyOsRegistrationResult result = _registerResultProvider();
            if (result.Succeeded)
            {
                _registeredHotkeyIds.Add(id);
            }

            return result;
        }

        public void UnregisterHotkey(int id)
        {
            UnregisterCount++;
            _registeredHotkeyIds.Remove(id);
        }

        public void Stop()
        {
            if (!IsRunning)
            {
                _registeredHotkeyIds.Clear();
                return;
            }

            StopCount++;
            IsRunning = false;
            _registeredHotkeyIds.Clear();
        }

        public void Dispose()
        {
            Stop();
        }

        public bool Trigger(int id, uint? messageTime = null)
        {
            if (!_registeredHotkeyIds.Contains(id))
            {
                return false;
            }

            _dispatchHotkeyId(id, new(Stopwatch.GetTimestamp(), messageTime ?? unchecked((uint)Environment.TickCount)));
            return true;
        }
    }

    private sealed class FakeMouseHotkeyCaptureHost(Action<MouseHotkeyBindingSnapshot, long> dispatchMatch) : IMouseHotkeyCaptureHost
    {
        private readonly Action<MouseHotkeyBindingSnapshot, long> _dispatchMatch = dispatchMatch;

        public MouseHotkeySnapshot Snapshot { get; private set; } = MouseHotkeySnapshot.Empty;
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int UpdateCount { get; private set; }
        public bool Disposed { get; private set; }

        public bool IsRunning { get; private set; }

        public bool TryStart(MouseHotkeySnapshot snapshot)
        {
            Snapshot = snapshot;
            StartCount++;
            IsRunning = true;
            return true;
        }

        public void UpdateSnapshot(MouseHotkeySnapshot snapshot)
        {
            Snapshot = snapshot;
            UpdateCount++;
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
            Snapshot = MouseHotkeySnapshot.Empty;
        }

        public void Dispose()
        {
            Disposed = true;
            Stop();
        }

        public bool Trigger(HotkeyMainInput mainInput, HotkeyModifierMask modifiers, int delta = 0, long? timestamp = null)
        {
            if (!Snapshot.TryMatch(mainInput, () => modifiers, out MouseHotkeyBindingSnapshot binding))
            {
                return false;
            }

            _dispatchMatch(binding with { WheelDelta = delta }, timestamp ?? Stopwatch.GetTimestamp());
            return true;
        }
    }

    private sealed class FakeKeyboardHotkeyCaptureHost(Action<KeyboardHotkeyBindingSnapshot, KeyboardHotkeyEvent> dispatchMatch) : IKeyboardHotkeyCaptureHost
    {
        private readonly Action<KeyboardHotkeyBindingSnapshot, KeyboardHotkeyEvent> _dispatchMatch = dispatchMatch;

        public KeyboardHotkeySnapshot Snapshot { get; private set; } = KeyboardHotkeySnapshot.Empty;
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int UpdateCount { get; private set; }
        public bool Disposed { get; private set; }

        public bool IsRunning { get; private set; }
        public bool CanStart { get; init; } = true;

        public bool TryStart(KeyboardHotkeySnapshot snapshot)
        {
            Snapshot = snapshot;
            StartCount++;
            IsRunning = CanStart;
            return IsRunning;
        }

        public void UpdateSnapshot(KeyboardHotkeySnapshot snapshot)
        {
            Snapshot = snapshot;
            UpdateCount++;
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
            Snapshot = KeyboardHotkeySnapshot.Empty;
        }

        public void Dispose()
        {
            Disposed = true;
            Stop();
        }

        public bool Trigger(HotkeyMainInput mainInput, HotkeyModifierMask modifiers, uint? messageTime = null, nint foreground = 0)
        {
            if (!Snapshot.TryMatch(mainInput, modifiers, out KeyboardHotkeyBindingSnapshot binding))
            {
                return false;
            }

            _dispatchMatch(binding, new(Stopwatch.GetTimestamp(), messageTime ?? unchecked((uint)Environment.TickCount), foreground));
            return !binding.UseOsDelivery;
        }

        public void Release(HotkeyMainInput mainInput, HotkeyModifierMask modifiers, uint pressTime, uint releaseTime)
        {
            Assert.True(Snapshot.TryMatch(mainInput, modifiers, out KeyboardHotkeyBindingSnapshot binding));
            _dispatchMatch(binding, new(0, releaseTime, ReleasedPressTime: pressTime));
        }
    }
}

