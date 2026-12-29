using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class GamepadChordTests
{
    private sealed class FakeGamepadReader(int slotCount = XInputGamepadReader.MaxUserCount) : IGamepadInputReader
    {
        public int SlotCount => Connected.Length;
        public bool[] Connected { get; } = new bool[slotCount];
        public GamepadButtons[] Buttons { get; } = new GamepadButtons[slotCount];
        public bool IsActive { get; private set; }
        public int ActivationCount { get; private set; }
        public int DeactivationCount { get; private set; }
        public int SubscriberCount { get; private set; }
        public event Action? StateChanged
        {
            add => SubscriberCount++;
            remove => SubscriberCount--;
        }

        public void SetActive(bool active)
        {
            if (IsActive == active) return;
            IsActive = active;
            if (active) ActivationCount++;
            else DeactivationCount++;
        }

        public bool TryReadButtons(int userIndex, out GamepadButtons buttons)
        {
            if (userIndex >= 0 && userIndex < Connected.Length && Connected[userIndex])
            {
                buttons = Buttons[userIndex];
                return true;
            }

            buttons = GamepadButtons.None;
            return false;
        }
    }

    [Theory]
    [InlineData("Gamepad:Back+RB", true, "Gamepad:Back+RB", "Gamepad: Back + RB")]
    [InlineData("gamepad:rb + select", true, "Gamepad:Back+RB", "Gamepad: Back + RB")]
    [InlineData("Gamepad:R2+Up+L1", true, "Gamepad:LB+RT+DPadUp", "Gamepad: LB + RT + DPadUp")]
    [InlineData("Gamepad:a+b+x+y", true, "Gamepad:A+B+X+Y", "Gamepad: A + B + X + Y")]
    [InlineData("Gamepad:Create+Cross+Touchpad", true, "Gamepad:Back+Touchpad+A", "Gamepad: Back + Touchpad + A")]
    [InlineData("Gamepad:MicMute", true, "Gamepad:Mute", "Gamepad: Mute")]
    [InlineData("Gamepad:PS+Options+Triangle+Circle", true, "Gamepad:Guide+Start+B+Y", "Gamepad: Guide + Start + B + Y")]
    [InlineData("Gamepad:Share+Square", true, "Gamepad:Back+X", "Gamepad: Back + X")]
    [InlineData("Gamepad:L4", true, "Gamepad:L4", "Gamepad: L4")]
    [InlineData("Gamepad:LeftPaddle+RightPaddle", true, "Gamepad:L4+R4", "Gamepad: L4 + R4")]
    [InlineData("Gamepad:FnL+FnR", true, "Gamepad:L5+R5", "Gamepad: L5 + R5")]
    [InlineData("Gamepad:BackLeft+RightPaddle2+RB", true, "Gamepad:L4+R5+RB", "Gamepad: L4 + R5 + RB")]
    [InlineData("Ctrl+Gamepad:A", false, "", "")]
    [InlineData("Gamepad:A+A", false, "", "")]
    [InlineData("Gamepad:A+B+X+Y+LB", false, "", "")]
    [InlineData("Gamepad:UnknownButton", false, "", "")]
    [InlineData("Gamepad:", false, "", "")]
    public void HotkeySyntaxAndFormatter_SupportUnifiedGamepadChords(string raw, bool expectedOk, string expectedCanonical, string expectedDisplay)
    {
        bool ok = HotkeySyntax.TryNormalize(raw, out string normalized, canonicalModifierOrder: true);

        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedCanonical, normalized);
            Assert.Equal(expectedDisplay, HotkeyDisplayFormatter.FormatSpaced(raw));
            Assert.Equal(expectedCanonical, HotkeyDisplayFormatter.FormatCompact(raw));

            var parsed = HotkeySyntax.Parse(raw);
            Assert.True(parsed.HasValue);
            Assert.Equal(HotkeyMainInputKind.Gamepad, parsed.Value.MainInput.Kind);
            Assert.Empty(parsed.Value.Modifiers);
            Assert.True(HotkeySyntax.IsHoldable(parsed.Value.MainInput));
        }
    }

    [Fact]
    public void XInputGamepadReader_TranslateRawState_MapsButtonsAndTriggerThreshold()
    {
        GamepadButtons belowThreshold = XInputGamepadReader.TranslateRawState(0x0020 | 0x0200, leftTrigger: 127, rightTrigger: 127);
        Assert.Equal(GamepadButtons.Back | GamepadButtons.RB, belowThreshold);

        GamepadButtons atThreshold = XInputGamepadReader.TranslateRawState(0x1000, leftTrigger: 128, rightTrigger: 255);
        Assert.Equal(GamepadButtons.A | GamepadButtons.LT | GamepadButtons.RT, atThreshold);
    }

    [Fact]
    public void HotkeyViewModel_LoadsFormatsAndAcceptsGamepadChordsWithoutStandaloneWarning()
    {
        var vm = new HotkeyViewModel { RequiresHeldInput = true };
        Assert.True(vm.LoadFromString("Gamepad:r1+select"));
        Assert.Equal("Gamepad:Back+RB", vm.ToHotkeyString());
        Assert.Equal("Gamepad: Back + RB", vm.DisplayText);
        Assert.Equal(HotkeyWarningKind.None, vm.WarningKind);
        Assert.False(vm.HasWarning);
    }

    [Fact]
    public void HotkeyService_StaysDormantForKeyboardOnlyAndActivatesGamepadPollingOnlyWhenBound()
    {
        var reader = new FakeGamepadReader();
        var captureSession = new HotkeyCaptureSession(static _ => false);
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: null,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: captureSession,
            gamepadInputReader: reader);
        service.InitializeInfrastructure();

        Assert.False(service.GamepadHostForTests.IsPollingActive);
        Assert.False(service.GamepadHostForTests.HasActiveBindings);

        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));
        Assert.True(service.GamepadHostForTests.IsPollingActive);
        Assert.True(service.GamepadHostForTests.HasActiveBindings);
        Assert.Equal(HotkeyRegistrationOutcomeKind.Registered, service.GetLastRegistrationOutcome(AppConstants.Hotkeys.OutputSwitchHotkeyId).Kind);

        Assert.True(service.RegisterOutputSwitchHotkey(string.Empty));
        Assert.False(service.GamepadHostForTests.IsPollingActive);
        Assert.False(service.GamepadHostForTests.HasActiveBindings);
    }

    [Fact]
    public void HotkeyService_DispatchesGamepadChordsWithLongestPrecedenceRepeatRoutineAndHold()
    {
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        using var time = new Helpers.ManualTimeProvider();
        var captureSession = new HotkeyCaptureSession(static _ => false);
        long ticks = 1_000_000_000;
        var dispatchCoordinator = new HotkeyDispatchCoordinator(
            AudioPilot.Logging.Logger.Instance,
            () => ticks += TimeSpan.TicksPerSecond,
            static work => work());

        int outputSwitchCount = 0;
        int deafenCount = 0;
        int volUpCount = 0;
        int routineCount = 0;
        bool? lastHoldMuted = null;
        Func<bool>? activeHeldCheck = null;
        int holdReleasedCount = 0;

        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: dispatchCoordinator,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: captureSession,
            gamepadInputReader: reader,
            gamepadTimeProvider: time);
        service.OnOutputSwitchHotkeyPressed += () => outputSwitchCount++;
        service.OnDeafenPressed += () => deafenCount++;
        service.OnOutputVolumeUpPressed += () => volUpCount++;
        service.OnMicrophoneHoldPressed += (muted, isHeld) =>
        {
            lastHoldMuted = muted;
            activeHeldCheck = isHeld;
        };
        service.OnMicrophoneHoldReleased += () => holdReleasedCount++;
        service.InitializeInfrastructure();

        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));
        Assert.True(service.RegisterMuteHotkeys(string.Empty, string.Empty, "Gamepad:Back+RB+A", "Gamepad:Back+LB", string.Empty));
        Assert.True(service.RegisterVolumeStepHotkeys("Gamepad:Back+DPadUp", string.Empty, string.Empty, string.Empty));
        Assert.True(service.RegisterDynamicHotkey(AppConstants.Hotkeys.RoutineHotkeyIdBase, "Gamepad:Back+X", () => routineCount++, "Couch Mode"));

        // Longest-chord precedence: Back+RB+A fires Deafen without firing Back+RB.
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB | GamepadButtons.A;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(1, deafenCount);
        Assert.Equal(0, outputSwitchCount);

        // Routine hotkey triggers on press edge.
        reader.Buttons[0] = GamepadButtons.None;
        service.GamepadHostForTests.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.X;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(1, routineCount);

        // Volume up repeats while held.
        reader.Buttons[0] = GamepadButtons.None;
        service.GamepadHostForTests.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.DPadUp;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(1, volUpCount);
        time.Advance(TimeSpan.FromMilliseconds(410));
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(2, volUpCount);
        time.Advance(TimeSpan.FromMilliseconds(125));
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(3, volUpCount);

        // Push-to-talk hold starts on press and releases on controller disconnect.
        reader.Buttons[0] = GamepadButtons.None;
        service.GamepadHostForTests.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(false, lastHoldMuted);
        Assert.NotNull(activeHeldCheck);
        Assert.True(activeHeldCheck!());

        reader.Connected[0] = false;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.False(activeHeldCheck());
        Assert.Equal(1, holdReleasedCount);
    }

    [Fact]
    public void FailedMidiSubscriptionLeavesWorkingGamepadCaptureAttached()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var capture = new HotkeyCaptureSession(static _ => false);
        var original = new FakeGamepadReader();
        using var current = new HotkeyService(null, null, captureSession: capture, gamepadInputReader: original,
            gamepadTimeProvider: clock);
        var replacement = new FakeGamepadReader();
        using var failing = new FailingMidiBackend();
        Assert.Throws<InvalidOperationException>(() => new HotkeyService(null, null, captureSession: capture,
            gamepadInputReader: replacement, gamepadTimeProvider: clock, midiInputBackend: failing));

        Assert.Equal(0, failing.SubscriberCount);
        Assert.Equal(0, replacement.SubscriberCount);
        capture.BeginGamepadCapture(static _ => { });
        try
        {
            Assert.True(original.IsActive);
            Assert.False(replacement.IsActive);
        }
        finally { capture.EndGamepadCapture(); }
    }

    [Fact]
    public void DisposingOldServiceCannotDetachReplacementCaptureHost()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var capture = new HotkeyCaptureSession(static _ => false);
        var oldReader = new FakeGamepadReader();
        var currentReader = new FakeGamepadReader();
        using var old = new HotkeyService(null, null, captureSession: capture, gamepadInputReader: oldReader,
            gamepadTimeProvider: clock);
        using var current = new HotkeyService(null, null, captureSession: capture, gamepadInputReader: currentReader,
            gamepadTimeProvider: clock);
        old.Dispose();
        old.Dispose();
        capture.BeginGamepadCapture(static _ => { });
        try
        {
            Assert.True(currentReader.IsActive);
            Assert.Equal(0, oldReader.SubscriberCount);
            Assert.Equal(1, currentReader.SubscriberCount);
        }
        finally { capture.EndGamepadCapture(); }
        current.Dispose();
        Assert.Equal(0, currentReader.SubscriberCount);
    }

    private sealed class FailingMidiBackend : IMidiInputBackend
    {
        public int SubscriberCount { get; private set; }
        public event Action<int, uint>? ShortMessageReceived
        {
            add => SubscriberCount++;
            remove => SubscriberCount--;
        }
        public event Action<int>? PortClosed
        {
            add => throw new InvalidOperationException("MIDI subscription failed");
            remove { }
        }
        public MidiInputState State => MidiInputState.Idle;
        public void SetActive(bool active) { }
        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() => default;
        public void Dispose() { }
    }

    [Fact]
    public void HotkeyCaptureSession_SuspendsGamepadDispatchAndCapturesChordsLive()
    {
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        var captureSession = new HotkeyCaptureSession(static _ => false);
        long ticks = 1_000_000_000;
        var dispatchCoordinator = new HotkeyDispatchCoordinator(
            AudioPilot.Logging.Logger.Instance,
            () => ticks += TimeSpan.TicksPerSecond,
            static work => work());
        int switchCount = 0;

        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: dispatchCoordinator,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: captureSession,
            gamepadInputReader: reader);
        service.OnOutputSwitchHotkeyPressed += () => switchCount++;
        service.InitializeInfrastructure();
        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));

        GamepadButtons? captured = null;
        var previews = new List<GamepadButtons>();
        using (captureSession.Acquire())
        {
            captureSession.BeginGamepadCapture(buttons => captured = buttons, previews.Add);
            reader.Buttons[0] = GamepadButtons.Back;
            service.GamepadHostForTests.PollOnceForTests();
            reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB;
            service.GamepadHostForTests.PollOnceForTests();
            Assert.Equal(0, switchCount);
            Assert.Null(captured);

            reader.Buttons[0] = GamepadButtons.None;
            service.GamepadHostForTests.PollOnceForTests();
            Assert.Equal(GamepadButtons.Back | GamepadButtons.RB, captured);
            Assert.Equal([GamepadButtons.Back, GamepadButtons.Back | GamepadButtons.RB], previews);
            Assert.Equal(0, switchCount);
            captureSession.EndGamepadCapture();
        }

        // Leaving capture while holding a bound chord must NOT spuriously fire on the next poll.
        using (captureSession.Acquire())
        {
            captureSession.BeginGamepadCapture(_ => { });
            reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB;
            service.GamepadHostForTests.PollOnceForTests();
            captureSession.EndGamepadCapture();
        }
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(0, switchCount);
    }

    [Fact]
    public void CaptureKeepsLargestSimultaneousChordOnFirstPadAndWaitsForOtherSlotsToRelease()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader(2);
        reader.Connected[0] = reader.Connected[1] = true;
        using var service = new GamepadChordService(reader, timeProvider: clock);
        List<GamepadButtons> captured = [];
        service.BeginCapture(captured.Add, continuous: true);

        reader.Buttons[1] = GamepadButtons.A;
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.B;
        reader.Buttons[1] |= GamepadButtons.LB;
        service.PollOnceForTests();
        reader.Buttons[1] = GamepadButtons.LB | GamepadButtons.X;
        service.PollOnceForTests();
        reader.Buttons[1] = GamepadButtons.None;
        service.PollOnceForTests();
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal([GamepadButtons.A | GamepadButtons.LB], captured);

        reader.Buttons[0] = GamepadButtons.B;
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal([GamepadButtons.A | GamepadButtons.LB, GamepadButtons.B], captured);
    }

    [Fact]
    public void CaptureRejectsOversizeChordsWithoutSavingTheFirstOrLastButtons()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        using var service = new GamepadChordService(reader, timeProvider: clock);
        List<GamepadButtons> captured = [];
        service.BeginCapture(captured.Add);
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        reader.Buttons[0] |= GamepadButtons.B | GamepadButtons.X | GamepadButtons.Y | GamepadButtons.RB;
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.RB;
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Empty(captured);
        reader.Buttons[0] = GamepadButtons.X;
        service.PollOnceForTests();
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal([GamepadButtons.X], captured);
    }

    [Fact]
    public void ValidationAndCliConfig_AcceptNormalizeAndDetectDuplicateGamepadHotkeys()
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, "output-switch-hotkey", "Gamepad:r1+select", out string? error));
        Assert.Null(error);
        Assert.True(CliConfigManager.TrySet(settings, "push-to-talk-hotkey", "Gamepad:Back+LB", out error));
        Assert.Null(error);
        Assert.False(CliConfigManager.TrySet(settings, "mute-input-hotkey", "Gamepad:NotAButton", out error));
        Assert.False(string.IsNullOrWhiteSpace(error));

        // Duplicate gamepad chord across global hotkey and routine blocks commit.
        settings.Routines.Items.Add(new AudioRoutine
        {
            Id = "r1",
            Name = "Couch Mode",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "TV",
            Hotkey = "Gamepad:Select+RB",
        });

        SettingsCommitValidationResult validation = SettingsCommitValidator.Validate(settings);
        Assert.True(validation.HasBlockingIssues);
        Assert.Contains(validation.BlockingMessages, static m => m.Contains("Duplicate hotkey", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(PlayStationHidReportParser.SonyVendorId, PlayStationHidReportParser.DualShock4V1ProductId, PlayStationControllerKind.DualShock4)]
    [InlineData(PlayStationHidReportParser.SonyVendorId, PlayStationHidReportParser.DualShock4V2ProductId, PlayStationControllerKind.DualShock4)]
    [InlineData(PlayStationHidReportParser.SonyVendorId, PlayStationHidReportParser.DualShock4UsbAdapterProductId, PlayStationControllerKind.DualShock4)]
    [InlineData(PlayStationHidReportParser.SonyVendorId, PlayStationHidReportParser.DualSenseProductId, PlayStationControllerKind.DualSense)]
    [InlineData(PlayStationHidReportParser.SonyVendorId, PlayStationHidReportParser.DualSenseEdgeProductId, PlayStationControllerKind.DualSenseEdge)]
    [InlineData(0x045Eu, 0x028Eu, PlayStationControllerKind.None)]
    [InlineData(PlayStationHidReportParser.SonyVendorId, 0x9999u, PlayStationControllerKind.None)]
    public void PlayStationHidReportParser_IdentifiesSupportedSonyControllers(uint vid, uint pid, PlayStationControllerKind expected)
    {
        Assert.Equal(expected, PlayStationHidReportParser.IdentifyController(vid, pid));
    }

    [Fact]
    public void PlayStationHidReportParser_DetectsBluetoothDevicePaths()
    {
        Assert.True(PlayStationHidReportParser.IsBluetoothDevicePath(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0002054c_PID&0ce6#9&1234"));
        Assert.True(PlayStationHidReportParser.IsBluetoothDevicePath(@"\\?\HID#BTHENUM\Dev_1234"));
        Assert.False(PlayStationHidReportParser.IsBluetoothDevicePath(@"\\?\HID#VID_054C&PID_0CE6&MI_03#7&1234"));
        Assert.False(PlayStationHidReportParser.IsBluetoothDevicePath(null));
    }

    [Fact]
    public void PlayStationHidReportParser_ParsesDualShock4UsbAndBluetoothReports()
    {
        // DS4 USB (0x01, 64 bytes): DPadUpRight (1), Cross (0x20), R1 (0x02), Share (0x10), Touchpad (0x02), counter bit 0x04 MUST NOT set Mute, L2 analog >= 128.
        byte[] usb = new byte[64];
        usb[0] = 0x01;
        usb[5] = 0x01 | 0x20;
        usb[6] = 0x02 | 0x10;
        usb[7] = 0x02 | 0x04;
        usb[8] = 128;
        usb[9] = 127;

        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualShock4, isBluetooth: false, usb, out GamepadButtons usbButtons));
        Assert.Equal(
            GamepadButtons.DPadUp | GamepadButtons.DPadRight | GamepadButtons.A | GamepadButtons.RB | GamepadButtons.Back | GamepadButtons.Touchpad | GamepadButtons.LT,
            usbButtons);

        // DS4 Bluetooth enhanced (0x11, 78 bytes): buttons at 7..9, triggers at 10..11.
        byte[] bt11 = new byte[78];
        bt11[0] = 0x11;
        bt11[7] = 0x04 | 0x80; // DPadDown + Triangle (Y)
        bt11[8] = 0x01 | 0x20 | 0x40; // L1 + Options + L3
        bt11[9] = 0x01 | 0x04; // PS Guide + counter bit 0x04 (ignored on DS4)
        bt11[10] = 0;
        bt11[11] = 200; // R2 analog

        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualShock4, isBluetooth: true, bt11, out GamepadButtons btButtons));
        Assert.Equal(
            GamepadButtons.DPadDown | GamepadButtons.Y | GamepadButtons.LB | GamepadButtons.Start | GamepadButtons.LS | GamepadButtons.Guide | GamepadButtons.RT,
            btButtons);
    }

    [Fact]
    public void PlayStationHidReportParser_ParsesDualSenseUsbBluetoothSimpleAndBluetoothEnhancedReports()
    {
        // DualSense USB (0x01, 64 bytes): triggers at 5..6, buttons at 8..10 including Mic Mute (0x04).
        byte[] usb = new byte[64];
        usb[0] = 0x01;
        usb[5] = 200; // L2
        usb[6] = 10;
        usb[8] = 0x08 | 0x40; // Neutral DPad (8) + Circle (B)
        usb[9] = 0x02 | 0x80; // R1 + R3
        usb[10] = 0x04; // DualSense Mic Mute

        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: false, usb, out GamepadButtons usbButtons));
        Assert.Equal(GamepadButtons.LT | GamepadButtons.B | GamepadButtons.RB | GamepadButtons.RS | GamepadButtons.Mute, usbButtons);

        // DualSense Bluetooth simple compatibility report (0x01, 10 bytes): buttons at 5..7, triggers at 8..9.
        // Byte 7 bits 2..7 are a 6-bit packet counter and MUST NOT falsely report Mute.
        byte[] btSimple = new byte[10];
        btSimple[0] = 0x01;
        btSimple[5] = 0x06 | 0x10; // DPadLeft + Square (X)
        btSimple[6] = 0x10 | 0x08; // Create (Back) + R2 digital
        btSimple[7] = 0x02 | 0xFC; // Touchpad + rolling counter bits
        btSimple[8] = 0;
        btSimple[9] = 0;

        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: true, btSimple, out GamepadButtons simpleButtons));
        Assert.Equal(GamepadButtons.DPadLeft | GamepadButtons.X | GamepadButtons.Back | GamepadButtons.RT | GamepadButtons.Touchpad, simpleButtons);
        Assert.False(simpleButtons.HasFlag(GamepadButtons.Mute));

        // DualSense Bluetooth enhanced report (0x31, 78 bytes): triggers at 6..7, buttons at 9..11 including Mic Mute.
        byte[] bt31 = new byte[78];
        bt31[0] = 0x31;
        bt31[6] = 0;
        bt31[7] = 255; // R2
        bt31[9] = 0x00 | 0x20; // DPadUp + Cross (A)
        bt31[10] = 0x01; // L1
        bt31[11] = 0x01 | 0x02 | 0x04; // Guide + Touchpad + Mic Mute

        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: true, bt31, out GamepadButtons enhancedButtons));
        Assert.Equal(
            GamepadButtons.RT | GamepadButtons.DPadUp | GamepadButtons.A | GamepadButtons.LB | GamepadButtons.Guide | GamepadButtons.Touchpad | GamepadButtons.Mute,
            enhancedButtons);

        // Truncated or unknown reports are cleanly rejected.
        Assert.False(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: true, new byte[9], out _));
        Assert.False(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: true, [0x99, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], out _));
    }

    [Fact]
    public void PlayStationHidReportParser_ParsesDualSenseEdgePaddlesAndFnButtons()
    {
        // DualSense Edge USB (0x01, 64 bytes): buttons[2] bits 4..7 map Fn1->L5, Fn2->R5, LeftPaddle->L4, RightPaddle->R4.
        byte[] usb = new byte[64];
        usb[0] = 0x01;
        usb[8] = 0x08; // Neutral DPad
        usb[10] = 0x04 | 0x10 | 0x20 | 0x40 | 0x80; // Mute + Fn1 + Fn2 + LeftPaddle + RightPaddle
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSenseEdge, isBluetooth: false, usb, out GamepadButtons edgeUsb));
        Assert.Equal(GamepadButtons.Mute | GamepadButtons.L4 | GamepadButtons.R4 | GamepadButtons.L5 | GamepadButtons.R5, edgeUsb);

        // Standard DualSense ignores Edge-only bits 4..7.
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: false, usb, out GamepadButtons standardUsb));
        Assert.Equal(GamepadButtons.Mute, standardUsb);

        // DualSense Edge Bluetooth enhanced (0x31, 78 bytes): buttons[2] at byte 11.
        byte[] bt31 = new byte[78];
        bt31[0] = 0x31;
        bt31[9] = 0x08; // Neutral DPad
        bt31[11] = 0x40 | 0x20; // LeftPaddle (L4) + Fn2 (R5)
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSenseEdge, isBluetooth: true, bt31, out GamepadButtons edgeBt31));
        Assert.Equal(GamepadButtons.L4 | GamepadButtons.R5, edgeBt31);

        // DualSense Edge Bluetooth simple compatibility report (0x01, 10 bytes): byte 7 bits 2..7 are rolling counter bits,
        // NOT Mute or Edge paddles.
        byte[] btSimple = new byte[10];
        btSimple[0] = 0x01;
        btSimple[5] = 0x08;
        btSimple[7] = 0x01 | 0xFC; // Guide + all upper counter bits set
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSenseEdge, isBluetooth: true, btSimple, out GamepadButtons edgeBtSimple));
        Assert.Equal(GamepadButtons.Guide, edgeBtSimple);
    }

    [Fact]
    public void GenericHidGamepadReportParser_ValidatesStructSizesXInputPathButtonMappingHatAndTriggers()
    {
        // Verify exact Windows SDK hidpi.h ABI struct sizes across x86, x64, and arm64.
        Assert.Equal(4, System.Runtime.InteropServices.Marshal.SizeOf<GenericHidGamepadReportParser.HidUsageAndPage>());
        Assert.Equal(64, System.Runtime.InteropServices.Marshal.SizeOf<GenericHidGamepadReportParser.HidpCaps>());
        Assert.Equal(72, System.Runtime.InteropServices.Marshal.SizeOf<GenericHidGamepadReportParser.HidpButtonCaps>());
        Assert.Equal(72, System.Runtime.InteropServices.Marshal.SizeOf<GenericHidGamepadReportParser.HidpValueCaps>());

        // XInput HID shadows (&IG_xx / #IG_xx) must be excluded so XInput controllers are not double-counted,
        // without false-matching unrelated substrings like CONFIG_01.
        Assert.True(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_045E&PID_028E&IG_00#7&1234"));
        Assert.True(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_3537&PID_1023&ig_00#7&5678"));
        Assert.False(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_3537&PID_0575&COL02#8&1234"));
        Assert.False(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_1234&PID_5678&CONFIG_01#8&1234"));
        Assert.False(GenericHidGamepadReportParser.IsXInputDevicePath(null));

        // Ranged value caps (e.g. adjacent Simulation Accelerator 0xC4 + Brake 0xC5) and report-ID filtering.
        var rangedTriggers = new GenericHidGamepadReportParser.HidpValueCaps
        {
            UsagePage = GenericHidGamepadReportParser.UsagePageSimulation,
            IsRange = 1,
            UsageMin = GenericHidGamepadReportParser.UsageSimulationAccelerator,
            UsageMax = GenericHidGamepadReportParser.UsageSimulationBrake,
        };
        Assert.True(GenericHidGamepadReportParser.ValueCapsMatchesUsage(in rangedTriggers, GenericHidGamepadReportParser.UsagePageSimulation, GenericHidGamepadReportParser.UsageSimulationAccelerator));
        Assert.True(GenericHidGamepadReportParser.ValueCapsMatchesUsage(in rangedTriggers, GenericHidGamepadReportParser.UsagePageSimulation, GenericHidGamepadReportParser.UsageSimulationBrake));
        Assert.False(GenericHidGamepadReportParser.ValueCapsMatchesUsage(in rangedTriggers, GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageHatSwitch));

        ulong reportMask = 0;
        bool hasUnmasked = false;
        GenericHidGamepadReportParser.RecordAllowedReportId(0x01, ref reportMask, ref hasUnmasked);
        var filteredDescriptor = new GenericHidGamepadDescriptor(8, true, false, 0, 0, 0, false, 0, 0, 0, false, 0, 0, 0, reportMask, hasUnmasked);
        Assert.True(filteredDescriptor.MatchesReportId(0x01));
        Assert.False(filteredDescriptor.MatchesReportId(0x02));
        Assert.False(GenericHidGamepadReportParser.TryParseReport([1, 2, 3, 4], filteredDescriptor, [0x02, 0, 0, 0, 0, 0, 0, 0], out _));

        // Standard HID button page (0x09) 1..18, Consumer (0x0C) Home/Back, and Generic Desktop (0x01) D-Pad usages.
        Assert.Equal(GamepadButtons.A, GenericHidGamepadReportParser.MapButtonUsage(0x09, 1));
        Assert.Equal(GamepadButtons.RT, GenericHidGamepadReportParser.MapButtonUsage(0x09, 8));
        Assert.Equal(GamepadButtons.Guide, GenericHidGamepadReportParser.MapButtonUsage(0x09, 13));
        Assert.Equal(GamepadButtons.Touchpad, GenericHidGamepadReportParser.MapButtonUsage(0x09, 14));
        Assert.Equal(GamepadButtons.L4, GenericHidGamepadReportParser.MapButtonUsage(0x09, 15));
        Assert.Equal(GamepadButtons.R4, GenericHidGamepadReportParser.MapButtonUsage(0x09, 16));
        Assert.Equal(GamepadButtons.L5, GenericHidGamepadReportParser.MapButtonUsage(0x09, 17));
        Assert.Equal(GamepadButtons.R5, GenericHidGamepadReportParser.MapButtonUsage(0x09, 18));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.MapButtonUsage(0x09, 19));
        Assert.Equal(GamepadButtons.Guide, GenericHidGamepadReportParser.MapButtonUsage(0x0C, 0x0223));
        Assert.Equal(GamepadButtons.Back, GenericHidGamepadReportParser.MapButtonUsage(0x0C, 0x0224));
        Assert.Equal(GamepadButtons.DPadUp, GenericHidGamepadReportParser.MapButtonUsage(0x01, 0x90));
        Assert.Equal(GamepadButtons.DPadLeft, GenericHidGamepadReportParser.MapButtonUsage(0x01, 0x93));

        // 8-way (0..7 and 1..8) and 4-way (0..3) Hat Switch decoding with null/out-of-range neutrality.
        Assert.Equal(GamepadButtons.DPadUp, GenericHidGamepadReportParser.DecodeHatSwitch(0, 0, 7));
        Assert.Equal(GamepadButtons.DPadUp | GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(1, 0, 7));
        Assert.Equal(GamepadButtons.DPadDown | GamepadButtons.DPadLeft, GenericHidGamepadReportParser.DecodeHatSwitch(6, 1, 8));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(8, 0, 7));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(0, 1, 8));
        Assert.Equal(GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(1, 0, 3));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(4, 0, 3));

        // Analog Simulation Brake/Accelerator trigger 50% threshold (unsigned and signed logical ranges).
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(127, 0, 255));
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(128, 0, 255));
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(0x80, -128, 127, bitSize: 8)); // -128 (resting)
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(0x00, -128, 127, bitSize: 8));  // 0 (50% travel)

        // Empty or invalid preparsed data / mismatched report lengths fail closed cleanly.
        Assert.False(GenericHidGamepadReportParser.TryInspectPreparsedData([], out _));
        Assert.False(GenericHidGamepadReportParser.TryInspectPreparsedData([1, 2, 3, 4], out _));
        var dummyDescriptor = new GenericHidGamepadDescriptor(8, true, false, 0, 0, 0, false, 0, 0, 0, false, 0, 0, 0);
        Assert.False(GenericHidGamepadReportParser.TryParseReport([], dummyDescriptor, new byte[8], out _));
        Assert.False(GenericHidGamepadReportParser.TryParseReport([1, 2, 3, 4], dummyDescriptor, new byte[7], out _));
    }

    [Theory]
    [InlineData(PlayStationControllerKind.DualShock4, false, 0x01, 5)]
    [InlineData(PlayStationControllerKind.DualShock4, true, 0x11, 7)]
    [InlineData(PlayStationControllerKind.DualSense, false, 0x01, 8)]
    [InlineData(PlayStationControllerKind.DualSense, true, 0x31, 9)]
    [InlineData(PlayStationControllerKind.DualSenseEdge, false, 0x01, 8)]
    [InlineData(PlayStationControllerKind.DualSenseEdge, true, 0x31, 9)]
    public void PlayStationHoldReleasesOnceAndRearmsAfterDisconnect(PlayStationControllerKind kind, bool bluetooth, int reportId, int offset)
    {
        byte[] report = new byte[bluetooth ? 78 : 64];
        report[0] = (byte)reportId;
        report[offset] = 0x08; // Neutral hat.
        Assert.True(PlayStationHidReportParser.TryParseReport(kind, bluetooth, report, out var idle));
        report[offset] |= 0x20; // Cross + R1.
        report[offset + 1] = 0x02;
        Assert.True(PlayStationHidReportParser.TryParseReport(kind, bluetooth, report, out var pressed));
        ReplayMicrophoneHold(idle, pressed);
    }

    [Fact]
    public void XInputAndGenericHidHoldsReleaseOnceAndRearmAfterDisconnect()
    {
        ReplayMicrophoneHold(XInputGamepadReader.TranslateRawState(0, 0, 0), XInputGamepadReader.TranslateRawState(0x1200, 0, 0));
        ReplayMicrophoneHold(GamepadButtons.None, GenericHidGamepadReportParser.MapButtonUsage(0x09, 1)
            | GenericHidGamepadReportParser.MapButtonUsage(0x09, 6));
    }

    private static void ReplayMicrophoneHold(GamepadButtons idle, GamepadButtons pressed)
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader(1);
        using var service = new GamepadChordService(reader, timeProvider: clock);
        int starts = 0, releases = 0;
        Func<bool>? held = null;
        service.MicrophoneHoldStarted += (_, probe) => { starts++; held = probe; };
        service.MicrophoneHoldReleased += () => releases++;
        service.UpdateBindings([new(1, GamepadButtons.A | GamepadButtons.RB, static () => { }, IsMicrophoneHold: true)]);
        for (int cycle = 1; cycle <= 4; cycle++)
        {
            reader.Connected[0] = true;
            reader.Buttons[0] = idle;
            service.PollOnceForTests();
            reader.Buttons[0] = pressed;
            service.PollOnceForTests();
            service.PollOnceForTests();
            Assert.Equal(cycle, starts);
            Assert.NotNull(held);
            Assert.True(held());
            if (cycle % 2 == 1) reader.Connected[0] = false;
            else reader.Buttons[0] = idle;
            service.PollOnceForTests();
            service.PollOnceForTests();
            Assert.False(held());
            Assert.Equal(cycle, releases);
        }
    }

    [Fact]
    public void CompositeGamepadInputReader_AndChordService_ManageActivationSlotsAndDeduplicateSimultaneousInputs()
    {
        var xinput = new FakeGamepadReader(4);
        var playstation = new FakeGamepadReader(4);
        using var composite = new CompositeGamepadInputReader(xinput, playstation);
        Assert.Equal(8, composite.SlotCount);

        using var service = new GamepadChordService(composite);
        Assert.False(xinput.IsActive);
        Assert.False(playstation.IsActive);

        int muteTriggers = 0;
        int switchTriggers = 0;
        int holdStarts = 0;
        service.MicrophoneHoldStarted += (_, _) => holdStarts++;
        service.UpdateBindings(
        [
            new GamepadHotkeyBinding(1, GamepadButtons.Mute, () => muteTriggers++),
            new GamepadHotkeyBinding(2, GamepadButtons.Back | GamepadButtons.RB, () => switchTriggers++),
            new GamepadHotkeyBinding(3, GamepadButtons.Back | GamepadButtons.LB, () => { }, IsMicrophoneHold: true),
        ]);

        // Activating bindings activates both backends.
        Assert.True(xinput.IsActive);
        Assert.True(playstation.IsActive);

        // PlayStation-only Mute button on PlayStation slot 0 (composite slot 4) triggers cleanly.
        playstation.Connected[0] = true;
        playstation.Buttons[0] = GamepadButtons.Mute;
        service.PollOnceForTests();
        Assert.Equal(1, muteTriggers);

        // Simultaneous press on BOTH XInput slot 0 and PlayStation slot 0 (e.g. DS4Windows without HidHide) fires once.
        xinput.Connected[0] = true;
        xinput.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB;
        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB;
        service.PollOnceForTests();
        Assert.Equal(1, switchTriggers);

        // Simultaneous microphone hold on both slots starts hold once.
        xinput.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        service.PollOnceForTests();
        Assert.Equal(1, holdStarts);

        // Clearing all bindings returns both backends to dormant.
        service.UpdateBindings([]);
        Assert.False(xinput.IsActive);
        Assert.False(playstation.IsActive);
        Assert.Equal(1, playstation.ActivationCount);
        Assert.Equal(1, playstation.DeactivationCount);
    }

    [Fact]
    public void PlayStationRawInputGamepadReader_ActivatesDeactivatesAndDisposesCleanly()
    {
        using var reader = new PlayStationRawInputGamepadReader();
        Assert.Equal(PlayStationRawInputGamepadReader.MaxDeviceCount, reader.SlotCount);

        // Dormant by default; out-of-range slots return false safely.
        Assert.False(reader.TryReadButtons(-1, out _));
        Assert.False(reader.TryReadButtons(PlayStationRawInputGamepadReader.MaxDeviceCount, out _));

        // Activate real Win32 Raw Input message-only window, probe slots, then deactivate cleanly.
        reader.SetActive(true);
        _ = reader.TryReadButtons(0, out _);
        reader.SetActive(false);
        Assert.False(reader.TryReadButtons(0, out _));
    }

    [Fact]
    public void PlayStationHidReportParser_EnforcesAnalogTriggerThresholdAndHandles78BytePaddedBtSimpleReport()
    {
        // Analog L2=12 with digital L2 bit set (1-2% hair-trigger travel) MUST NOT assert LT;
        // analog R2=0 with digital R2 bit set (digital-only pad) DOES assert RT.
        byte[] usb = new byte[64];
        usb[0] = 0x01;
        usb[5] = 12; // below threshold 128
        usb[6] = 0;  // digital-only fallback
        usb[8] = 0x08; // neutral DPad
        usb[9] = 0x04 | 0x08; // both digital L2 and R2 bits set
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: false, usb, out GamepadButtons triggerButtons));
        Assert.Equal(GamepadButtons.RT, triggerButtons);

        // Windows hidbth pads DualSense BT simple 0x01 report to 78 bytes. Even if isBluetooth is false,
        // length != 64 must select the simple BT layout so resting bytes never produce a phantom DPadUp.
        byte[] paddedBtSimple = new byte[78];
        paddedBtSimple[0] = 0x01;
        paddedBtSimple[5] = 0x08; // neutral DPad
        paddedBtSimple[8] = 0x00; // resting L2 analog (would look like DPadUp if misparsed as USB!)
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualSense, isBluetooth: false, paddedBtSimple, out GamepadButtons restingButtons));
        Assert.Equal(GamepadButtons.None, restingButtons);
    }

    [Fact]
    public void GamepadChordService_HandlesOnePollCrossSlotSkewSimultaneousHoldsContinuousCaptureAndReaderFaults()
    {
        var xinput = new FakeGamepadReader(4);
        var playstation = new FakeGamepadReader(4);
        using var composite = new CompositeGamepadInputReader(xinput, playstation);
        using var time = new Helpers.ManualTimeProvider();
        using var service = new GamepadChordService(composite, timeProvider: time);

        int volUpCount = 0;
        Func<bool>? pttHeld = null;
        Func<bool>? muteHeld = null;
        int holdReleaseCount = 0;
        service.MicrophoneHoldStarted += (muted, isHeld) =>
        {
            if (muted) muteHeld = isHeld;
            else pttHeld = isHeld;
        };
        service.MicrophoneHoldReleased += () => holdReleaseCount++;

        service.UpdateBindings(
        [
            new GamepadHotkeyBinding(1, GamepadButtons.Back | GamepadButtons.DPadUp, () => volUpCount++, AllowRepeat: true),
            new GamepadHotkeyBinding(2, GamepadButtons.Back | GamepadButtons.LB, () => { }, IsMicrophoneHold: true, HoldMutes: false),
            new GamepadHotkeyBinding(3, GamepadButtons.Mute, () => { }, IsMicrophoneHold: true, HoldMutes: true),
        ]);

        // 1-poll skew across XInput + PlayStation slots must NOT double-fire repeating volume or drop repeat when slot 0 releases early.
        xinput.Connected[0] = true;
        playstation.Connected[0] = true;
        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.DPadUp;
        service.PollOnceForTests();
        Assert.Equal(1, volUpCount);

        xinput.Buttons[0] = GamepadButtons.Back | GamepadButtons.DPadUp;
        service.PollOnceForTests();
        Assert.Equal(1, volUpCount);

        // Slot 0 releases before slot 4; repeat continues because PlayStation slot still holds.
        xinput.Buttons[0] = GamepadButtons.None;
        time.Advance(TimeSpan.FromMilliseconds(410));
        service.PollOnceForTests();
        Assert.Equal(2, volUpCount);

        // Simultaneous Push-to-Talk + Hold-to-Mute are tracked independently.
        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        service.PollOnceForTests();
        Assert.NotNull(pttHeld);
        Assert.True(pttHeld!());

        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB | GamepadButtons.Mute;
        service.PollOnceForTests();
        Assert.NotNull(muteHeld);
        Assert.True(pttHeld());
        Assert.True(muteHeld!());

        // Releasing Hold-to-Mute while keeping PTT pressed leaves PTT active.
        playstation.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        service.PollOnceForTests();
        Assert.True(pttHeld());
        Assert.False(muteHeld());
        Assert.Equal(1, holdReleaseCount);

        // Continuous capture waits for any already-held button to release, then keeps reader active across multiple commits without teardown/restart churn.
        service.UpdateBindings([]);
        int activationsBefore = playstation.ActivationCount;
        var captured = new List<GamepadButtons>();
        service.BeginCapture(captured.Add, continuous: true);
        Assert.Equal(activationsBefore + 1, playstation.ActivationCount);

        // Back+LB was still held when BeginCapture ran; releasing it must NOT commit a phantom chord.
        playstation.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Empty(captured);

        playstation.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        playstation.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        playstation.Buttons[0] = GamepadButtons.Mute;
        service.PollOnceForTests();
        playstation.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();

        Assert.Equal([GamepadButtons.A, GamepadButtons.Mute], captured);
        Assert.Equal(activationsBefore + 1, playstation.ActivationCount);
        Assert.True(service.IsPollingActive);
        service.EndCapture();
        Assert.False(service.IsPollingActive);
    }

    [Fact]
    public void GamepadChordService_ReaderExceptionDuringPollIsCaughtSafely()
    {
        var faultingReader = new FaultingGamepadReader();
        using var service = new GamepadChordService(faultingReader);
        service.UpdateBindings([new GamepadHotkeyBinding(1, GamepadButtons.A, () => { })]);
        service.PollOnceForTests();
        Assert.True(service.IsPollingActive);
    }

    [Fact]
    public void HotkeySyntax_RejectsKeyboardModifiersCombinedWithGamepadWithoutContradictoryWarning()
    {
        Assert.Null(HotkeySyntax.Parse("Ctrl+Gamepad:A"));
        var vm = new HotkeyViewModel();
        Assert.False(vm.LoadFromString("Ctrl+Gamepad:A"));
        Assert.Equal(HotkeyWarningKind.None, vm.WarningKind);
    }

    [Fact]
    public void GamepadChordService_UpdateBindingsPreservesActiveHoldAndUnregisterReRegisterRecovers()
    {
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        var captureSession = new HotkeyCaptureSession(static _ => false);
        long ticks = 1_000_000_000;
        var dispatchCoordinator = new HotkeyDispatchCoordinator(
            AudioPilot.Logging.Logger.Instance,
            () => ticks += TimeSpan.TicksPerSecond,
            static work => work());

        int switchCount = 0;
        Func<bool>? heldCheck = null;
        int holdReleaseCount = 0;

        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: dispatchCoordinator,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: captureSession,
            gamepadInputReader: reader);
        service.OnOutputSwitchHotkeyPressed += () => switchCount++;
        service.OnMicrophoneHoldPressed += (_, isHeld) => heldCheck = isHeld;
        service.OnMicrophoneHoldReleased += () => holdReleaseCount++;
        service.InitializeInfrastructure();

        Assert.True(service.RegisterMuteHotkeys(string.Empty, string.Empty, string.Empty, "Gamepad:Back+LB", string.Empty));
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.LB;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.NotNull(heldCheck);
        Assert.True(heldCheck!());

        // Updating an unrelated gamepad binding while PTT is held must NOT drop the active hold.
        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));
        service.GamepadHostForTests.PollOnceForTests();
        Assert.True(heldCheck());
        Assert.Equal(0, holdReleaseCount);

        // Sleep/resume lifecycle: UnregisterAllHotkeys() stops polling and re-registration restores dispatch.
        service.UnregisterAllHotkeys();
        Assert.False(service.GamepadHostForTests.IsPollingActive);
        Assert.False(reader.IsActive);

        reader.Buttons[0] = GamepadButtons.None;
        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));
        Assert.True(service.GamepadHostForTests.IsPollingActive);
        Assert.True(reader.IsActive);

        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB;
        service.GamepadHostForTests.PollOnceForTests();
        Assert.Equal(1, switchCount);

        // RefreshDisplayText (language switch) preserves canonical gamepad display formatting.
        var vm = new HotkeyViewModel();
        Assert.True(vm.LoadFromString("Gamepad:Back+RB"));
        vm.RefreshDisplayText();
        Assert.Equal("Gamepad: Back + RB", vm.DisplayText);
    }

    [Fact]
    public void XInputGuideBit_AndDs4WirelessAdapterDisconnect_AreHandledAccurately()
    {
        // XInputGetStateEx exposes Guide button on bit 0x0400.
        Assert.Equal(GamepadButtons.Guide | GamepadButtons.RB, XInputGamepadReader.TranslateRawState(0x0400 | 0x0200, 0, 0));

        // Official Sony DS4 USB Wireless Adaptor (0x0BA0): zeroed idle report or byte[31] & 0x04 means disconnected (must NOT decode DPadUp).
        byte[] idleZero = new byte[64];
        idleZero[0] = 0x01;
        Assert.True(PlayStationHidReportParser.IsDualShock4WirelessAdapterDisconnected(idleZero));
        Assert.False(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualShock4, isBluetooth: false, idleZero, out _, isWirelessAdapter: true));

        byte[] flaggedDisconnected = new byte[64];
        flaggedDisconnected[0] = 0x01;
        flaggedDisconnected[5] = 0x08 | 0x20;
        flaggedDisconnected[31] = 0x04;
        Assert.True(PlayStationHidReportParser.IsDualShock4WirelessAdapterDisconnected(flaggedDisconnected));
        Assert.False(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualShock4, isBluetooth: false, flaggedDisconnected, out _, isWirelessAdapter: true));

        // Active wireless adapter report (byte[31] & 0x04 == 0, non-zero payload) parses normally.
        byte[] activeReport = new byte[64];
        activeReport[0] = 0x01;
        activeReport[5] = 0x08 | 0x20; // Neutral DPad + Cross (A)
        Assert.False(PlayStationHidReportParser.IsDualShock4WirelessAdapterDisconnected(activeReport));
        Assert.True(PlayStationHidReportParser.TryParseReport(PlayStationControllerKind.DualShock4, isBluetooth: false, activeReport, out GamepadButtons parsed, isWirelessAdapter: true));
        Assert.Equal(GamepadButtons.A, parsed);
    }

    [Fact]
    public void GamepadChordService_ReleasesHoldsOnSecureDesktop_AndHandlesSupersetMatchingAndRepeatTakeover()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new ClearableFakeGamepadReader();
        bool desktopActive = true;
        using var service = new GamepadChordService(
            reader,
            timeProvider: clock,
            isInputDesktopActive: () => desktopActive);

        int holdStarts = 0;
        int holdReleases = 0;
        int backRbCount = 0;
        int abCount = 0;
        int rbaCount = 0;
        int dpadUpCount = 0;
        int backDpadUpCount = 0;
        service.MicrophoneHoldStarted += (_, _) => holdStarts++;
        service.MicrophoneHoldReleased += () => holdReleases++;
        service.UpdateBindings(
        [
            new GamepadHotkeyBinding(1, GamepadButtons.LS, static () => { }, IsMicrophoneHold: true, HoldMutes: false),
            new GamepadHotkeyBinding(2, GamepadButtons.Back | GamepadButtons.RB, () => backRbCount++),
            new GamepadHotkeyBinding(3, GamepadButtons.A | GamepadButtons.B, () => abCount++),
            new GamepadHotkeyBinding(4, GamepadButtons.RB | GamepadButtons.A, () => rbaCount++),
            new GamepadHotkeyBinding(5, GamepadButtons.DPadUp, () => dpadUpCount++, AllowRepeat: true),
            new GamepadHotkeyBinding(6, GamepadButtons.Back | GamepadButtons.DPadUp, () => backDpadUpCount++, AllowRepeat: false),
        ]);

        // Hold PTT on normal desktop, then switch to secure desktop (Lock Screen / UAC): must clear pressed state and release hold immediately.
        reader.Buttons[0] = GamepadButtons.LS;
        service.PollOnceForTests();
        Assert.Equal(1, holdStarts);
        Assert.Equal(0, holdReleases);

        desktopActive = false;
        service.PollOnceForTests();
        Assert.Equal(1, holdReleases);
        Assert.Equal(1, reader.ClearPressedStateCalls);
        Assert.Equal(GamepadButtons.None, reader.Buttons[0]);

        // Return to normal desktop: two disjoint 2-button chords (Back+RB and A+B) must NOT falsely suppress RB+A.
        desktopActive = true;
        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.RB | GamepadButtons.A | GamepadButtons.B;
        service.PollOnceForTests();
        Assert.Equal(1, backRbCount);
        Assert.Equal(1, abCount);
        Assert.Equal(1, rbaCount);

        // Release all, start repeating DPadUp (strict subset of Back+DPadUp -> matures at SubsetDisambiguationDelay),
        // then add Back to trigger non-repeating superset Back+DPadUp: DPadUp must stop repeating.
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();

        reader.Buttons[0] = GamepadButtons.DPadUp;
        service.PollOnceForTests();
        Assert.Equal(0, dpadUpCount);

        clock.Advance(GamepadChordService.SubsetDisambiguationDelay);
        service.PollOnceForTests();
        Assert.Equal(1, dpadUpCount);

        clock.Advance(GamepadChordService.RepeatInitialDelay);
        service.PollOnceForTests();
        Assert.Equal(2, dpadUpCount);

        reader.Buttons[0] = GamepadButtons.Back | GamepadButtons.DPadUp;
        service.PollOnceForTests();
        Assert.Equal(1, backDpadUpCount);

        clock.Advance(GamepadChordService.RepeatInterval + GamepadChordService.RepeatInterval);
        service.PollOnceForTests();
        Assert.Equal(2, dpadUpCount);
    }

    [Fact]
    public void DisconnectDoesNotTurnPendingSubsetIntoQuickTap()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader(2);
        reader.Connected[0] = reader.Connected[1] = true;
        using var service = new GamepadChordService(reader, timeProvider: clock);
        int taps = 0;
        service.UpdateBindings(
        [
            new(1, GamepadButtons.A, () => taps++),
            new(2, GamepadButtons.A | GamepadButtons.B, static () => { }),
        ]);
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        reader.Connected[0] = false;
        service.PollOnceForTests();
        Assert.Equal(0, taps);
        reader.Buttons[1] = GamepadButtons.A;
        service.PollOnceForTests();
        reader.Buttons[1] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal(1, taps);
    }

    [Fact]
    public void GamepadDisambiguationAndRepeatsIgnoreWallClockAdjustments()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        using var service = new GamepadChordService(reader, timeProvider: clock);
        int calls = 0;
        service.UpdateBindings(
        [
            new(1, GamepadButtons.A, () => calls++, AllowRepeat: true),
            new(2, GamepadButtons.A | GamepadButtons.B, static () => { }),
        ]);
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        clock.SetUtcNow(clock.GetUtcNow().AddDays(-1));
        clock.Advance(GamepadChordService.SubsetDisambiguationDelay);
        Assert.Equal(1, calls);
        clock.SetUtcNow(clock.GetUtcNow().AddDays(2));
        service.PollOnceForTests();
        Assert.Equal(1, calls);
        clock.Advance(GamepadChordService.RepeatInitialDelay);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void LongerChordTakesPriorityEvenOnTheRepeatDeadline()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new FakeGamepadReader();
        reader.Connected[0] = true;
        using var service = new GamepadChordService(reader, timeProvider: clock);
        int repeats = 0, switches = 0;
        service.UpdateBindings(
        [
            new(1, GamepadButtons.A, () => repeats++, AllowRepeat: true),
            new(2, GamepadButtons.A | GamepadButtons.B, () => switches++),
        ]);
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        clock.Advance(GamepadChordService.SubsetDisambiguationDelay);
        Assert.Equal(1, repeats);

        clock.Advance(GamepadChordService.RepeatInitialDelay - GamepadChordService.ConnectedPollInterval);
        reader.Buttons[0] |= GamepadButtons.B;
        clock.Advance(GamepadChordService.ConnectedPollInterval);
        Assert.Equal(1, switches);
        Assert.Equal(1, repeats);
    }

    [Fact]
    public void GamepadChordService_StrictSubsetDisambiguation_CancelsOnSuperset_FiresOnQuickTap_AndPreventsPttBlip()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new ClearableFakeGamepadReader();
        using var service = new GamepadChordService(reader, timeProvider: clock);

        int aCount = 0;
        int abCount = 0;
        int xCount = 0;
        int pttStarts = 0;
        int pttReleases = 0;
        int lsRbCount = 0;
        service.MicrophoneHoldStarted += (_, _) => pttStarts++;
        service.MicrophoneHoldReleased += () => pttReleases++;
        service.UpdateBindings(
        [
            new GamepadHotkeyBinding(1, GamepadButtons.A, () => aCount++),
            new GamepadHotkeyBinding(2, GamepadButtons.A | GamepadButtons.B, () => abCount++),
            new GamepadHotkeyBinding(3, GamepadButtons.X, () => xCount++),
            new GamepadHotkeyBinding(4, GamepadButtons.LS, static () => { }, IsMicrophoneHold: true, HoldMutes: false),
            new GamepadHotkeyBinding(5, GamepadButtons.LS | GamepadButtons.RB, () => lsRbCount++),
        ]);

        // 1. Non-subset binding (X) fires immediately with zero hold-off latency.
        reader.Buttons[0] = GamepadButtons.X;
        service.PollOnceForTests();
        Assert.Equal(1, xCount);
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();

        // 2. Press A then B 30ms later (within 75ms window): ONLY A+B fires, A is cancelled, and releasing B before A does not fire A.
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        Assert.Equal(0, aCount);

        clock.Advance(TimeSpan.FromMilliseconds(30));
        reader.Buttons[0] = GamepadButtons.A | GamepadButtons.B;
        service.PollOnceForTests();
        Assert.Equal(1, abCount);
        Assert.Equal(0, aCount);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        Assert.Equal(0, aCount);

        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal(0, aCount);

        // 3. Quick tap of strict subset A (< 75ms) fires A immediately upon release.
        reader.Buttons[0] = GamepadButtons.A;
        service.PollOnceForTests();
        Assert.Equal(0, aCount);

        clock.Advance(TimeSpan.FromMilliseconds(25));
        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal(1, aCount);

        // 4. PTT strict subset LS cancelled by LS+RB within 75ms produces ZERO mic blip; holding LS past 75ms starts PTT normally.
        reader.Buttons[0] = GamepadButtons.LS;
        service.PollOnceForTests();
        Assert.Equal(0, pttStarts);

        clock.Advance(TimeSpan.FromMilliseconds(30));
        reader.Buttons[0] = GamepadButtons.LS | GamepadButtons.RB;
        service.PollOnceForTests();
        Assert.Equal(1, lsRbCount);
        Assert.Equal(0, pttStarts);

        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();

        reader.Buttons[0] = GamepadButtons.LS;
        service.PollOnceForTests();
        clock.Advance(GamepadChordService.SubsetDisambiguationDelay);
        service.PollOnceForTests();
        Assert.Equal(1, pttStarts);

        reader.Buttons[0] = GamepadButtons.None;
        service.PollOnceForTests();
        Assert.Equal(1, pttReleases);

        // DualSense BT enhanced-mode probe cleanly rejects null/non-device paths without throwing.
        Assert.False(PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedMode(null));
        Assert.False(PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedMode(string.Empty));
        Assert.False(PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedMode(@"C:\Windows\System32\notepad.exe"));
        Assert.False(PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedMode(@"\\?\HID#NONEXISTENT_TEST_DEVICE"));
    }

    [Fact]
    public void GamepadPassiveDiagnostics_ReportsDormantVsActiveStatusWithoutPollingHardware()
    {
        var reader = new ClearableFakeGamepadReader();
        var captureSession = new HotkeyCaptureSession();
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: null,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(Succeeded: true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: captureSession,
            gamepadInputReader: reader);
        service.InitializeInfrastructure();

        var dormant = service.CaptureRuntimeSnapshot();
        Assert.False(dormant.GamepadPollingActive);
        Assert.Equal(0, dormant.GamepadBindingCount);
        Assert.Null(dormant.GamepadConnectedSlotCount);

        Assert.True(service.RegisterOutputSwitchHotkey("Gamepad:Back+RB"));
        service.GamepadHostForTests.PollOnceForTests();

        var active = service.CaptureRuntimeSnapshot();
        Assert.True(active.GamepadPollingActive);
        Assert.Equal(1, active.GamepadBindingCount);
        Assert.Equal(1, active.GamepadConnectedSlotCount);
    }

    [Fact]
    public void GenericHidGamepadReportParser_DecodeLogicalValue_SignExtends32BitSignedValues()
    {
        Assert.Equal(-1L, GenericHidGamepadReportParser.DecodeLogicalValue(0xFFFFu, -32768, 16));
        Assert.Equal(-1L, GenericHidGamepadReportParser.DecodeLogicalValue(0xFFFFFFFFu, -1000, 32));
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(0xFFFFFFFFu, -1000, 1000, 32));
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(1000u, -1000, 1000, 32));
    }

    [Fact]
    public async Task DualSenseBluetoothEnhancedModeProbe_RetriesTransientFailureAndHonorsStopCondition()
    {
        int attempts = 0;
        bool succeeded = await PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedModeWithRetryAsync(
            probe: () => ++attempts >= 2,
            shouldStop: static () => false,
            retryDelaysMs: [0, 0, 0]);
        Assert.True(succeeded);
        Assert.Equal(2, attempts);

        int stoppedAttempts = 0;
        bool stoppedResult = await PlayStationRawInputGamepadReader.TryRequestDualSenseBluetoothEnhancedModeWithRetryAsync(
            probe: () => { stoppedAttempts++; return false; },
            shouldStop: () => stoppedAttempts >= 1,
            retryDelaysMs: [0, 0, 0]);
        Assert.False(stoppedResult);
        Assert.Equal(1, stoppedAttempts);
    }

    [Fact]
    public void PlayStationRawInputBatchScan_FallsBackToLatestParseableReport_AndHonorsAdapterDisconnect()
    {
        // Batch of 2 reports (78 bytes each): report 0 is DualSense BT enhanced 0x31 with Mute pressed;
        // report 1 is an unrecognized report ID (0x99). Backward scan must recover report 0.
        byte[] batch = new byte[78 * 2];
        batch[0] = 0x31;
        batch[9] = 0x08; // neutral hat
        batch[11] = 0x04; // Mic Mute
        batch[78] = 0x99; // ignored report ID

        Assert.True(PlayStationRawInputGamepadReader.TrySelectLatestPlayStationReport(
            PlayStationControllerKind.DualSense,
            isBluetooth: true,
            isWirelessAdapter: false,
            batch,
            reportSize: 78,
            reportCount: 2,
            out GamepadButtons buttons,
            out bool adapterDisconnected,
            out bool observedEnhanced));
        Assert.False(adapterDisconnected);
        Assert.True(observedEnhanced);
        Assert.Equal(GamepadButtons.Mute, buttons);

        // DS4 wireless adapter batch where report 0 was active and report 1 signals disconnect: must stay disconnected.
        byte[] ds4Batch = new byte[64 * 2];
        ds4Batch[0] = 0x01;
        ds4Batch[5] = 0x08 | 0x20; // Cross (A)
        ds4Batch[64] = 0x01;
        ds4Batch[64 + 31] = 0x04; // wireless adapter disconnected flag

        Assert.True(PlayStationRawInputGamepadReader.TrySelectLatestPlayStationReport(
            PlayStationControllerKind.DualShock4,
            isBluetooth: false,
            isWirelessAdapter: true,
            ds4Batch,
            reportSize: 64,
            reportCount: 2,
            out _,
            out bool disconnected,
            out _));
        Assert.True(disconnected);
    }

    [Fact]
    public async Task GamepadChordService_WakesImmediatelyOnReaderStateChanged_AndReportsPassiveControllers()
    {
        using var clock = new Helpers.ManualTimeProvider();
        var reader = new PushFakeGamepadReader();
        using var service = new GamepadChordService(reader, timeProvider: clock);

        // Dormant service returns null controllers and ignores StateChanged.
        Assert.Null(service.CapturePassiveControllers());
        reader.RaiseStateChanged();
        Assert.False(service.IsPollingActive);

        using var triggered = new ManualResetEventSlim(false);
        service.UpdateBindings([new GamepadHotkeyBinding(1, GamepadButtons.Mute, () => triggered.Set())]);

        // Controller connects and presses Mute while service is on 1500ms disconnected poll timer.
        // Raising StateChanged must wake and dispatch without advancing the timer.
        reader.Connected = true;
        reader.Buttons = GamepadButtons.Mute;
        reader.RaiseStateChanged();

        Assert.True(triggered.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        Assert.Equal(["DualSense (Bluetooth, enhanced)"], service.CapturePassiveControllers());

        // Overflowing reportSize * reportCount must cleanly return false without throwing.
        Assert.False(PlayStationRawInputGamepadReader.TrySelectLatestPlayStationReport(
            PlayStationControllerKind.DualSense,
            isBluetooth: true,
            isWirelessAdapter: false,
            new byte[78],
            reportSize: 0x40000000,
            reportCount: 4,
            out _,
            out _,
            out _));

        // Burst of 20 rapid StateChanged signals must coalesce safely and preserve the final release state.
        for (int i = 0; i < 20; i++)
        {
            reader.Buttons = i % 2 == 0 ? GamepadButtons.Mute : GamepadButtons.None;
            reader.RaiseStateChanged();
        }

        reader.Buttons = GamepadButtons.None;
        reader.RaiseStateChanged();
    }

    private sealed class PushFakeGamepadReader : IGamepadInputReader
    {
        public bool Connected { get; set; }
        public GamepadButtons Buttons { get; set; }
        public event Action? StateChanged;

        public void RaiseStateChanged() => StateChanged?.Invoke();

        public bool TryReadButtons(int userIndex, out GamepadButtons buttons)
        {
            if (userIndex == 0 && Connected)
            {
                buttons = Buttons;
                return true;
            }

            buttons = GamepadButtons.None;
            return false;
        }

        public IReadOnlyList<string> DescribeConnectedControllers() =>
            Connected ? ["DualSense (Bluetooth, enhanced)"] : [];
    }

    private sealed class ClearableFakeGamepadReader : IGamepadInputReader
    {
        public GamepadButtons[] Buttons { get; } = new GamepadButtons[4];
        public int ClearPressedStateCalls { get; private set; }

        public bool TryReadButtons(int userIndex, out GamepadButtons buttons)
        {
            buttons = Buttons[userIndex];
            return userIndex == 0;
        }

        public void ClearPressedState()
        {
            ClearPressedStateCalls++;
            Array.Clear(Buttons);
        }
    }

    private sealed class FaultingGamepadReader : IGamepadInputReader
    {
        public bool TryReadButtons(int userIndex, out GamepadButtons buttons) =>
            throw new InvalidOperationException("Simulated reader fault");
    }
}
