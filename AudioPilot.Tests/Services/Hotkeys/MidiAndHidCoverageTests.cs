using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Tests.Services.Hotkeys;

public sealed class MidiAndHidCoverageTests
{
    private sealed class RecordingApplier : IMidiVolumeTargetApplier
    {
        public List<float> Applied { get; } = [];
        public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) => Applied.Add(percent);
        public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent) => Applied.Add(deltaPercent);
    }

    private sealed class StubMidiBackend : IMidiInputBackend
    {
        public bool IsActive { get; private set; }
        public MidiInputState State => IsActive ? ListenerState : MidiInputState.Idle;
        internal MidiInputState ListenerState { get; set; } = MidiInputState.Running;
        internal Func<Task>? ReadInitialScan { get; set; }
        public Task InitialScan => ReadInitialScan?.Invoke() ?? Task.CompletedTask;
        internal Action? OnStart { get; set; }
        public int OpenPortCount { get; set; } = 2;
        public int BusyPortCount { get; set; } = 1;
        public bool ThrowOnSetActive { get; set; }
        public bool Disposed { get; private set; }
        public IReadOnlyList<string> LastIncluded { get; private set; } = [];
        public IReadOnlyList<string> LastExcluded { get; private set; } = [];

        public event Action<int, uint>? ShortMessageReceived;
        public event Action<int>? PortClosed;

        public void SetActive(bool active)
        {
            if (active) OnStart?.Invoke();
            if (ThrowOnSetActive) throw new InvalidOperationException("Simulated backend activation failure.");
            IsActive = active;
        }

        public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus() => IsActive ? (OpenPortCount, BusyPortCount) : (0, 0);

        public void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts)
        {
            LastIncluded = includedPorts != null ? [.. includedPorts] : [];
            LastExcluded = excludedPorts != null ? [.. excludedPorts] : [];
        }

        public void EmitShort(int portId, uint raw) => ShortMessageReceived?.Invoke(portId, raw);
        public void EmitClosed(int portId) => PortClosed?.Invoke(portId);
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void GenericHidGamepadReportParser_CoversAllButtonsHatsTriggersLogicalDecodingAndGuards()
    {
        // All 18 standard gamepad buttons + unknown page/usage.
        GamepadButtons[] expectedButtons =
        [
            GamepadButtons.A, GamepadButtons.B, GamepadButtons.X, GamepadButtons.Y,
            GamepadButtons.LB, GamepadButtons.RB, GamepadButtons.LT, GamepadButtons.RT,
            GamepadButtons.Back, GamepadButtons.Start, GamepadButtons.LS, GamepadButtons.RS,
            GamepadButtons.Guide, GamepadButtons.Touchpad, GamepadButtons.L4, GamepadButtons.R4,
            GamepadButtons.L5, GamepadButtons.R5,
        ];
        for (ushort i = 1; i <= 18; i++)
        {
            Assert.Equal(expectedButtons[i - 1], GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageButton, i));
        }

        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageConsumer, 0x0001));
        Assert.Equal(GamepadButtons.DPadUp, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadUp));
        Assert.Equal(GamepadButtons.DPadDown, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadDown));
        Assert.Equal(GamepadButtons.DPadRight, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadRight));
        Assert.Equal(GamepadButtons.DPadLeft, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageDPadLeft));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.MapButtonUsage(GenericHidGamepadReportParser.UsagePageGenericDesktop, 0xFFFF));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.MapButtonUsage(0x00FF, 1));

        // 8-way hat switch (0..7) all 8 directions + out of range.
        Assert.Equal(GamepadButtons.DPadUp, GenericHidGamepadReportParser.DecodeHatSwitch(0, 0, 7));
        Assert.Equal(GamepadButtons.DPadUp | GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(1, 0, 7));
        Assert.Equal(GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(2, 0, 7));
        Assert.Equal(GamepadButtons.DPadDown | GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(3, 0, 7));
        Assert.Equal(GamepadButtons.DPadDown, GenericHidGamepadReportParser.DecodeHatSwitch(4, 0, 7));
        Assert.Equal(GamepadButtons.DPadDown | GamepadButtons.DPadLeft, GenericHidGamepadReportParser.DecodeHatSwitch(5, 0, 7));
        Assert.Equal(GamepadButtons.DPadLeft, GenericHidGamepadReportParser.DecodeHatSwitch(6, 0, 7));
        Assert.Equal(GamepadButtons.DPadUp | GamepadButtons.DPadLeft, GenericHidGamepadReportParser.DecodeHatSwitch(7, 0, 7));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(8, 0, 7));

        // 4-way hat switch (1..4) all 4 directions + invalid / unsupported ranges.
        Assert.Equal(GamepadButtons.DPadUp, GenericHidGamepadReportParser.DecodeHatSwitch(1, 1, 4));
        Assert.Equal(GamepadButtons.DPadRight, GenericHidGamepadReportParser.DecodeHatSwitch(2, 1, 4));
        Assert.Equal(GamepadButtons.DPadDown, GenericHidGamepadReportParser.DecodeHatSwitch(3, 1, 4));
        Assert.Equal(GamepadButtons.DPadLeft, GenericHidGamepadReportParser.DecodeHatSwitch(4, 1, 4));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(0, 1, 4));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(0, 5, 5));
        Assert.Equal(GamepadButtons.None, GenericHidGamepadReportParser.DecodeHatSwitch(2, 0, 5));

        // Trigger threshold and signed logical decoding (8-bit, 32-bit, invalid span).
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(100, 10, 10));
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(0, 0, 255));
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(127, 0, 255));
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(128, 0, 255));
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(300, 0, 255));
        Assert.Equal(-128, GenericHidGamepadReportParser.DecodeLogicalValue(0x80u, -128, 8));
        Assert.Equal(-1, GenericHidGamepadReportParser.DecodeLogicalValue(0xFFFFFFFFu, -100, 32));
        Assert.False(GenericHidGamepadReportParser.IsTriggerPressed(0x80u, -128, 127, 8));
        Assert.True(GenericHidGamepadReportParser.IsTriggerPressed(0x00u, -128, 127, 8));

        // IsXInputDevicePath edge cases (prefix mismatch, non-hex, extra chars, second occurrence valid).
        Assert.False(GenericHidGamepadReportParser.IsXInputDevicePath("   "));
        Assert.False(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_045E_IG_00&IG_ZZ&IG_001"));
        Assert.True(GenericHidGamepadReportParser.IsXInputDevicePath(@"\\?\HID#VID_045E_IG_ZZ#IG_0A"));

        // Report ID masking (<64 vs >=64) and descriptor guards.
        ulong mask = 0;
        bool unmasked = false;
        GenericHidGamepadReportParser.RecordAllowedReportId(64, ref mask, ref unmasked);
        Assert.True(unmasked);
        Assert.Equal(0ul, mask);

        var unsupported = new GenericHidGamepadDescriptor(0, false, false, 0, 0, 0, false, 0, 0, 0, false, 0, 0, 0);
        Assert.False(unsupported.HasSupportedInput);
        Assert.False(GenericHidGamepadReportParser.TryInspectPreparsedData([], out _));
        Assert.False(GenericHidGamepadReportParser.TryParseReport([], unsupported, [1], out _));
        Assert.False(GenericHidGamepadReportParser.TryParseReport([1, 2], unsupported, [1], out _));

        // Non-range ValueCaps match.
        var singleCap = new GenericHidGamepadReportParser.HidpValueCaps
        {
            UsagePage = GenericHidGamepadReportParser.UsagePageGenericDesktop,
            IsRange = 0,
            Usage = GenericHidGamepadReportParser.UsageHatSwitch,
        };
        Assert.True(GenericHidGamepadReportParser.ValueCapsMatchesUsage(in singleCap, GenericHidGamepadReportParser.UsagePageGenericDesktop, GenericHidGamepadReportParser.UsageHatSwitch));
        Assert.False(GenericHidGamepadReportParser.ValueCapsMatchesUsage(in singleCap, GenericHidGamepadReportParser.UsagePageGenericDesktop, 0x30));
    }

    [Fact]
    public async Task MidiInputHub_RecoverOnlyOnExplicitRefreshAndShareConcurrentAttempts()
    {
        int starts = 0;
        var backend = new StubMidiBackend { ThrowOnSetActive = true, OpenPortCount = 0, BusyPortCount = 0, OnStart = () => starts++ };
        using var hub = new MidiInputHub(backend);
        using var client = hub.CreateClient();
        await hub.RetryFailedInputAsync();
        Assert.Equal(0, starts);
        client.SetActive(true);
        Assert.Equal(MidiInputState.Failed, hub.State);
        Assert.Equal(MidiInputState.Failed, client.State);
        Assert.False(hub.IsActive);
        Assert.Equal((0, 0), hub.CapturePassiveStatus());
        Assert.Equal(1, starts);

        // Joining or leaving the existing demand must not keep retrying a broken driver.
        using (var second = hub.CreateClient())
        {
            second.SetActive(true);
            Assert.Equal(MidiInputState.Failed, second.State);
        }
        Assert.Equal(1, starts);

        // A failed retry does not schedule any further attempt.
        await hub.RetryFailedInputAsync();
        Assert.Equal(MidiInputState.Failed, hub.State);
        Assert.Equal(2, starts);
        backend.ThrowOnSetActive = false;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        backend.OnStart = () =>
        {
            starts++;
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        };
        Task retry = hub.RetryFailedInputAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(MidiInputState.Starting, hub.State);
            Assert.Same(retry, hub.RetryFailedInputAsync());
        }
        finally { release.Set(); }
        await retry;
        Assert.Equal(MidiInputState.Running, hub.State);
        await hub.RetryFailedInputAsync();
        Assert.Equal(3, starts);

        // Unexpected worker exit after startup must surface even while demand is unchanged.
        backend.ListenerState = MidiInputState.Failed;
        Assert.Equal(MidiInputState.Failed, hub.State);
        backend.OnStart = () => { starts++; backend.ListenerState = MidiInputState.Running; };
        await hub.RetryFailedInputAsync();
        Assert.Equal(4, starts);
        Assert.True(hub.IsActive);
        client.SetActive(false);
        await hub.RetryFailedInputAsync();
        Assert.Equal(MidiInputState.Idle, hub.State);
        Assert.Equal(4, starts);
    }

    [Fact]
    public async Task MidiInputHub_RefreshAwaitsTheFirstPortScanWithoutRestartingTheWorker()
    {
        int starts = 0;
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new StubMidiBackend
        {
            ListenerState = MidiInputState.Failed,
            OnStart = () => starts++,
            ReadInitialScan = () => { observed.TrySetResult(); return scan.Task; },
        };
        using var hub = new MidiInputHub(backend);
        using var client = hub.CreateClient();
        client.SetActive(true);
        Assert.False(observed.Task.IsCompleted);
        backend.OnStart = () => { starts++; backend.ListenerState = MidiInputState.Starting; };
        var retry = hub.RetryFailedInputAsync();
        try
        {
            await observed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(retry.IsCompleted);
            Assert.Same(retry, hub.RetryFailedInputAsync());
            Assert.Equal(MidiInputState.Starting, hub.State);
            backend.ListenerState = MidiInputState.Running;
        }
        finally { scan.TrySetResult(); }
        await retry;
        Assert.Equal(MidiInputState.Running, hub.State);
        Assert.Equal(2, starts);
    }

    [Fact]
    public void MidiInputHub_ForwardsFiltersIsolatesClientExceptionsAndDeactivatesOnDispose()
    {
        var backend = new StubMidiBackend();
        using var hub = new MidiInputHub(backend, Logger.Instance);
        Assert.Equal((0, 0), hub.CapturePassiveStatus());

        using IMidiInputBackend client1 = hub.CreateClient();
        using IMidiInputBackend client2 = hub.CreateClient();
        client1.SetPortFilter(["Launchpad"], ["LoopMIDI"]);
        Assert.Equal(["Launchpad"], backend.LastIncluded);
        Assert.Equal(["LoopMIDI"], backend.LastExcluded);

        Assert.Equal((0, 0), client1.CapturePassiveStatus());
        client1.SetActive(true);
        Assert.True(hub.IsActive);
        Assert.Equal((2, 1), hub.CapturePassiveStatus());
        Assert.Equal((2, 1), client1.CapturePassiveStatus());

        int receivedByClient2 = 0;
        int closedByClient2 = 0;
        client1.ShortMessageReceived += (_, _) => throw new InvalidOperationException("client1 boom");
        client1.PortClosed += _ => throw new InvalidOperationException("client1 close boom");
        client2.ShortMessageReceived += (_, _) => receivedByClient2++;
        client2.PortClosed += _ => closedByClient2++;

        // Inactive client2 does not receive events yet.
        backend.EmitShort(0, 0x007F3C90);
        backend.EmitClosed(0);
        Assert.Equal(0, receivedByClient2);
        Assert.Equal(0, closedByClient2);

        client2.SetActive(true);
        backend.EmitShort(0, 0x007F3C90);
        backend.EmitClosed(0);
        Assert.Equal(1, receivedByClient2);
        Assert.Equal(1, closedByClient2);

        // Disposing active clients turns backend back off; double dispose is safe.
        client1.Dispose();
        client1.Dispose();
        Assert.True(hub.IsActive);
        client2.Dispose();
        Assert.False(hub.IsActive);

        // Backend activation error is swallowed cleanly.
        backend.ThrowOnSetActive = true;
        using IMidiInputBackend client3 = hub.CreateClient();
        client3.SetActive(true);
        Assert.False(hub.IsActive);
        backend.ThrowOnSetActive = false;

        hub.Dispose();
        hub.Dispose();
        hub.SetPortFilter(["Ignored"], null);
        Assert.Equal(["Launchpad"], backend.LastIncluded);
    }

    [Fact]
    public void MidiHotkeyService_CoversHoldReleasePathsCaptureStatusAndDesktopInactiveGuard()
    {
        var backend = new StubMidiBackend();
        bool desktopActive = true;
        int holdReleasedCount = 0;
        int holdStartedCount = 0;
        List<MidiTrigger> captured = [];

        using var service = new MidiHotkeyService(
            backend,
            Logger.Instance,
            isDispatchSuspended: () => false,
            isInputDesktopActive: () => desktopActive);
        service.MicrophoneHoldStarted += (_, _) => holdStartedCount++;
        service.MicrophoneHoldReleased += () => holdReleasedCount++;

        Assert.False(service.IsActive);
        Assert.False(service.HasActiveBindings);
        Assert.Equal((false, 0, null, 0), service.CapturePassiveStatus());

        Assert.True(MidiTriggerSyntax.TryParse("Ch1:Note60", out MidiTrigger t1));
        Assert.True(MidiTriggerSyntax.TryParse("Ch1:Note61", out MidiTrigger t2));
        var ptt = new MidiHotkeyBinding(1, t1, static () => { }, "PTT", AllowRepeat: false, IsMicrophoneHold: true, HoldMutes: false);
        var htm = new MidiHotkeyBinding(2, t2, static () => { }, "HTM", AllowRepeat: false, IsMicrophoneHold: true, HoldMutes: true);
        service.UpdateBindings([ptt, htm]);
        Assert.True(service.IsActive);
        Assert.True(service.HasActiveBindings);
        Assert.Equal((true, 2, 2, 1), service.CapturePassiveStatus());

        // Start both PTT and HoldToMute holds, then remove bindings to force release.
        backend.EmitShort(0, 0x007F3C90); // Ch1 Note 60 On
        backend.EmitShort(0, 0x007F3D90); // Ch1 Note 61 On
        Assert.Equal(2, holdStartedCount);
        service.UpdateBindings([]);
        Assert.Equal(1, holdReleasedCount);

        // Start HoldToMute then cancel via CancelActiveInput.
        service.UpdateBindings([htm]);
        backend.EmitShort(0, 0x007F3D90);
        service.CancelActiveInput();
        Assert.Equal(2, holdReleasedCount);

        // Start PTT + HoldToMute then BeginCapture releases both holds.
        service.UpdateBindings([ptt, htm]);
        backend.EmitShort(0, 0x007F3C90);
        backend.EmitShort(0, 0x007F3D90);
        service.BeginCapture(t => captured.Add(t), continuous: false);
        Assert.Equal(3, holdReleasedCount);
        service.UpdateBindings([]);
        service.EndCapture();
        Assert.False(service.IsActive);

        // One-shot capture auto-deactivates when no bindings exist.
        service.BeginCapture(t => captured.Add(t), continuous: false);
        backend.EmitShort(0, 0x007F3E90); // Ch1 Note 62 On
        Assert.Single(captured);

        // Inactive input desktop clears active holds cleanly.
        service.UpdateBindings([ptt, htm]);
        backend.EmitShort(0, 0x007F3C90);
        backend.EmitShort(0, 0x007F3D90);
        desktopActive = false;
        backend.EmitShort(0, 0x007F3F90); // Ch1 Note 63 On while input desktop is inactive
        Assert.Equal(4, holdReleasedCount);

        // Dispose with active holds releases them and updates status.
        desktopActive = true;
        backend.EmitShort(0, 0x007F3C90);
        backend.EmitShort(0, 0x007F3D90);
        service.Dispose();
        Assert.Equal(5, holdReleasedCount);
        Assert.Equal((false, 0, null, 0), service.CapturePassiveStatus());
    }

    [Fact]
    public void MidiVolumeControlService_CoversWildcardFallbackStatusGuardsAndLearnException()
    {
        var backend = new StubMidiBackend();
        var applier = new RecordingApplier();
        bool suspended = false;
        bool desktopActive = true;

        using var service = new MidiVolumeControlService(
            backend,
            applier,
            Logger.Instance,
            isSuspended: () => suspended,
            isInputDesktopActive: () => desktopActive);

        Assert.False(service.IsActive);
        Assert.Equal(0, service.ActiveMappingCount);
        Assert.Equal((false, 0, null, 0), service.CapturePassiveStatus());

        // Learn callback throwing is isolated and EndLearn deactivates dormant backend.
        service.BeginLearn(_ => throw new InvalidOperationException("learn boom"), continuous: true);
        Assert.True(service.IsActive);
        backend.EmitShort(0, 0x004007B0); // Ch1 CC7 = 64
        service.EndLearn();
        Assert.False(service.IsActive);

        // Wildcard "Any" channel fallback + suspended & desktop-inactive guards.
        service.UpdateMappings([
            new MidiVolumeMapping
            {
                Id = "any-cc7",
                Enabled = true,
                Control = "Midi:Any:CC7",
                TargetKind = MidiVolumeTargetKind.MasterOutput,
                Mode = MidiVolumeControlMode.Absolute,
                MinPercent = 0f,
                MaxPercent = 100f,
            },
        ]);
        Assert.Equal(1, service.ActiveMappingCount);
        Assert.Equal((true, 1, 2, 1), service.CapturePassiveStatus());

        suspended = true;
        backend.EmitShort(0, 0x007F07B2); // Ch3 CC7 = 127 (ignored while suspended)
        service.FlushNowForTests();
        Assert.Empty(applier.Applied);

        suspended = false;
        desktopActive = false;
        backend.EmitShort(0, 0x007F07B2); // ignored while desktop inactive
        service.FlushNowForTests();
        Assert.Empty(applier.Applied);

        desktopActive = true;
        backend.EmitShort(0, 0x007F07B2); // Ch3 matches MIDI Any CC7
        service.FlushNowForTests();
        float appliedPercent = Assert.Single(applier.Applied);
        Assert.Equal(100f, appliedPercent, 1);

        service.Dispose();
        service.UpdateMappings([]);
        service.BeginLearn(static _ => { });
        service.EndLearn();
        Assert.Equal((false, 0, null, 0), service.CapturePassiveStatus());
    }

    [Fact]
    public void WinMmMidiInputBackend_SkipsInvalidPortFingerprint_WithoutDroppingHealthyPortsOrBypassingFilter()
    {
        WinMmMidiInputBackend.MidiPortFingerprint[] snapshot =
        [
            new(1, 2, 3, "Launchpad Mini", CapsValid: true),
            default,
            new(4, 5, 6, "Arturia MiniLab", CapsValid: true),
            new(7, 8, 9, "   ", CapsValid: true),
        ];

        IReadOnlyList<string> names = WinMmMidiInputBackend.ExtractPortNames(snapshot);
        Assert.Equal(["Launchpad Mini", "Arturia MiniLab"], names);

        Assert.True(WinMmMidiInputBackend.IsPortEligible(snapshot[0], [], []));
        Assert.False(WinMmMidiInputBackend.IsPortEligible(snapshot[1], [], []));
        Assert.False(WinMmMidiInputBackend.IsPortEligible(snapshot[1], [], ["BlockedPort"]));
        Assert.True(WinMmMidiInputBackend.IsPortEligible(snapshot[2], ["Arturia"], []));
        Assert.False(WinMmMidiInputBackend.IsPortEligible(snapshot[2], [], ["Arturia"]));
    }
}
