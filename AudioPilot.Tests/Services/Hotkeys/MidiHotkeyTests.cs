using System.Runtime.InteropServices;
using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class MidiHotkeyTests
{
    private sealed class FakeMidiInputBackend : IMidiInputBackend
    {
        public bool IsActive { get; private set; }
        public int ActivationCount { get; private set; }
        public int DeactivationCount { get; private set; }
        public int OpenPortCount { get; set; } = 1;
        public int BusyPortCount { get; set; }
        public int PortFilterUpdateCount { get; private set; }
        public IReadOnlyList<string> LastIncludedPorts { get; private set; } = [];
        public IReadOnlyList<string> LastExcludedPorts { get; private set; } = [];
        public bool Disposed { get; private set; }

        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed;

        public void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts)
        {
            PortFilterUpdateCount++;
            LastIncludedPorts = includedPorts != null ? [.. includedPorts] : [];
            LastExcludedPorts = excludedPorts != null ? [.. excludedPorts] : [];
        }

        public void SetActive(bool active)
        {
            if (IsActive == active) return;
            IsActive = active;
            if (active) ActivationCount++;
            else DeactivationCount++;
        }

        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() =>
            IsActive ? (OpenPortCount, BusyPortCount) : (0, 0);

        public void EmitShortMessage(int portId, uint rawMessage) =>
            ShortMessageReceived?.Invoke(portId, rawMessage);

        public void EmitNoteOn(int portId, byte channel, byte note, byte velocity = 127) =>
            EmitShortMessage(portId, PackMessage((byte)(0x90 | ((channel - 1) & 0x0F)), note, velocity));

        public void EmitNoteOff(int portId, byte channel, byte note, byte velocity = 0) =>
            EmitShortMessage(portId, PackMessage((byte)(0x80 | ((channel - 1) & 0x0F)), note, velocity));

        public void EmitControlChange(int portId, byte channel, byte controller, byte value) =>
            EmitShortMessage(portId, PackMessage((byte)(0xB0 | ((channel - 1) & 0x0F)), controller, value));

        public void EmitPortClosed(int portId) => PortClosed?.Invoke(portId);

        public void Dispose() => Disposed = true;

        public static uint PackMessage(byte status, byte data1, byte data2) =>
            status | ((uint)data1 << 8) | ((uint)data2 << 16);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public sealed class FakeTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) : ITimer
        {
            public TimerCallback Callback { get; } = callback;
            public object? State { get; } = state;
            public TimeSpan DueTime { get; private set; } = dueTime;
            public TimeSpan Period { get; private set; } = period;
            public bool Disposed { get; private set; }
            public bool IsArmed => !Disposed && DueTime != Timeout.InfiniteTimeSpan;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (Disposed) return false;
                DueTime = dueTime;
                Period = period;
                return true;
            }

            public void Fire()
            {
                if (IsArmed)
                {
                    if (Period == Timeout.InfiniteTimeSpan)
                    {
                        DueTime = Timeout.InfiniteTimeSpan;
                    }

                    Callback(State);
                }
            }

            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }

        private long _timestampTicks = TimeSpan.TicksPerSecond;

        public List<FakeTimer> CreatedTimers { get; } = [];

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref _timestampTicks);

        public void Advance(TimeSpan delta) => Interlocked.Add(ref _timestampTicks, delta.Ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(callback, state, dueTime, period);
            CreatedTimers.Add(timer);
            return timer;
        }
    }

    [Theory]
    [InlineData("Midi:Ch1:Note36", true, "Midi:Ch1:Note36", "MIDI: Ch1 Note 36")]
    [InlineData("midi:c10:n0", true, "Midi:Ch10:Note0", "MIDI: Ch10 Note 0")]
    [InlineData("MIDI:Ch16:CC127", true, "Midi:Ch16:CC127", "MIDI: Ch16 CC 127")]
    [InlineData("Midi:ch2:control64", true, "Midi:Ch2:CC64", "MIDI: Ch2 CC 64")]
    [InlineData("Midi:Any:Note48", true, "Midi:Any:Note48", "MIDI: Any Note 48")]
    [InlineData("Midi:*:CC7", true, "Midi:Any:CC7", "MIDI: Any CC 7")]
    [InlineData("Midi:Note60", true, "Midi:Any:Note60", "MIDI: Any Note 60")]
    [InlineData("Midi:CC64", true, "Midi:Any:CC64", "MIDI: Any CC 64")]
    [InlineData("Ctrl+Midi:Ch1:Note36", false, "", "")]
    [InlineData("Midi:Ch0:Note36", false, "", "")]
    [InlineData("Midi:Ch17:Note36", false, "", "")]
    [InlineData("Midi:Ch1:Note128", false, "", "")]
    [InlineData("Midi:Ch1:CC128", false, "", "")]
    [InlineData("Midi:Ch1:Note36+Note37", false, "", "")]
    [InlineData("Midi:Ch1:PC5", false, "", "")]
    [InlineData("Midi:", false, "", "")]
    public void HotkeySyntaxAndFormatter_SupportUnifiedMidiTriggers(string raw, bool expectedOk, string expectedCanonical, string expectedDisplay)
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
            Assert.Equal(HotkeyMainInputKind.Midi, parsed.Value.MainInput.Kind);
            Assert.Empty(parsed.Value.Modifiers);
            Assert.True(HotkeySyntax.IsHoldable(parsed.Value.MainInput));
        }
    }

    [Fact]
    public void MidiShortMessageParser_DecodesNoteAndControlChangeAndIgnoresRealtimeNoise()
    {
        // Note On velocity > 0 => press
        Assert.True(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0x90, 36, 100), out var kind, out byte ch, out byte num, out bool pressed));
        Assert.Equal(MidiTriggerKind.Note, kind);
        Assert.Equal(1, ch);
        Assert.Equal(36, num);
        Assert.True(pressed);

        // Note On velocity == 0 => release (standard MIDI running-status Note Off convention)
        Assert.True(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0x99, 36, 0), out kind, out ch, out num, out pressed));
        Assert.Equal(MidiTriggerKind.Note, kind);
        Assert.Equal(10, ch);
        Assert.Equal(36, num);
        Assert.False(pressed);

        // Note Off => release
        Assert.True(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0x8F, 127, 64), out kind, out ch, out num, out pressed));
        Assert.Equal(MidiTriggerKind.Note, kind);
        Assert.Equal(16, ch);
        Assert.Equal(127, num);
        Assert.False(pressed);

        // Control Change >= 64 => press; < 64 => release
        Assert.True(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xB3, 64, 64), out kind, out ch, out num, out pressed));
        Assert.Equal(MidiTriggerKind.ControlChange, kind);
        Assert.Equal(4, ch);
        Assert.Equal(64, num);
        Assert.True(pressed);

        Assert.True(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xB3, 64, 63), out kind, out ch, out num, out pressed));
        Assert.Equal(MidiTriggerKind.ControlChange, kind);
        Assert.Equal(4, ch);
        Assert.Equal(64, num);
        Assert.False(pressed);

        // System real-time (Clock 0xF8, Active Sensing 0xFE), SysEx (0xF0), Aftertouch (0xA0/0xD0), Program Change (0xC0), Pitch Bend (0xE0) ignored
        Assert.False(MidiShortMessageParser.TryDecode(0x000000F8u, out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(0x000000FEu, out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(0x000000F0u, out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xA0, 36, 100), out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xC0, 5, 0), out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xD0, 50, 0), out _, out _, out _, out _));
        Assert.False(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0xE0, 0, 64), out _, out _, out _, out _));

        // Corrupt data byte with MSB set is rejected
        Assert.False(MidiShortMessageParser.TryDecode(FakeMidiInputBackend.PackMessage(0x90, 0x80, 127), out _, out _, out _, out _));
    }

    [Fact]
    public void WinMmMidiInputBackend_StructSizeMatchesWindowsSdkAbi_AndLifecycleIsDormant()
    {
        // Windows SDK mmeapi.h MIDIINCAPSW (Pack = 1): wMid(2) + wPid(2) + vDriverVersion(4) + szPname[32](64) + dwSupport(4) = 76 bytes.
        Assert.Equal(76, Marshal.SizeOf<WinMmMidiInputBackend.MidiInCapsW>());

        using var backend = new WinMmMidiInputBackend();
        Assert.Equal((0, 0), backend.CapturePassiveStatus());

        // Safe to toggle active -> inactive -> dispose even with 0 physical MIDI ports connected.
        backend.SetActive(true);
        backend.SetActive(false);
        Assert.Equal((0, 0), backend.CapturePassiveStatus());

        // Bounded 32-char ProductName reader never reads past buffer when unterminated
        WinMmMidiInputBackend.MidiInCapsW caps = default;
        unsafe
        {
            for (int i = 0; i < 32; i++)
            {
                caps.ProductName[i] = 'X';
            }

            caps.Support = 0x41414141u;
        }

        string bounded = WinMmMidiInputBackend.ReadBoundedProductName(in caps);
        Assert.Equal(32, bounded.Length);
        Assert.Equal(new string('X', 32), bounded);
    }

    [Fact]
    public void HotkeyViewModel_LoadsFormatsAndAcceptsMidiTriggersWithoutStandaloneWarning()
    {
        var vm = new HotkeyViewModel { RequiresHeldInput = true };
        Assert.True(vm.LoadFromString("midi:ch10:cc64"));
        Assert.Equal("Midi:Ch10:CC64", vm.ToHotkeyString());
        Assert.Equal("MIDI: Ch10 CC 64", vm.DisplayText);
        Assert.Equal(HotkeyWarningKind.None, vm.WarningKind);
        Assert.False(vm.HasWarning);
    }

    [Fact]
    public void MidiHotkeyService_EdgeTriggersControlChangeWithoutRefiringOnContinuousSweep()
    {
        var backend = new FakeMidiInputBackend();
        using var service = new MidiHotkeyService(backend);

        int hits = 0;
        service.UpdateBindings([new MidiHotkeyBinding(1, new MidiTrigger(MidiTriggerKind.ControlChange, 1, 7), () => hits++, "Fader")]);
        Assert.True(backend.IsActive);
        Assert.Equal(1, backend.ActivationCount);

        // Moving a CC fader across 64..127 should fire only once until it drops below 64 again.
        backend.EmitControlChange(1, 1, 7, 50);
        Assert.Equal(0, hits);

        backend.EmitControlChange(1, 1, 7, 64);
        backend.EmitControlChange(1, 1, 7, 90);
        backend.EmitControlChange(1, 1, 7, 127);
        Assert.Equal(1, hits);

        // Release below 64, then re-press
        backend.EmitControlChange(1, 1, 7, 63);
        backend.EmitControlChange(1, 1, 7, 100);
        Assert.Equal(2, hits);
    }

    [Fact]
    public void MidiHotkeyService_PrefersExactChannelBindingOverAnyChannelFallback()
    {
        var backend = new FakeMidiInputBackend();
        using var service = new MidiHotkeyService(backend);

        int exactHits = 0;
        int anyHits = 0;
        service.UpdateBindings(
        [
            new MidiHotkeyBinding(1, new MidiTrigger(MidiTriggerKind.Note, 1, 36), () => exactHits++, "Exact"),
            new MidiHotkeyBinding(2, new MidiTrigger(MidiTriggerKind.Note, MidiTriggerSyntax.AnyChannel, 36), () => anyHits++, "Any"),
        ]);

        // Channel 1 hits only the exact binding
        backend.EmitNoteOn(1, 1, 36, 120);
        backend.EmitNoteOff(1, 1, 36);
        Assert.Equal(1, exactHits);
        Assert.Equal(0, anyHits);

        // Channel 5 falls back to Any
        backend.EmitNoteOn(1, 5, 36, 120);
        backend.EmitNoteOff(1, 5, 36);
        Assert.Equal(1, exactHits);
        Assert.Equal(1, anyHits);
    }

    [Fact]
    public void MidiHotkeyService_SupportsRepeatingBindingsWithZeroIdleTimers()
    {
        var backend = new FakeMidiInputBackend();
        var time = new FakeTimeProvider();
        using var service = new MidiHotkeyService(backend, timeProvider: time);

        int hits = 0;
        service.UpdateBindings([new MidiHotkeyBinding(1, new MidiTrigger(MidiTriggerKind.Note, 1, 40), () => hits++, "VolUp", AllowRepeat: true)]);

        // Zero timers created before a repeating button is actually held
        Assert.Empty(time.CreatedTimers);

        backend.EmitNoteOn(1, 1, 40, 100);
        Assert.Equal(1, hits);
        FakeTimeProvider.FakeTimer timer = Assert.Single(time.CreatedTimers);
        Assert.True(timer.IsArmed);

        timer.Fire();
        timer.Fire();
        Assert.Equal(3, hits);

        // Note On velocity 0 releases and disarms the timer
        backend.EmitNoteOn(1, 1, 40, 0);
        Assert.False(timer.IsArmed);
        timer.Fire();
        Assert.Equal(3, hits);
    }

    [Fact]
    public void MidiHotkeyService_SupportsIndependentMicrophoneHolds_PortDisconnectAndSecureDesktopRelease()
    {
        var backend = new FakeMidiInputBackend();
        bool inputDesktopActive = true;
        using var service = new MidiHotkeyService(backend, isInputDesktopActive: () => inputDesktopActive);

        Func<bool>? pttHeld = null;
        Func<bool>? muteHeld = null;
        int releaseNotifications = 0;
        service.MicrophoneHoldStarted += (muted, held) =>
        {
            if (muted) muteHeld = held;
            else pttHeld = held;
        };
        service.MicrophoneHoldReleased += () => releaseNotifications++;

        service.UpdateBindings(
        [
            new MidiHotkeyBinding(AppConstants.Hotkeys.PushToTalkHotkeyId, new MidiTrigger(MidiTriggerKind.ControlChange, 1, 64), static () => { }, "PTT", IsMicrophoneHold: true, HoldMutes: false),
            new MidiHotkeyBinding(AppConstants.Hotkeys.HoldToMuteHotkeyId, new MidiTrigger(MidiTriggerKind.Note, 1, 36), static () => { }, "Mute", IsMicrophoneHold: true, HoldMutes: true),
        ]);

        // Hold both independently on two ports
        backend.EmitControlChange(1, 1, 64, 127);
        backend.EmitNoteOn(2, 1, 36, 127);
        Assert.NotNull(pttHeld);
        Assert.NotNull(muteHeld);
        Assert.True(pttHeld());
        Assert.True(muteHeld());

        // Closing port 2 releases only Hold-to-Mute while PTT on port 1 stays held
        backend.EmitPortClosed(2);
        Assert.False(muteHeld());
        Assert.True(pttHeld());
        Assert.Equal(1, releaseNotifications);

        // Switching to secure desktop (UAC/lock screen) immediately releases remaining PTT hold
        inputDesktopActive = false;
        Assert.False(pttHeld());
        Assert.Equal(2, releaseNotifications);
    }

    [Fact]
    public void MidiHotkeyService_CaptureCommitsTriggerAndSuppressesDispatch()
    {
        var backend = new FakeMidiInputBackend();
        using var service = new MidiHotkeyService(backend);

        int dispatched = 0;
        service.UpdateBindings([new MidiHotkeyBinding(1, new MidiTrigger(MidiTriggerKind.Note, 1, 36), () => dispatched++, "Mute")]);

        List<MidiTrigger> captured = [];
        service.BeginCapture(captured.Add, continuous: true);

        // Press commits trigger without dispatching existing binding
        backend.EmitNoteOn(1, 1, 36, 127);
        backend.EmitNoteOff(1, 1, 36);
        backend.EmitControlChange(1, 10, 64, 127);

        Assert.Equal(0, dispatched);
        Assert.Equal(
        [
            new MidiTrigger(MidiTriggerKind.Note, 1, 36),
            new MidiTrigger(MidiTriggerKind.ControlChange, 10, 64),
        ], captured);

        service.EndCapture();

        // After EndCapture, normal dispatch resumes
        backend.EmitNoteOn(1, 1, 36, 100);
        Assert.Equal(1, dispatched);
    }

    [Fact]
    public void HotkeyService_StaysDormantForKeyboardOnlyAndDispatchesMidiBindingsAndPassiveDiagnostics()
    {
        var backend = new FakeMidiInputBackend { OpenPortCount = 2, BusyPortCount = 1 };
        var session = new HotkeyCaptureSession(static _ => false);
        long ticks = 1_000_000_000;
        var dispatcher = new HotkeyDispatchCoordinator(
            Logger.Instance,
            () => ticks += TimeSpan.TicksPerSecond,
            static work => work());
        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: dispatcher,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: session,
            midiInputBackend: backend);

        service.InitializeInfrastructure();

        // Dormant before any MIDI binding is registered
        Assert.False(backend.IsActive);
        HotkeyRuntimeSnapshot dormantSnapshot = service.CaptureRuntimeSnapshot();
        Assert.False(dormantSnapshot.MidiActive);
        Assert.Equal(0, dormantSnapshot.MidiBindingCount);
        Assert.Null(dormantSnapshot.MidiOpenPortCount);

        int muteMicHits = 0;
        service.OnMuteMicPressed += () => muteMicHits++;
        Assert.True(service.RegisterMuteHotkeys("Midi:Ch1:Note36", "", ""));

        Assert.True(backend.IsActive);
        HotkeyRuntimeSnapshot activeSnapshot = service.CaptureRuntimeSnapshot();
        Assert.True(activeSnapshot.MidiActive);
        Assert.Equal(1, activeSnapshot.MidiBindingCount);
        Assert.Equal(2, activeSnapshot.MidiOpenPortCount);
        Assert.Equal(1, activeSnapshot.MidiBusyPortCount);

        backend.EmitNoteOn(1, 1, 36, 120);
        Assert.Equal(1, muteMicHits);

        // Duplicate MIDI trigger on another action is rejected cleanly
        Assert.False(service.RegisterMuteHotkeys("Midi:Ch1:Note36", "Midi:Ch1:Note36", ""));

        // Clearing MIDI bindings puts the backend back to dormant
        Assert.True(service.RegisterMuteHotkeys("", "", ""));
        Assert.False(backend.IsActive);
        Assert.Equal(1, backend.DeactivationCount);
    }

    [Fact]
    public void CliConfigManager_AndDiagnosticsFormatter_SupportMidiHotkeys()
    {
        var settings = new Settings();
        Assert.True(CliConfigManager.TrySet(settings, "mute-mic-hotkey", "Midi:Ch1:Note36", out string? error));
        Assert.Null(error);
        Assert.True(CliConfigManager.TryGet(settings, "mute-mic-hotkey", out string? storedMuteMic, out _));
        Assert.Equal("Midi:Ch1:Note36", storedMuteMic);

        Assert.True(CliConfigManager.TrySet(settings, "push-to-talk-hotkey", "Midi:Ch1:CC64", out error));
        Assert.Null(error);
        Assert.True(CliConfigManager.TryGet(settings, "push-to-talk-hotkey", out string? storedPtt, out _));
        Assert.Equal("Midi:Ch1:CC64", storedPtt);

        Assert.False(CliConfigManager.TrySet(settings, "mute-mic-hotkey", "Ctrl+Midi:Ch1:Note36", out error));
        Assert.NotNull(error);
        Assert.Contains("Midi:Ch1:Note36", error, StringComparison.Ordinal);

        // Duplicate MIDI trigger across global hotkey and routine is detected by validation
        settings.Routines.Items.Add(new AudioRoutine
        {
            Id = "midi-routine",
            Name = "MIDI Routine",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            Hotkey = "midi:c1:n36",
        });
        SettingsCommitValidationResult validation = SettingsCommitValidator.Validate(settings);
        Assert.True(validation.HasBlockingIssues);
        Assert.Contains(validation.BlockingMessages, static m => m.Contains("Duplicate hotkey", StringComparison.OrdinalIgnoreCase));

        var snapshot = new CliDiagnosticsSnapshot(
            LogFilePath: @"C:\logs\audiopilot.log",
            LogFileExists: false,
            LogFileBytes: 0,
            LogBackupDirectory: @"C:\logs\backups",
            LogBackupFiles: [],
            LogBackupRetentionCount: 5,
            LogBackupMaxAgeDays: 30,
            SettingsPath: @"C:\cfg\settings.json",
            SettingsBackupDirectory: @"C:\cfg\backups",
            SettingsBackupFiles: [],
            SettingsBackupRetentionCount: 5,
            RuntimeHealth: new RuntimeHealthSnapshot(
                CapturedUtc: DateTimeOffset.UtcNow,
                HostMode: "tray",
                ProcessMonitorMode: "wmi",
                ProcessMonitorFallbackReason: null,
                Hotkeys: new HotkeyRuntimeSnapshot(
                    Initialized: true,
                    ShuttingDown: false,
                    CaptureSuspended: false,
                    BindingCount: 1,
                    KeyboardMessageHostRunning: false,
                    KeyboardHookRunning: false,
                    MouseHookRunning: false,
                    Registrations: [],
                    MidiActive: true,
                    MidiBindingCount: 1,
                    MidiOpenPortCount: 2,
                    MidiBusyPortCount: 1),
                RoutineWork: null,
                DroppedLogMessages: 0));

        string formatted = CliOutputFormatter.FormatDiagnosticsStatus(snapshot, jsonOutput: false);
        Assert.Contains("midiActive=True, midiBindings=1, midiVolumeMappings=0, midiOpenPorts=2, midiBusyPorts=1", formatted, StringComparison.Ordinal);
    }

    private sealed class FakeMidiVolumeApplier : IMidiVolumeTargetApplier
    {
        public List<(MidiVolumeTargetKind Target, string AppName, float Percent)> AbsoluteCalls { get; } = [];
        public List<(MidiVolumeTargetKind Target, string AppName, float Delta, float Min, float Max)> RelativeCalls { get; } = [];

        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) =>
            AbsoluteCalls.Add((targetKind, targetAppName, percent));

        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent) =>
            RelativeCalls.Add((targetKind, targetAppName, deltaPercent, minPercent, maxPercent));
    }

    [Fact]
    public void MidiHotkeyService_CaptureFocusBlurPreservesParkedControlChangeSuppression()
    {
        var backend = new FakeMidiInputBackend();
        using var service = new MidiHotkeyService(backend);

        int hits = 0;
        service.UpdateBindings([new MidiHotkeyBinding(1, new MidiTrigger(MidiTriggerKind.ControlChange, 1, 7), () => hits++, "CC7")]);

        // Park CC7 above threshold (fires once)
        backend.EmitControlChange(1, 1, 7, 100);
        Assert.Equal(1, hits);

        // Focusing and blurring any shortcut box must not clear parked CC7 state while backend stays active
        service.BeginCapture(static _ => { }, continuous: true);
        service.EndCapture();

        // Jitter above threshold (100 -> 101) must NOT re-trigger
        backend.EmitControlChange(1, 1, 7, 101);
        Assert.Equal(1, hits);

        // Crossing below 64 and back above 64 triggers cleanly
        backend.EmitControlChange(1, 1, 7, 20);
        backend.EmitControlChange(1, 1, 7, 90);
        Assert.Equal(2, hits);
    }

    [Theory]
    [InlineData("Midi:Ch1:CC7", true, "Midi:Ch1:CC7", "MIDI: Ch1 CC 7")]
    [InlineData("midi:c10:control64", true, "Midi:Ch10:CC64", "MIDI: Ch10 CC 64")]
    [InlineData("Midi:Any:CC1", true, "Midi:Any:CC1", "MIDI: Any CC 1")]
    [InlineData("Midi:*:PB", true, "Midi:Any:PitchBend", "MIDI: Any Pitch Bend")]
    [InlineData("Midi:Ch3:PitchBend", true, "Midi:Ch3:PitchBend", "MIDI: Ch3 Pitch Bend")]
    [InlineData("CC11", true, "Midi:Any:CC11", "MIDI: Any CC 11")]
    [InlineData("Midi:Ch1:Note36", false, "", "")]
    [InlineData("Midi:Ch17:CC7", false, "", "")]
    [InlineData("Midi:Ch1:CC128", false, "", "")]
    public void MidiContinuousControlSyntax_ParsesNormalizesAndFormats(string raw, bool expectedOk, string expectedCanonical, string expectedDisplay)
    {
        bool ok = MidiContinuousControlSyntax.TryParse(raw, out MidiContinuousControl control);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedCanonical, MidiContinuousControlSyntax.Format(control));
            Assert.Equal(expectedDisplay, MidiContinuousControlSyntax.FormatDisplay(control));
        }
    }

    [Fact]
    public void MidiContinuousControlSyntax_DecodesCcPitchBendAndRelativeEncoders()
    {
        // CC7 on Ch1, value 127 => 1.0
        Assert.True(MidiContinuousControlSyntax.TryDecodeMessage(FakeMidiInputBackend.PackMessage(0xB0, 7, 127), out var kind, out byte ch, out byte num, out int raw, out float norm));
        Assert.Equal(MidiContinuousKind.ControlChange, kind);
        Assert.Equal(1, ch);
        Assert.Equal(7, num);
        Assert.Equal(127, raw);
        Assert.Equal(1f, norm, precision: 4);

        // 14-bit Pitch Bend on Ch2, max (LSB=127, MSB=127 => 16383)
        Assert.True(MidiContinuousControlSyntax.TryDecodeMessage(FakeMidiInputBackend.PackMessage(0xE1, 127, 127), out kind, out ch, out num, out raw, out norm));
        Assert.Equal(MidiContinuousKind.PitchBend, kind);
        Assert.Equal(2, ch);
        Assert.Equal(0, num);
        Assert.Equal(16383, raw);
        Assert.Equal(1f, norm, precision: 4);

        // Relative 2's complement
        Assert.Equal(1, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeTwosComplement, 1));
        Assert.Equal(3, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeTwosComplement, 3));
        Assert.Equal(-1, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeTwosComplement, 127));
        Assert.Equal(-2, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeTwosComplement, 126));

        // Relative binary offset
        Assert.Equal(0, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeBinaryOffset, 64));
        Assert.Equal(2, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeBinaryOffset, 66));
        Assert.Equal(-3, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeBinaryOffset, 61));
    }

    [Fact]
    public void MidiInputHub_SharesSingleBackendWithReferenceCountedDormancy()
    {
        var physical = new FakeMidiInputBackend { OpenPortCount = 1 };
        using var hub = new MidiInputHub(physical);
        using IMidiInputBackend clientA = hub.CreateClient();
        using IMidiInputBackend clientB = hub.CreateClient();

        Assert.False(physical.IsActive);

        clientA.SetActive(true);
        Assert.True(physical.IsActive);
        Assert.Equal(1, physical.ActivationCount);

        clientB.SetActive(true);
        Assert.Equal(1, physical.ActivationCount);

        int hitsA = 0;
        int hitsB = 0;
        clientA.ShortMessageReceived += (_, _) => hitsA++;
        clientB.ShortMessageReceived += (_, _) => hitsB++;

        physical.EmitControlChange(1, 1, 7, 100);
        Assert.Equal(1, hitsA);
        Assert.Equal(1, hitsB);

        // Deactivating clientA keeps physical backend open for clientB
        clientA.SetActive(false);
        Assert.True(physical.IsActive);
        physical.EmitControlChange(1, 1, 7, 110);
        Assert.Equal(1, hitsA);
        Assert.Equal(2, hitsB);

        // Deactivating last client returns physical backend to dormant
        clientB.SetActive(false);
        Assert.False(physical.IsActive);
        Assert.Equal(1, physical.DeactivationCount);
    }

    [Fact]
    public void MidiVolumeControlService_CoalescesAbsolutePitchBendAndRelativeWritesAndSupportsLearn()
    {
        var backend = new FakeMidiInputBackend();
        var applier = new FakeMidiVolumeApplier();
        var time = new FakeTimeProvider();
        using var service = new MidiVolumeControlService(backend, applier, timeProvider: time);

        // Dormant when empty
        Assert.False(backend.IsActive);
        Assert.Empty(time.CreatedTimers);

        service.UpdateMappings(
        [
            new MidiVolumeMapping { Id = "m1", Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput, MinPercent = 0, MaxPercent = 100 },
            new MidiVolumeMapping { Id = "m2", Control = "Midi:Ch2:PitchBend", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "Spotify.exe", MinPercent = 100, MaxPercent = 0 },
            new MidiVolumeMapping { Id = "m3", Control = "Midi:Ch1:CC16", TargetKind = MidiVolumeTargetKind.DefaultInput, Mode = MidiVolumeControlMode.RelativeTwosComplement, RelativeStepPercent = 2.5f },
        ]);

        Assert.True(backend.IsActive);
        Assert.Empty(time.CreatedTimers); // Still zero idle timers before movement!

        // Rapid CC7 sweep coalesces into a single flush with latest value (100%)
        backend.EmitControlChange(1, 1, 7, 20);
        backend.EmitControlChange(1, 1, 7, 64);
        backend.EmitControlChange(1, 1, 7, 127);

        // Inverted Pitch Bend at 0 => 100%, at 16383 => 0%
        backend.EmitShortMessage(1, FakeMidiInputBackend.PackMessage(0xE1, 127, 127));

        // Multiple relative encoder ticks coalesce into a single delta (+2.5 + 2.5 - 2.5 = +2.5%)
        backend.EmitControlChange(1, 1, 16, 1);
        backend.EmitControlChange(1, 1, 16, 1);
        backend.EmitControlChange(1, 1, 16, 127);

        FakeTimeProvider.FakeTimer flushTimer = Assert.Single(time.CreatedTimers);
        Assert.True(flushTimer.IsArmed);
        flushTimer.Fire();

        Assert.Equal(2, applier.AbsoluteCalls.Count);
        Assert.Contains(applier.AbsoluteCalls, static c => c.Target == MidiVolumeTargetKind.MasterOutput && Math.Abs(c.Percent - 100f) < 0.01f);
        Assert.Contains(applier.AbsoluteCalls, static c => c.Target == MidiVolumeTargetKind.Application && c.AppName == "Spotify" && Math.Abs(c.Percent - 0f) < 0.01f);

        (MidiVolumeTargetKind relTarget, _, float relDelta, _, _) = Assert.Single(applier.RelativeCalls);
        Assert.Equal(MidiVolumeTargetKind.DefaultInput, relTarget);
        Assert.Equal(2.5f, relDelta, precision: 3);

        // Live Learn captures control without queuing volume changes
        MidiContinuousControl? learned = null;
        service.BeginLearn(c => learned = c, continuous: false);
        backend.EmitControlChange(1, 4, 21, 80);
        Assert.Equal(new MidiContinuousControl(MidiContinuousKind.ControlChange, 4, 21), learned);
        service.FlushNowForTests();
        Assert.Equal(2, applier.AbsoluteCalls.Count);
    }

    [Fact]
    public void HotkeyService_EndToEndSharedMidiHub_DrivesTriggersAndVolumeControlsSimultaneously()
    {
        var physical = new FakeMidiInputBackend { OpenPortCount = 1 };
        var applier = new FakeMidiVolumeApplier();
        var time = new FakeTimeProvider();
        var session = new HotkeyCaptureSession(static _ => false);
        long ticks = 1_000_000_000;
        var dispatcher = new HotkeyDispatchCoordinator(Logger.Instance, () => ticks += TimeSpan.TicksPerSecond, static w => w());

        using var service = new HotkeyService(
            hotkeyParser: null,
            dispatchCoordinator: dispatcher,
            registerHotKeyInvoker: static (_, _, _, _) => new HotkeyOsRegistrationResult(true),
            unregisterHotKeyInvoker: static (_, _) => { },
            captureSession: session,
            midiInputBackend: physical,
            midiTimeProvider: time,
            midiVolumeApplier: applier);

        service.InitializeInfrastructure();
        Assert.False(physical.IsActive);

        int muteHits = 0;
        service.OnMuteMicPressed += () => muteHits++;
        Assert.True(service.RegisterMuteHotkeys("Midi:Ch1:Note36", "", ""));
        service.UpdateMidiVolumeMappings(
        [
            new MidiVolumeMapping { Id = "master", Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput },
        ]);

        // Physical backend opened only once for both MIDI shortcut triggers and continuous volume mappings.
        Assert.True(physical.IsActive);
        Assert.Equal(1, physical.ActivationCount);

        HotkeyRuntimeSnapshot snap = service.CaptureRuntimeSnapshot();
        Assert.True(snap.MidiActive);
        Assert.Equal(1, snap.MidiBindingCount);
        Assert.Equal(1, snap.MidiVolumeMappingCount);
        Assert.Equal(1, snap.MidiOpenPortCount);

        // Pad triggers Mute Mic AND fader moves Master Volume on the same shared MIDI port
        physical.EmitNoteOn(1, 1, 36, 127);
        physical.EmitControlChange(1, 1, 7, 64);
        service.MidiVolumeHostForTests!.FlushNowForTests();

        Assert.Equal(1, muteHits);
        (MidiVolumeTargetKind volTarget, _, float volPercent) = Assert.Single(applier.AbsoluteCalls);
        Assert.Equal(MidiVolumeTargetKind.MasterOutput, volTarget);
        Assert.InRange(volPercent, 50f, 51f);

        // UnregisterAllHotkeys returns shared backend to 100% dormant
        service.UnregisterAllHotkeys();
        Assert.False(physical.IsActive);
        Assert.Equal(1, physical.DeactivationCount);
    }

    [Fact]
    public void SettingsValidation_NormalizesAndValidatesMidiVolumeMappings()
    {
        var settings = new Settings();
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "",
            Control = "midi:c1:control7",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "  Spotify.exe ",
            MinPercent = 0f,
            MaxPercent = 100f,
            RelativeStepPercent = 2.5f,
        });

        SettingsValidationService.Normalize(settings);
        MidiVolumeMapping normalized = Assert.Single(settings.Hotkeys.Volume.MidiControls);
        Assert.False(string.IsNullOrWhiteSpace(normalized.Id));
        Assert.Equal("Midi:Ch1:CC7", normalized.Control);
        Assert.Equal("Spotify", normalized.TargetAppName);
        Assert.Equal(0f, normalized.MinPercent);
        Assert.Equal(100f, normalized.MaxPercent);
        Assert.Equal(2.5f, normalized.RelativeStepPercent);
        Assert.False(SettingsCommitValidator.Validate(settings).HasBlockingIssues);

        // Out-of-range numeric bounds are preserved by Normalize so commit/import validation rejects them instead of silently clamping
        var outOfRange = new Settings();
        outOfRange.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "oob",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MasterOutput,
            MinPercent = -5f,
            MaxPercent = 120f,
            RelativeStepPercent = 50f,
        });
        SettingsValidationService.Normalize(outOfRange);
        MidiVolumeMapping preserved = Assert.Single(outOfRange.Hotkeys.Volume.MidiControls);
        Assert.Equal(-5f, preserved.MinPercent);
        Assert.Equal(120f, preserved.MaxPercent);
        Assert.Equal(50f, preserved.RelativeStepPercent);
        SettingsCommitValidationResult outOfRangeResult = SettingsCommitValidator.Validate(outOfRange);
        Assert.True(outOfRangeResult.HasBlockingIssues);
        Assert.Contains(outOfRangeResult.BlockingMessages, static m => m.Contains("invalid range", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(outOfRangeResult.BlockingMessages, static m => m.Contains("invalid relative step", StringComparison.OrdinalIgnoreCase));

        // Invalid control and missing target app block commit
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Control = "Midi:Ch1:Note36",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "",
        });

        SettingsCommitValidationResult invalid = SettingsCommitValidator.Validate(settings);
        Assert.True(invalid.HasBlockingIssues);
        Assert.Contains(invalid.BlockingMessages, static m => m.Contains("invalid MIDI control", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invalid.BlockingMessages, static m => m.Contains("no app process name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SettingsValidation_DetectsMidiTriggerAndVolumeMappingConflictsDuplicatesRangeAndPitchBendRelative()
    {
        var settings = new Settings();
        settings.Hotkeys.Mute.Mic = "Midi:Ch1:CC7";
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "m1",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MasterOutput,
            Mode = MidiVolumeControlMode.Absolute,
            MinPercent = 50f,
            MaxPercent = 50f,
        });
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "m2",
            Control = "Midi:Any:CC7",
            TargetKind = MidiVolumeTargetKind.MasterOutput,
            Mode = MidiVolumeControlMode.Absolute,
            MinPercent = 0f,
            MaxPercent = 100f,
        });
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "m3",
            Control = "Midi:Ch1:PitchBend",
            TargetKind = MidiVolumeTargetKind.DefaultInput,
            Mode = MidiVolumeControlMode.RelativeTwosComplement,
            RelativeStepPercent = 2f,
        });

        SettingsCommitValidationResult result = SettingsCommitValidator.Validate(settings);
        Assert.True(result.HasBlockingIssues);
        Assert.Contains(result.BlockingMessages, static m => m.Contains("Duplicate hotkey", StringComparison.OrdinalIgnoreCase) && m.Contains("MIDI volume control", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.BlockingMessages, static m => m.Contains("invalid range", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.BlockingMessages, static m => m.Contains("duplicates MIDI volume control", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.BlockingMessages, static m => m.Contains("Pitch Bend with relative mode", StringComparison.OrdinalIgnoreCase));

        // Same CC mapped to two DIFFERENT targets ("gang fader") is allowed
        var gangSettings = new Settings();
        gangSettings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "g1",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "Spotify",
        });
        gangSettings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "g2",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.Application,
            TargetAppName = "Discord",
        });
        Assert.False(SettingsCommitValidator.Validate(gangSettings).HasBlockingIssues);
    }

    [Fact]
    public void MidiVolumeControlService_RateLimitsMidFlushUpdatesAndSuppressesTrailingPostLearnPackets()
    {
        var backend = new FakeMidiInputBackend();
        var time = new FakeTimeProvider();
        int applyCount = 0;
        bool injectDuringFirstApply = true;
        var applier = new CallbackMidiVolumeApplier((target, app, percent) =>
        {
            applyCount++;
            if (injectDuringFirstApply)
            {
                injectDuringFirstApply = false;
                backend.EmitControlChange(1, 1, 7, 127);
            }
        });
        using var service = new MidiVolumeControlService(backend, applier, timeProvider: time);

        service.UpdateMappings(
        [
            new MidiVolumeMapping { Id = "m1", Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput },
        ]);

        // Initial packet arms 25ms flush timer; packet injected DURING apply must NOT spin immediately—it re-arms timer.
        backend.EmitControlChange(1, 1, 7, 64);
        FakeTimeProvider.FakeTimer flushTimer = Assert.Single(time.CreatedTimers);
        flushTimer.Fire();
        Assert.Equal(1, applyCount);
        Assert.True(flushTimer.IsArmed);

        flushTimer.Fire();
        Assert.Equal(2, applyCount);
        Assert.False(flushTimer.IsArmed);

        // One-shot Learn suppresses trailing packets from the same fader until PostLearnSuppressionWindow elapses.
        MidiContinuousControl? learned = null;
        service.BeginLearn(c => learned = c, continuous: false);
        backend.EmitControlChange(1, 1, 7, 100);
        Assert.Equal(new MidiContinuousControl(MidiContinuousKind.ControlChange, 1, 7), learned);

        // Trailing packets right after Learn are suppressed
        backend.EmitControlChange(1, 1, 7, 10);
        Assert.False(flushTimer.IsArmed);
        service.FlushNowForTests();
        Assert.Equal(2, applyCount);

        // Once suppression window elapses, normal control resumes
        time.Advance(MidiVolumeControlService.PostLearnSuppressionWindow + TimeSpan.FromMilliseconds(50));
        backend.EmitControlChange(1, 1, 7, 10);
        Assert.True(flushTimer.IsArmed);
        flushTimer.Fire();
        Assert.Equal(3, applyCount);
    }

    [Fact]
    public void MidiVolumeMappingDraftViewModel_PreservesTypingAndSurfacesInlineValidation()
    {
        var draft = new MidiVolumeMappingDraftViewModel(
            new MidiVolumeMapping { Control = "", TargetKind = MidiVolumeTargetKind.MasterOutput },
            LocalizationService.Default,
            static () => { },
            static _ => { },
            static _ => { })
        {
            // Typing partial text must not rewrite Control mid-keystroke
            Control = "Ch1:Pitch",
        };
        Assert.Equal("Ch1:Pitch", draft.Control);
        draft.NormalizeControl();
        Assert.Equal("Midi:Ch1:PitchBend", draft.Control);

        // Invalid numeric text surfaces inline error and preserves NaN in ToModel() for active mode
        draft.MinPercentText = "abc";
        Assert.True(draft.HasValidationError);
        Assert.True(float.IsNaN(draft.ToModel().MinPercent));

        // Switching PitchBend to Relative flags inline error; switching to a CC clears it and emits finite defaults for hidden Min/Max
        draft.Mode = MidiVolumeControlMode.RelativeTwosComplement;
        Assert.True(draft.HasValidationError);
        draft.Control = "Midi:Ch1:CC7";
        draft.RelativeStepPercentText = "2,5";
        Assert.False(draft.HasValidationError);
        MidiVolumeMapping relativeModel = draft.ToModel();
        Assert.True(float.IsFinite(relativeModel.MinPercent));
        Assert.True(float.IsFinite(relativeModel.MaxPercent));
        Assert.Equal(2.5f, relativeModel.RelativeStepPercent, precision: 3);

        // Two-decimal values round-trip without false unsaved-change drift
        var roundTripDraft = new MidiVolumeMappingDraftViewModel(
            new MidiVolumeMapping { Control = "Midi:Ch1:CC7", Mode = MidiVolumeControlMode.RelativeTwosComplement, RelativeStepPercent = 2.25f },
            LocalizationService.Default,
            static () => { },
            static _ => { },
            static _ => { });
        Assert.Equal("2.25", roundTripDraft.RelativeStepPercentText);
        Assert.True(MidiVolumeMappingDraftViewModel.AreEquivalent(
            [roundTripDraft.ToModel()],
            [new MidiVolumeMapping { Control = "Midi:Ch1:CC7", Mode = MidiVolumeControlMode.RelativeTwosComplement, RelativeStepPercent = 2.25f }]));
    }

    [Fact]
    public void MidiVolumeControlService_DeduplicatesRepeatedEndpointWrites()
    {
        var backend = new FakeMidiInputBackend();
        var applier = new FakeMidiVolumeApplier();
        var time = new FakeTimeProvider();
        using var service = new MidiVolumeControlService(backend, applier, timeProvider: time);

        service.UpdateMappings([new MidiVolumeMapping { Id = "m1", Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput }]);

        // First CC=127 snaps to 100%
        backend.EmitControlChange(1, 1, 7, 127);
        FakeTimeProvider.FakeTimer flushTimer = Assert.Single(time.CreatedTimers);
        flushTimer.Fire();
        Assert.Single(applier.AbsoluteCalls);

        // Identical repeat CC=127 must NOT re-arm the flush timer
        backend.EmitControlChange(1, 1, 7, 127);
        Assert.False(flushTimer.IsArmed);
    }

    [Fact]
    public void RelativeSignBit_DecodesSignMagnitudeAndDrivesVolumeControlService()
    {
        Assert.Equal(0, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 0));
        Assert.Equal(1, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 1));
        Assert.Equal(3, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 3));
        Assert.Equal(63, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 63));
        Assert.Equal(0, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 64));
        Assert.Equal(-1, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 65));
        Assert.Equal(-3, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 67));
        Assert.Equal(-63, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 127));
        Assert.Equal(0, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, -1));
        Assert.Equal(0, MidiContinuousControlSyntax.DecodeRelativeSteps(MidiVolumeControlMode.RelativeSignBit, 128));

        var backend = new FakeMidiInputBackend();
        var applier = new FakeMidiVolumeApplier();
        var time = new FakeTimeProvider();
        using var service = new MidiVolumeControlService(backend, applier, timeProvider: time);

        service.UpdateMappings(
        [
            new MidiVolumeMapping
            {
                Id = "sb1",
                Control = "Midi:Ch1:CC21",
                TargetKind = MidiVolumeTargetKind.MasterOutput,
                Mode = MidiVolumeControlMode.RelativeSignBit,
                RelativeStepPercent = 2.5f,
            },
        ]);

        // +3 steps (+7.5%) then -1 step (-2.5%) coalesced -> net +5.0%
        backend.EmitControlChange(1, 1, 21, 3);
        backend.EmitControlChange(1, 1, 21, 65);
        backend.EmitControlChange(1, 1, 21, 64); // no-op
        service.FlushNowForTests();

        var (target, _, delta, _, _) = Assert.Single(applier.RelativeCalls);
        Assert.Equal(MidiVolumeTargetKind.MasterOutput, target);
        Assert.Equal(5f, delta, precision: 3);
    }

    [Fact]
    public void MidiPortFilter_EvaluatesIncludeExcludePrecedenceAndNormalizes()
    {
        // Empty filters allow everything
        Assert.True(MidiPortFilter.ShouldOpenPort("KORG nanoKONTROL2", null, null));
        Assert.True(MidiPortFilter.ShouldOpenPort("Arturia KeyLab", [], []));

        // Include-only opens matching substrings case-insensitively
        string[] include = ["nanokontrol", "x-touch"];
        Assert.True(MidiPortFilter.ShouldOpenPort("KORG nanoKONTROL2", include, null));
        Assert.True(MidiPortFilter.ShouldOpenPort("X-TOUCH MINI", include, null));
        Assert.False(MidiPortFilter.ShouldOpenPort("Arturia KeyLab 61", include, null));
        Assert.False(MidiPortFilter.ShouldOpenPort("", include, null));

        // Exclude-only blocks matching substrings
        string[] exclude = ["keylab", "loopbe"];
        Assert.False(MidiPortFilter.ShouldOpenPort("Arturia KeyLab 61", null, exclude));
        Assert.False(MidiPortFilter.ShouldOpenPort("LoopBe Internal MIDI", null, exclude));
        Assert.True(MidiPortFilter.ShouldOpenPort("KORG nanoKONTROL2", null, exclude));

        // Exclude overrides include when both match
        Assert.False(MidiPortFilter.ShouldOpenPort("KORG nanoKONTROL2", ["korg"], ["nanokontrol"]));
        Assert.True(MidiPortFilter.ShouldOpenPort("KORG microKEY", ["korg"], ["nanokontrol"]));

        // Parse, normalize, deduplicate, and format
        List<string> parsed = MidiPortFilter.ParsePatternList("  nanoKONTROL2 , , X-Touch, NANOKONTROL2 \n LoopBe ");
        Assert.Equal(["nanoKONTROL2", "X-Touch", "LoopBe"], parsed);
        Assert.Equal("nanoKONTROL2, X-Touch, LoopBe", MidiPortFilter.FormatPatternList(parsed));
        Assert.True(MidiPortFilter.AreEquivalent(parsed, ["nanokontrol2", "x-touch", "loopbe"]));
        Assert.False(MidiPortFilter.AreEquivalent(parsed, ["nanoKONTROL2"]));
    }

    [Fact]
    public void MidiInputHub_SetPortFilter_ForwardsWithoutWakingDormantBackend()
    {
        var backend = new FakeMidiInputBackend();
        using var hub = new MidiInputHub(backend);

        hub.SetPortFilter(["nanoKONTROL2"], ["KeyLab"]);
        Assert.False(hub.IsActive);
        Assert.False(backend.IsActive);
        Assert.Equal(0, backend.ActivationCount);
        Assert.Equal(1, backend.PortFilterUpdateCount);
        Assert.Equal(["nanoKONTROL2"], backend.LastIncludedPorts);
        Assert.Equal(["KeyLab"], backend.LastExcludedPorts);

        // Real WinMmMidiInputBackend also stays dormant when filter is updated before activation
        using var realBackend = new WinMmMidiInputBackend();
        realBackend.SetPortFilter(["nanoKONTROL2"], ["KeyLab"]);
        Assert.Equal((0, 0), realBackend.CapturePassiveStatus());
    }

    [Fact]
    public void AppSettingsEffectsCoordinator_DetectsMidiVolumeAndPortFilterOnlyChanges()
    {
        var baseline = new Settings();

        var portFilterChanged = baseline.Clone();
        portFilterChanged.Hotkeys.Midi.ExcludedPorts = ["KeyLab"];
        Assert.True(AppSettingsEffectsCoordinator.HaveGlobalHotkeysChanged(baseline, portFilterChanged));

        var includeFilterChanged = baseline.Clone();
        includeFilterChanged.Hotkeys.Midi.IncludedPorts = ["nanoKONTROL2"];
        Assert.True(AppSettingsEffectsCoordinator.HaveGlobalHotkeysChanged(baseline, includeFilterChanged));

        var midiVolumeChanged = baseline.Clone();
        midiVolumeChanged.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping
        {
            Id = "m1",
            Control = "Midi:Ch1:CC7",
            TargetKind = MidiVolumeTargetKind.MasterOutput,
        });
        Assert.True(AppSettingsEffectsCoordinator.HaveGlobalHotkeysChanged(baseline, midiVolumeChanged));

        Assert.False(AppSettingsEffectsCoordinator.HaveGlobalHotkeysChanged(baseline, baseline.Clone()));
    }

    [Fact]
    public void WinMmMidiInputBackend_EnumerateInputPortNames_SucceedsWithoutWakingDormantBackend()
    {
        IReadOnlyList<string> ports = WinMmMidiInputBackend.EnumerateInputPortNames();
        Assert.NotNull(ports);
        Assert.All(ports, static name => Assert.False(string.IsNullOrWhiteSpace(name)));
    }

    [Fact]
    public void SettingsEditorViewModel_DetectMidiPorts_FormatsAndRelocalizesOnDemand()
    {
        var localization = new LocalizationService();
        localization.SetLanguage("en");
        IReadOnlyList<string> simulatedPorts = [];

        using var hotkeys = new HotkeyService(null, null, midiInputBackend: new FakeMidiInputBackend());
        var editor = new SettingsEditorViewModel(
            hotkeys,
            localization,
            [],
            new HotkeyViewModel(),
            new HotkeyViewModel(),
            new HotkeyViewModel(),
            new HotkeyViewModel(),
            new SettingsEditorCallbacks(
                GetCachedSettings: static () => new Settings(),
                GetLiveTheme: static () => AppTheme.System,
                GetLiveRunAtStartup: static () => false,
                GetOutputHotkeysEnabled: static () => true,
                GetInputHotkeysEnabled: static () => true,
                GetRoutines: static () => [],
                SuppressAutoSave: static () => new NoOpDisposable(),
                OnLanguageChanged: static () => { },
                ReportHotkeyAvailability: static () => { },
                QueueSettingsFeedbackRefresh: static () => { },
                NotifyPushToTalkModeChanged: static _ => { },
                SetUpdatesEnabled: static _ => { },
                GetLiveMirroredState: static () => (true, true, true, OverlayPosition.TopRight, "3"),
                EnumerateMidiPorts: () => simulatedPorts));

        // Nothing enumerated passively before user clicks Detect
        Assert.False(editor.HasDetectedMidiPortsSummary);
        Assert.Equal(string.Empty, editor.DetectedMidiPortsSummary);

        // Empty result
        editor.DetectMidiPortsCommand.Execute(null);
        Assert.True(editor.HasDetectedMidiPortsSummary);
        Assert.Contains("No MIDI input ports", editor.DetectedMidiPortsSummary, StringComparison.Ordinal);

        // Non-empty ports formatted cleanly and re-localized when switching language
        simulatedPorts = [" KORG nanoKONTROL2 ", "", "Arturia KeyLab 61"];
        editor.DetectMidiPortsCommand.Execute(null);
        Assert.Equal("Detected MIDI ports: KORG nanoKONTROL2, Arturia KeyLab 61", editor.DetectedMidiPortsSummary);

        editor.LoadLanguage("es");
        Assert.Equal("Puertos MIDI detectados: KORG nanoKONTROL2, Arturia KeyLab 61", editor.DetectedMidiPortsSummary);

        // Faders & knobs and Port filter auto-expand independently based on their own configured state
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        Assert.False(editor.SettingsMidiPortFilterExpanded);
        editor.SettingsMidiExcludedPortsDraft = "KeyLab";
        Assert.Equal("Puertos MIDI detectados: KORG nanoKONTROL2, Arturia KeyLab 61 (filtrado)", editor.DetectedMidiPortsSummary);
        editor.RefreshHotkeyExpansionState();
        Assert.False(editor.SettingsMidiVolumeControlsExpanded);
        Assert.True(editor.SettingsMidiPortFilterExpanded);

        // Collapsing Faders & knobs cancels active Learn and releases capture suspension;
        // eligible detected ports must NOT falsely report AllPortsFiltered even while ports open asynchronously
        editor.AddMidiVolumeControlCommand.Execute(null);
        MidiVolumeMappingDraftViewModel row = Assert.Single(editor.SettingsMidiVolumeControlsDraft);
        row.ToggleLearnCommand.Execute(null);
        Assert.True(editor.IsMidiVolumeLearning);
        Assert.Equal(localization["Ui_MidiListening"], row.ControlDisplay);
        editor.SettingsMidiVolumeControlsExpanded = false;
        Assert.False(editor.IsMidiVolumeLearning);
        Assert.False(row.IsLearning);

        // With zero detected ports, Learn surfaces the NoPortsDetected hint
        simulatedPorts = [];
        row.ToggleLearnCommand.Execute(null);
        Assert.Equal(localization["Ui_MidiListeningNoPorts"], row.ControlDisplay);
        editor.CancelMidiVolumeLearn();

        // AddMidiVolumeControlCommand caps at MaxMidiVolumeControls (64)
        for (int i = editor.SettingsMidiVolumeControlsDraft.Count; i < AppConstants.Limits.MaxMidiVolumeControls; i++)
        {
            Assert.True(editor.AddMidiVolumeControlCommand.CanExecute(null));
            editor.AddMidiVolumeControlCommand.Execute(null);
        }

        Assert.Equal(AppConstants.Limits.MaxMidiVolumeControls, editor.SettingsMidiVolumeControlsDraft.Count);
        Assert.False(editor.AddMidiVolumeControlCommand.CanExecute(null));
    }

    [Fact]
    public void MidiVolumeControlService_DoesNotPoisonDeadbandOnSkippedFlush_DeduplicatesIds_AndFiltersLearnJitter()
    {
        var backend = new FakeMidiInputBackend();
        var applier = new FakeMidiVolumeApplier();
        var time = new FakeTimeProvider();
        bool suspended = false;
        bool desktopActive = true;
        using var service = new MidiVolumeControlService(
            backend,
            applier,
            timeProvider: time,
            isSuspended: () => suspended,
            isInputDesktopActive: () => desktopActive);

        // Duplicate mapping IDs still keep deadbands isolated across distinct controls/targets
        service.UpdateMappings(
        [
            new MidiVolumeMapping { Id = "dup", Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput },
            new MidiVolumeMapping { Id = "dup", Control = "Midi:Ch1:CC8", TargetKind = MidiVolumeTargetKind.DefaultInput },
        ]);

        // Queue CC7 = 127 (100%), then suspend before flush fires -> flush is skipped and deadband must NOT record 100%
        backend.EmitControlChange(1, 1, 7, 127);
        suspended = true;
        service.FlushNowForTests();
        Assert.Empty(applier.AbsoluteCalls);

        // After resuming, sending CC7 = 127 again must still apply!
        suspended = false;
        backend.EmitControlChange(1, 1, 7, 127);
        service.FlushNowForTests();
        Assert.Single(applier.AbsoluteCalls);

        // Second mapping with duplicate raw Id="dup" is NOT suppressed by CC7's 100% deadband
        backend.EmitControlChange(1, 1, 8, 127);
        service.FlushNowForTests();
        Assert.Equal(2, applier.AbsoluteCalls.Count);

        // Jitter-filtered Learn ignores +/-1 LSB analog pot oscillation, notifies on Note On, and commits on >=2 delta or repeated relative tick
        MidiContinuousControl? learned = null;
        int unsupportedHints = 0;
        service.BeginLearn(c => learned = c, continuous: false, filterJitter: true, onUnsupportedMessage: () => unsupportedHints++);

        backend.EmitShortMessage(1, 0x000000F8); // MIDI Clock -> ignored (not unsupported hint)
        Assert.Equal(0, unsupportedHints);
        backend.EmitNoteOn(1, 1, 36, 100); // Note On -> triggers unsupported hint
        Assert.Equal(1, unsupportedHints);

        backend.EmitControlChange(1, 1, 7, 64);
        backend.EmitControlChange(1, 1, 7, 65);
        backend.EmitControlChange(1, 1, 7, 64);
        backend.EmitControlChange(1, 1, 7, 65);
        Assert.Null(learned); // ±1 LSB jitter ignored

        backend.EmitControlChange(1, 1, 7, 66); // delta 2 from baseline 64 -> commits!
        Assert.Equal(new MidiContinuousControl(MidiContinuousKind.ControlChange, 1, 7), learned);

        // Relative encoder (consecutive identical non-zero value) commits on 2nd tick; repeated zero resets do not hijack Learn
        learned = null;
        service.BeginLearn(c => learned = c, continuous: false, filterJitter: true);
        backend.EmitControlChange(1, 2, 17, 0);
        backend.EmitControlChange(1, 2, 17, 0);
        Assert.Null(learned);
        backend.EmitControlChange(1, 2, 16, 1);
        Assert.Null(learned);
        backend.EmitControlChange(1, 2, 16, 1);
        Assert.Equal(new MidiContinuousControl(MidiContinuousKind.ControlChange, 2, 16), learned);

        // NormalizeAppName strips quotes and full executable paths
        Assert.Equal("Spotify", MidiVolumeControlService.NormalizeAppName("\"C:\\Users\\test\\Spotify.exe\""));
        Assert.Equal("Discord", MidiVolumeControlService.NormalizeAppName("C:/Program Files/Discord/Discord.exe"));
    }

    [Fact]
    public void SettingsValidationService_DeduplicatesMidiVolumeMappingIds_AndRoutineEditorFlagsMidiVolumeCcConflicts()
    {
        var settings = new Settings();
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping { Id = "same-id", Control = "Midi:Any:CC7", TargetKind = MidiVolumeTargetKind.MasterOutput });
        settings.Hotkeys.Volume.MidiControls.Add(new MidiVolumeMapping { Id = "same-id", Control = "Midi:Ch1:CC8", TargetKind = MidiVolumeTargetKind.DefaultInput });

        SettingsValidationService.Normalize(settings);
        Assert.Equal(2, settings.Hotkeys.Volume.MidiControls.Count);
        Assert.NotEqual(
            settings.Hotkeys.Volume.MidiControls[0].Id,
            settings.Hotkeys.Volume.MidiControls[1].Id,
            StringComparer.OrdinalIgnoreCase);

        HashSet<string> reserved = SettingsEditorViewModel.BuildAssignedHotkeyKeySet(settings);
        List<MidiContinuousControl> reservedVolumeCcs = SettingsEditorViewModel.BuildAssignedMidiVolumeCcControls(settings);
        Assert.Contains("Midi:Any:CC7", reserved);
        Assert.Contains("Midi:Ch1:CC8", reserved);

        using var routineVm = new RoutineEditorViewModel(
            [],
            [],
            reservedHotkeyKeys: reserved,
            reservedMidiVolumeControls: reservedVolumeCcs);
        routineVm.EditorHotkey.LoadFromString("Midi:Ch3:CC7"); // Channel 3 overlaps Any:CC7 volume control
        Assert.True(routineVm.HasHotkeyConflict);

        routineVm.EditorHotkey.LoadFromString("Midi:Ch3:CC8"); // Channel 3 does not overlap Ch1:CC8
        Assert.False(routineVm.HasHotkeyConflict);
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class CallbackMidiVolumeApplier(Action<MidiVolumeTargetKind, string, float> onAbsolute) : IMidiVolumeTargetApplier
    {
        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) =>
            onAbsolute(targetKind, targetAppName, percent);

        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent)
        {
        }
    }
}
