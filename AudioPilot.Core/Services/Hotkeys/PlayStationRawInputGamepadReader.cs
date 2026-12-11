using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>
/// Passive, non-exclusive Windows Raw Input reader for Sony DualShock 4, DualSense, DualSense Edge,
/// and generic HID/DirectInput gamepads and joysticks over USB and Bluetooth. Stays completely dormant
/// (zero threads, zero windows, zero WM_INPUT registration) until activated by <see cref="SetActive"/>.
/// </summary>
public sealed partial class PlayStationRawInputGamepadReader(Logger? logger = null) : IGamepadInputReader, IDisposable
{
    public const int MaxDeviceCount = 8;

    private const uint WmQuit = 0x0012;
    private const uint WmInputDeviceChange = 0x00FE;
    private const uint WmInput = 0x00FF;

    private const nint GidcArrival = 1;
    private const nint GidcRemoval = 2;

    private const uint RimTypeHid = 2;
    private const uint RidInput = 0x10000003;
    private const uint RidiPreparsedData = 0x20000005;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RidiDeviceInfo = 0x2000000B;

    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageGenericJoystick = 0x04;
    private const ushort HidUsageGenericGamepad = 0x05;

    private const uint RidevRemove = 0x00000001;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevDevNotify = 0x00002000;

    private const int StackBufferSize = 512;
    private const uint MaxRawInputPacketSize = 4096;
    private const uint MaxRawInputDeviceListCount = 4096;
    private const uint MaxPreparsedDataBytes = 65536;

    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const byte DualSenseCalibrationReportId = 0x05;
    private const int DualSenseCalibrationReportLength = 41;
    private static readonly int[] DualSenseBluetoothProbeRetryDelaysMs = [0, 250, 750];

    private readonly record struct DeviceMetadata(
        PlayStationControllerKind Kind,
        bool IsBluetooth,
        bool IsWirelessAdapter,
        bool IsGenericHid = false,
        byte[]? PreparsedData = null,
        GenericHidGamepadDescriptor GenericDescriptor = default)
    {
        public bool IsSupported =>
            Kind != PlayStationControllerKind.None
            || (IsGenericHid && PreparsedData != null && GenericDescriptor.HasSupportedInput);

        public string FormatDescription(bool enhancedMode) => Kind switch
        {
            PlayStationControllerKind.DualShock4 when IsWirelessAdapter => "DualShock 4 (Wireless Adapter)",
            PlayStationControllerKind.DualShock4 when IsBluetooth => "DualShock 4 (Bluetooth)",
            PlayStationControllerKind.DualShock4 => "DualShock 4 (USB)",
            PlayStationControllerKind.DualSense when IsBluetooth => enhancedMode ? "DualSense (Bluetooth, enhanced)" : "DualSense (Bluetooth, basic)",
            PlayStationControllerKind.DualSense => "DualSense (USB)",
            PlayStationControllerKind.DualSenseEdge when IsBluetooth => enhancedMode ? "DualSense Edge (Bluetooth, enhanced)" : "DualSense Edge (Bluetooth, basic)",
            PlayStationControllerKind.DualSenseEdge => "DualSense Edge (USB)",
            _ => "HID Gamepad",
        };
    }

    private struct SlotState
    {
        public nint DeviceHandle;
        public bool Connected;
        public GamepadButtons Buttons;
        public string? Description;
        public bool EnhancedModeObserved;
    }

    private sealed class WorkerContext
    {
        public readonly Dictionary<nint, DeviceMetadata> KnownDevices = [];
        public readonly Dictionary<nint, int> SlotByDevice = [];
        public readonly HashSet<nint> EnhancedModeProbed = [];
        public readonly nint[] LastHandles = new nint[MaxDeviceCount];
        public readonly GamepadButtons[] LastButtons = new GamepadButtons[MaxDeviceCount];
        public readonly bool[] LastConnected = new bool[MaxDeviceCount];
        public readonly bool[] LastEnhancedObserved = new bool[MaxDeviceCount];
        public int ObservedButtonsResetGeneration;
        public byte[]? OverflowBuffer;
        public Thread? Thread;
        public uint ThreadId;
        public int StopRequested;
    }

    private readonly Logger _logger = logger ?? Logger.Instance;
    private readonly Lock _lifecycleSync = new();
    private readonly Lock _stateSync = new();
    private readonly SlotState[] _slots = new SlotState[MaxDeviceCount];
    private int _buttonsResetGeneration;

    private WorkerContext? _currentWorker;
    private volatile bool _disposed;

    public event Action? StateChanged;

    private void RaiseStateChangedSafe()
    {
        Action? handler = StateChanged;
        if (handler == null || _disposed)
        {
            return;
        }

        try
        {
            handler();
        }
        catch (Exception ex)
        {
            _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-state-changed-failed | error={ex.GetType().Name}", nameof(RaiseStateChangedSafe), ex);
        }
    }

    public IReadOnlyList<string> DescribeConnectedControllers()
    {
        if (_disposed)
        {
            return [];
        }

        List<string>? connected = null;
        lock (_stateSync)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                ref readonly SlotState slot = ref _slots[i];
                if (slot.Connected && !string.IsNullOrEmpty(slot.Description))
                {
                    connected ??= [];
                    connected.Add(slot.Description);
                }
            }
        }

        return connected ?? (IReadOnlyList<string>)[];
    }

    private bool IsActiveWorker(WorkerContext context) =>
        !_disposed
        && Volatile.Read(ref context.StopRequested) == 0
        && ReferenceEquals(Volatile.Read(ref _currentWorker), context);

    public int SlotCount => MaxDeviceCount;

    public bool TryReadButtons(int userIndex, out GamepadButtons buttons)
    {
        if (userIndex < 0 || userIndex >= MaxDeviceCount)
        {
            buttons = GamepadButtons.None;
            return false;
        }

        lock (_stateSync)
        {
            ref readonly SlotState slot = ref _slots[userIndex];
            if (!slot.Connected)
            {
                buttons = GamepadButtons.None;
                return false;
            }

            buttons = slot.Buttons;
            return true;
        }
    }

    public void SetActive(bool active)
    {
        lock (_lifecycleSync)
        {
            if (active)
            {
                StartWorkerLocked();
            }
            else
            {
                StopWorkerLocked();
            }
        }
    }

    public void ClearPressedState()
    {
        Interlocked.Increment(ref _buttonsResetGeneration);
        lock (_stateSync)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Buttons = GamepadButtons.None;
            }
        }
    }

    private void StartWorkerLocked()
    {
        if (_disposed)
        {
            return;
        }

        if (_currentWorker != null
            && Volatile.Read(ref _currentWorker.StopRequested) == 0
            && _currentWorker.Thread?.IsAlive == true)
        {
            return;
        }

        _currentWorker = null;
        var context = new WorkerContext();
        using var started = new ManualResetEventSlim(false);
        var worker = new Thread(() => RunMessageLoop(context, started))
        {
            IsBackground = true,
            Name = "AudioPilot.PlayStationRawInput",
        };
        context.Thread = worker;
        _currentWorker = context;
        worker.Start();

        if (!started.Wait(AppConstants.Timing.CleanupWaitMs))
        {
            _logger.Warning("PlayStationRawInput", () => "playstation-raw-input-start-timeout");
        }
    }

    private void StopWorkerLocked()
    {
        WorkerContext? context = _currentWorker;
        if (context == null)
        {
            ClearAllSlots();
            return;
        }

        _ = Interlocked.Exchange(ref context.StopRequested, 1);
        Thread? worker = context.Thread;
        bool exited = worker == null || StopAndJoinWorker(context, worker);
        if (exited && ReferenceEquals(_currentWorker, context))
        {
            _currentWorker = null;
        }

        ClearAllSlots();
    }

    private bool StopAndJoinWorker(WorkerContext context, Thread worker)
    {
        long started = Stopwatch.GetTimestamp();
        int timeoutMs = AppConstants.Timing.CleanupWaitMs;
        bool quitPosted = false;

        while (worker.IsAlive)
        {
            if (!quitPosted)
            {
                uint tid = Volatile.Read(ref context.ThreadId);
                if (tid != 0)
                {
                    quitPosted = PostThreadMessage(tid, WmQuit, 0, 0);
                }
            }

            int elapsedMs = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            int remainingMs = timeoutMs - elapsedMs;
            if (remainingMs <= 0)
            {
                break;
            }

            int sliceMs = quitPosted ? remainingMs : Math.Min(10, remainingMs);
            if (worker.Join(sliceMs))
            {
                return true;
            }
        }

        if (worker.IsAlive)
        {
            _logger.Warning("PlayStationRawInput", () => "playstation-raw-input-stop-timeout");
            return false;
        }

        return true;
    }

    private void RunMessageLoop(WorkerContext context, ManualResetEventSlim startedSignal)
    {
        nint window = 0;
        string? className = null;
        WindowProc? windowProc = null;
        bool rawInputRegistered = false;
        bool signaled = false;

        try
        {
            // Force message queue creation before exposing thread ID for WM_QUIT.
            _ = PeekMessage(out _, 0, 0, 0, 0);
            Volatile.Write(ref context.ThreadId, GetCurrentThreadId());

            if (Volatile.Read(ref context.StopRequested) != 0)
            {
                return;
            }

            windowProc = (w, m, wp, lp) => WndProc(context, w, m, wp, lp);
            string name = $"AudioPilot.PlayStationRawInput.{Guid.NewGuid():N}";
            nint classNamePtr = Marshal.StringToHGlobalUni(name);
            try
            {
                var windowClass = new WindowClass
                {
                    Size = (uint)Marshal.SizeOf<WindowClass>(),
                    Instance = GetModuleHandle(null),
                    Procedure = Marshal.GetFunctionPointerForDelegate(windowProc),
                    ClassName = classNamePtr,
                };
                if (RegisterClassEx(ref windowClass) == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-register-class-failed | win32={err}");
                    return;
                }

                className = name;
            }
            finally
            {
                Marshal.FreeHGlobal(classNamePtr);
            }

            window = CreateWindowEx(0, name, string.Empty, 0, 0, 0, 0, 0, (nint)(-3), 0, GetModuleHandle(null), 0);
            if (window == 0)
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-create-window-failed | win32={err}");
                return;
            }

            if (!IsActiveWorker(context))
            {
                return;
            }

            if (!RegisterRawInputSubscriptions(window))
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-register-device-failed | win32={err}");
                return;
            }

            rawInputRegistered = true;
            EnumerateExistingControllers(context);

            TrySetStartupSignal(startedSignal);
            signaled = true;

            while (Volatile.Read(ref context.StopRequested) == 0 && GetMessage(out Msg message, 0, 0, 0) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-loop-failed | error={ex.GetType().Name}", nameof(RunMessageLoop), ex);
        }
        finally
        {
            Volatile.Write(ref context.ThreadId, 0);
            if (!signaled)
            {
                TrySetStartupSignal(startedSignal);
            }

            // Only tear down the process-wide (UsagePage=1, Usage=4/5) subscriptions if this worker is still current.
            if (rawInputRegistered && ReferenceEquals(Volatile.Read(ref _currentWorker), context))
            {
                UnregisterRawInputSubscriptions();
            }

            if (window != 0)
            {
                _ = DestroyWindow(window);
            }

            if (className != null)
            {
                _ = UnregisterClass(className, GetModuleHandle(null));
            }

            context.KnownDevices.Clear();
            context.SlotByDevice.Clear();
            Array.Clear(context.LastHandles);
            Array.Clear(context.LastButtons);
            Array.Clear(context.LastConnected);
            Array.Clear(context.LastEnhancedObserved);

            if (ReferenceEquals(Volatile.Read(ref _currentWorker), context))
            {
                ClearAllSlots();
                _ = Interlocked.CompareExchange(ref _currentWorker, null, context);
            }

            GC.KeepAlive(windowProc);
        }
    }

    private static void TrySetStartupSignal(ManualResetEventSlim signal)
    {
        try
        {
            signal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private nint WndProc(WorkerContext context, nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (!IsActiveWorker(context))
            {
                return DefWindowProc(window, message, wParam, lParam);
            }

            if (message == WmInput)
            {
                ProcessRawInput(context, lParam);
            }
            else if (message == WmInputDeviceChange)
            {
                if (wParam == GidcArrival)
                {
                    HandleDeviceArrival(context, lParam);
                }
                else if (wParam == GidcRemoval)
                {
                    HandleDeviceRemoval(context, lParam);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("PlayStationRawInput", () => $"playstation-raw-input-wndproc-failed | message=0x{message:X} error={ex.GetType().Name}", nameof(WndProc), ex);
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private unsafe void ProcessRawInput(WorkerContext context, nint rawInputHandle)
    {
        uint headerSize = (uint)(8 + 2 * nint.Size);
        byte* stackBuffer = stackalloc byte[StackBufferSize];
        uint size = StackBufferSize;
        uint read = GetRawInputData(rawInputHandle, RidInput, stackBuffer, ref size, headerSize);
        if (read != uint.MaxValue && read >= headerSize && read <= StackBufferSize)
        {
            ProcessPacket(context, new ReadOnlySpan<byte>(stackBuffer, (int)read), (int)headerSize);
            return;
        }

        // Larger batched HID packet: query exact size and reuse a per-worker overflow buffer.
        uint requiredSize = 0;
        if (GetRawInputData(rawInputHandle, RidInput, null, ref requiredSize, headerSize) != 0
            || requiredSize < headerSize
            || requiredSize > MaxRawInputPacketSize)
        {
            return;
        }

        if (context.OverflowBuffer == null || context.OverflowBuffer.Length < requiredSize)
        {
            context.OverflowBuffer = new byte[requiredSize];
        }

        fixed (byte* heapPtr = context.OverflowBuffer)
        {
            uint heapSize = requiredSize;
            uint heapRead = GetRawInputData(rawInputHandle, RidInput, heapPtr, ref heapSize, headerSize);
            if (heapRead != uint.MaxValue && heapRead >= headerSize && heapRead <= (uint)context.OverflowBuffer.Length)
            {
                ProcessPacket(context, context.OverflowBuffer.AsSpan(0, (int)heapRead), (int)headerSize);
            }
        }
    }

    private void ProcessPacket(WorkerContext context, ReadOnlySpan<byte> packet, int headerSize)
    {
        if (packet.Length < headerSize + 8)
        {
            return;
        }

        uint type = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        if (type != RimTypeHid)
        {
            return;
        }

        nint deviceHandle = Unsafe.ReadUnaligned<nint>(ref MemoryMarshal.GetReference(packet[8..]));
        if (deviceHandle == 0)
        {
            return;
        }

        (DeviceMetadata metadata, string? devicePath) = GetOrProbeDevice(context, deviceHandle);
        if (!metadata.IsSupported)
        {
            return;
        }

        int slotIndex = EnsureDeviceSlot(context, deviceHandle, metadata, markConnected: !metadata.IsWirelessAdapter, out bool newlyConnected);
        if (slotIndex < 0)
        {
            return;
        }

        if (devicePath != null && metadata.Kind != PlayStationControllerKind.None)
        {
            QueueDualSenseBluetoothEnhancedModeProbeIfNeeded(context, deviceHandle, metadata, devicePath);
        }

        ReadOnlySpan<byte> hidData = packet[headerSize..];
        uint reportSize = BinaryPrimitives.ReadUInt32LittleEndian(hidData);
        uint reportCount = BinaryPrimitives.ReadUInt32LittleEndian(hidData[4..]);
        uint minReportSize = metadata.Kind != PlayStationControllerKind.None ? 10u : 1u;
        if (reportSize < minReportSize || reportCount == 0)
        {
            if (newlyConnected) RaiseStateChangedSafe();
            return;
        }

        const int rawOffset = 8;
        ulong payloadBytes = (ulong)reportSize * reportCount;
        if (payloadBytes > MaxRawInputPacketSize || (ulong)hidData.Length < (ulong)rawOffset + payloadBytes)
        {
            if (newlyConnected) RaiseStateChangedSafe();
            return;
        }

        int resetGeneration = Volatile.Read(ref _buttonsResetGeneration);
        if (context.ObservedButtonsResetGeneration != resetGeneration)
        {
            Array.Clear(context.LastButtons);
            context.ObservedButtonsResetGeneration = resetGeneration;
        }

        ReadOnlySpan<byte> reportsPayload = hidData.Slice(rawOffset, (int)payloadBytes);
        GamepadButtons buttons;
        bool observedEnhancedBluetoothReport = false;
        if (metadata.Kind != PlayStationControllerKind.None)
        {
            if (TrySelectLatestPlayStationReport(
                metadata.Kind,
                metadata.IsBluetooth,
                metadata.IsWirelessAdapter,
                reportsPayload,
                (int)reportSize,
                (int)reportCount,
                out buttons,
                out bool wirelessAdapterDisconnected,
                out observedEnhancedBluetoothReport))
            {
                if (wirelessAdapterDisconnected)
                {
                    if (context.LastHandles[slotIndex] == deviceHandle
                        && !context.LastConnected[slotIndex]
                        && context.LastButtons[slotIndex] == GamepadButtons.None)
                    {
                        return;
                    }

                    context.LastHandles[slotIndex] = deviceHandle;
                    context.LastConnected[slotIndex] = false;
                    context.LastButtons[slotIndex] = GamepadButtons.None;

                    lock (_stateSync)
                    {
                        if (!IsActiveWorker(context))
                        {
                            return;
                        }

                        ref SlotState slot = ref _slots[slotIndex];
                        if (slot.DeviceHandle == deviceHandle || slot.DeviceHandle == 0)
                        {
                            slot.DeviceHandle = deviceHandle;
                            slot.Connected = false;
                            slot.Buttons = GamepadButtons.None;
                        }
                    }

                    RaiseStateChangedSafe();
                    return;
                }
            }
            else
            {
                if (newlyConnected) RaiseStateChangedSafe();
                return;
            }
        }
        else if (!TrySelectLatestGenericHidReport(
            metadata.PreparsedData!,
            metadata.GenericDescriptor,
            reportsPayload,
            (int)reportSize,
            (int)reportCount,
            out buttons))
        {
            if (newlyConnected) RaiseStateChangedSafe();
            return;
        }

        if (observedEnhancedBluetoothReport && !context.LastEnhancedObserved[slotIndex])
        {
            MarkSlotEnhancedModeObserved(context, deviceHandle, metadata);
            context.LastEnhancedObserved[slotIndex] = true;
        }

        // Lock-free worker-thread fast path avoids _stateSync contention during 250-1000 Hz stick/IMU jitter.
        if (context.LastHandles[slotIndex] == deviceHandle
            && context.LastConnected[slotIndex]
            && context.LastButtons[slotIndex] == buttons)
        {
            if (newlyConnected) RaiseStateChangedSafe();
            return;
        }

        context.LastHandles[slotIndex] = deviceHandle;
        context.LastConnected[slotIndex] = true;
        context.LastButtons[slotIndex] = buttons;

        lock (_stateSync)
        {
            if (!IsActiveWorker(context))
            {
                return;
            }

            ref SlotState slot = ref _slots[slotIndex];
            slot.DeviceHandle = deviceHandle;
            slot.Connected = true;
            slot.Buttons = buttons;
            slot.Description ??= metadata.FormatDescription(slot.EnhancedModeObserved);
        }

        RaiseStateChangedSafe();
    }

    internal static bool TrySelectLatestPlayStationReport(
        PlayStationControllerKind kind,
        bool isBluetooth,
        bool isWirelessAdapter,
        ReadOnlySpan<byte> reportsPayload,
        int reportSize,
        int reportCount,
        out GamepadButtons buttons,
        out bool wirelessAdapterDisconnected,
        out bool observedEnhancedBluetoothReport)
    {
        buttons = GamepadButtons.None;
        wirelessAdapterDisconnected = false;
        observedEnhancedBluetoothReport = false;
        if (reportSize <= 0 || reportCount <= 0 || reportsPayload.Length < (long)reportSize * reportCount)
        {
            return false;
        }

        for (int index = reportCount - 1; index >= 0; index--)
        {
            ReadOnlySpan<byte> report = reportsPayload.Slice(index * reportSize, reportSize);
            if (isWirelessAdapter && PlayStationHidReportParser.IsDualShock4WirelessAdapterDisconnected(report))
            {
                wirelessAdapterDisconnected = true;
                return true;
            }

            if (PlayStationHidReportParser.TryParseReport(kind, isBluetooth, report, out buttons, isWirelessAdapter))
            {
                observedEnhancedBluetoothReport = isBluetooth
                    && kind is PlayStationControllerKind.DualSense or PlayStationControllerKind.DualSenseEdge
                    && report[0] == 0x31;
                return true;
            }
        }

        return false;
    }

    internal static bool TrySelectLatestGenericHidReport(
        ReadOnlySpan<byte> preparsedData,
        in GenericHidGamepadDescriptor descriptor,
        ReadOnlySpan<byte> reportsPayload,
        int reportSize,
        int reportCount,
        out GamepadButtons buttons)
    {
        buttons = GamepadButtons.None;
        if (reportSize <= 0 || reportCount <= 0 || reportsPayload.Length < (long)reportSize * reportCount)
        {
            return false;
        }

        for (int index = reportCount - 1; index >= 0; index--)
        {
            ReadOnlySpan<byte> report = reportsPayload.Slice(index * reportSize, reportSize);
            if (GenericHidGamepadReportParser.TryParseReport(preparsedData, in descriptor, report, out buttons))
            {
                return true;
            }
        }

        return false;
    }

    private unsafe void EnumerateExistingControllers(WorkerContext context)
    {
        uint deviceCount = 0;
        uint entrySize = (uint)Marshal.SizeOf<RawInputDeviceList>();
        if (GetRawInputDeviceList(null, ref deviceCount, entrySize) != 0
            || deviceCount == 0
            || deviceCount > MaxRawInputDeviceListCount)
        {
            return;
        }

        RawInputDeviceList[] list = new RawInputDeviceList[deviceCount];
        uint count = deviceCount;
        fixed (RawInputDeviceList* listPtr = list)
        {
            if (GetRawInputDeviceList(listPtr, ref count, entrySize) == uint.MaxValue)
            {
                return;
            }
        }

        int validCount = (int)Math.Min(count, (uint)list.Length);
        for (int i = 0; i < validCount; i++)
        {
            if (list[i].Type == RimTypeHid && list[i].Device != 0)
            {
                HandleDeviceArrival(context, list[i].Device, cacheNonPlayStation: false);
            }
        }
    }

    private void HandleDeviceArrival(WorkerContext context, nint deviceHandle, bool cacheNonPlayStation = true)
    {
        if (deviceHandle == 0 || context.KnownDevices.ContainsKey(deviceHandle))
        {
            return;
        }

        (DeviceMetadata metadata, string? devicePath) = ProbeDevice(deviceHandle);
        if (metadata.IsSupported)
        {
            context.KnownDevices[deviceHandle] = metadata;
            _ = EnsureDeviceSlot(context, deviceHandle, metadata, markConnected: !metadata.IsWirelessAdapter, out bool newlyConnected);
            QueueDualSenseBluetoothEnhancedModeProbeIfNeeded(context, deviceHandle, metadata, devicePath);
            if (newlyConnected)
            {
                RaiseStateChangedSafe();
            }
        }
        else if (cacheNonPlayStation)
        {
            context.KnownDevices[deviceHandle] = metadata;
        }
    }

    private void HandleDeviceRemoval(WorkerContext context, nint deviceHandle)
    {
        if (deviceHandle == 0)
        {
            return;
        }

        context.KnownDevices.Remove(deviceHandle);
        context.EnhancedModeProbed.Remove(deviceHandle);
        if (!context.SlotByDevice.Remove(deviceHandle, out int slotIndex))
        {
            return;
        }

        if (context.LastHandles[slotIndex] == deviceHandle)
        {
            context.LastHandles[slotIndex] = 0;
            context.LastConnected[slotIndex] = false;
            context.LastButtons[slotIndex] = GamepadButtons.None;
            context.LastEnhancedObserved[slotIndex] = false;
        }

        bool removed = false;
        lock (_stateSync)
        {
            if (!IsActiveWorker(context))
            {
                return;
            }

            if (_slots[slotIndex].DeviceHandle == deviceHandle)
            {
                _slots[slotIndex] = default;
                removed = true;
            }
        }

        if (removed)
        {
            RaiseStateChangedSafe();
        }
    }

    private static (DeviceMetadata Metadata, string? DevicePath) GetOrProbeDevice(WorkerContext context, nint deviceHandle)
    {
        if (context.KnownDevices.TryGetValue(deviceHandle, out DeviceMetadata cached))
        {
            return (cached, null);
        }

        (DeviceMetadata probed, string? devicePath) = ProbeDevice(deviceHandle);
        context.KnownDevices[deviceHandle] = probed;
        return (probed, devicePath);
    }

    private void QueueDualSenseBluetoothEnhancedModeProbeIfNeeded(
        WorkerContext context,
        nint deviceHandle,
        DeviceMetadata metadata,
        string? devicePath)
    {
        if (metadata.Kind is not (PlayStationControllerKind.DualSense or PlayStationControllerKind.DualSenseEdge)
            || !metadata.IsBluetooth
            || string.IsNullOrWhiteSpace(devicePath)
            || !context.EnhancedModeProbed.Add(deviceHandle))
        {
            return;
        }

        // Always dispatch onto the ThreadPool so attempt 0 (HidD_GetFeature(0x05)) never blocks Raw Input WndProc or worker startup.
        _ = Task.Run(() => RunDualSenseBluetoothEnhancedModeProbeAsync(context, deviceHandle, metadata, devicePath));
    }

    private async Task RunDualSenseBluetoothEnhancedModeProbeAsync(
        WorkerContext ownerContext,
        nint deviceHandle,
        DeviceMetadata metadata,
        string devicePath)
    {
        try
        {
            bool ok = await TryRequestDualSenseBluetoothEnhancedModeWithRetryAsync(
                () => TryRequestDualSenseBluetoothEnhancedMode(devicePath),
                () => _disposed
                    || Volatile.Read(ref ownerContext.StopRequested) != 0
                    || IsSlotRemovedOrEnhanced(ownerContext, deviceHandle),
                DualSenseBluetoothProbeRetryDelaysMs).ConfigureAwait(false);
            if (ok)
            {
                MarkSlotEnhancedModeObserved(ownerContext, deviceHandle, metadata);
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("PlayStationRawInput", () => $"dualsense-bt-enhanced-mode-probe | ok={ok}");
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("PlayStationRawInput", () => $"dualsense-bt-enhanced-mode-probe-failed | error={ex.GetType().Name}", nameof(RunDualSenseBluetoothEnhancedModeProbeAsync), ex);
        }
    }

    internal static async Task<bool> TryRequestDualSenseBluetoothEnhancedModeWithRetryAsync(
        Func<bool> probe,
        Func<bool> shouldStop,
        int[] retryDelaysMs,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(shouldStop);
        ArgumentNullException.ThrowIfNull(retryDelaysMs);

        for (int attempt = 0; attempt < retryDelaysMs.Length; attempt++)
        {
            if (shouldStop())
            {
                return false;
            }

            int delayMs = retryDelaysMs[attempt];
            if (delayMs > 0)
            {
                if (timeProvider != null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(delayMs), timeProvider).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                }

                if (shouldStop())
                {
                    return false;
                }
            }

            if (probe())
            {
                return true;
            }
        }

        return false;
    }

    private bool IsSlotRemovedOrEnhanced(WorkerContext context, nint deviceHandle)
    {
        lock (_stateSync)
        {
            if (!IsActiveWorker(context))
            {
                return true;
            }

            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].DeviceHandle == deviceHandle)
                {
                    return _slots[i].EnhancedModeObserved;
                }
            }

            return true;
        }
    }

    private void MarkSlotEnhancedModeObserved(WorkerContext context, nint deviceHandle, DeviceMetadata metadata)
    {
        lock (_stateSync)
        {
            if (!IsActiveWorker(context))
            {
                return;
            }

            for (int i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].DeviceHandle == deviceHandle && !_slots[i].EnhancedModeObserved)
                {
                    _slots[i].EnhancedModeObserved = true;
                    _slots[i].Description = metadata.FormatDescription(enhancedMode: true);
                    return;
                }
            }
        }
    }

    internal static unsafe bool TryRequestDualSenseBluetoothEnhancedMode(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)
            || !devicePath.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return false;
        }

        nint handle = nint.Zero;
        try
        {
            // Prefer desiredAccess = 0 (non-invasive IOCTL access) with full read/write sharing so games, Steam, or DS4Windows are unaffected.
            handle = CreateFile(devicePath, 0, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
            if (IsInvalidHandle(handle))
            {
                handle = CreateFile(devicePath, GenericRead, FileShareRead | FileShareWrite, 0, OpenExisting, 0, 0);
                if (IsInvalidHandle(handle))
                {
                    return false;
                }
            }

            byte* buffer = stackalloc byte[DualSenseCalibrationReportLength];
            new Span<byte>(buffer, DualSenseCalibrationReportLength).Clear();
            buffer[0] = DualSenseCalibrationReportId;
            return HidD_GetFeature(handle, buffer, DualSenseCalibrationReportLength);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!IsInvalidHandle(handle))
            {
                _ = CloseHandle(handle);
            }
        }
    }

    private static bool IsInvalidHandle(nint handle) => handle == 0 || handle == -1;

    private static unsafe bool RegisterRawInputSubscriptions(nint window)
    {
        RawInputDevice* devices = stackalloc RawInputDevice[2];
        devices[0] = new RawInputDevice
        {
            UsagePage = HidUsagePageGeneric,
            Usage = HidUsageGenericGamepad,
            Flags = RidevInputSink | RidevDevNotify,
            Target = window,
        };
        devices[1] = new RawInputDevice
        {
            UsagePage = HidUsagePageGeneric,
            Usage = HidUsageGenericJoystick,
            Flags = RidevInputSink | RidevDevNotify,
            Target = window,
        };
        return RegisterRawInputDevices(devices, 2, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private static unsafe void UnregisterRawInputSubscriptions()
    {
        RawInputDevice* devices = stackalloc RawInputDevice[2];
        devices[0] = new RawInputDevice
        {
            UsagePage = HidUsagePageGeneric,
            Usage = HidUsageGenericGamepad,
            Flags = RidevRemove,
            Target = 0,
        };
        devices[1] = new RawInputDevice
        {
            UsagePage = HidUsagePageGeneric,
            Usage = HidUsageGenericJoystick,
            Flags = RidevRemove,
            Target = 0,
        };
        _ = RegisterRawInputDevices(devices, 2, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private static unsafe (DeviceMetadata Metadata, string? DevicePath) ProbeDevice(nint deviceHandle)
    {
        RawInputDeviceInfo info = new() { Size = (uint)Marshal.SizeOf<RawInputDeviceInfo>() };
        uint infoSize = info.Size;
        if (GetRawInputDeviceInfo(deviceHandle, RidiDeviceInfo, &info, ref infoSize) == uint.MaxValue
            || info.Type != RimTypeHid
            || info.UsagePage != HidUsagePageGeneric
            || (info.Usage != HidUsageGenericGamepad && info.Usage != HidUsageGenericJoystick))
        {
            return (default, null);
        }

        string? devicePath = TryReadDeviceName(deviceHandle);
        PlayStationControllerKind playStationKind = PlayStationHidReportParser.IdentifyController(info.VendorId, info.ProductId);
        if (playStationKind != PlayStationControllerKind.None)
        {
            if (info.Usage != HidUsageGenericGamepad)
            {
                // Ignore secondary Sony Joystick top-level collections so they do not duplicate the PlayStation gamepad slot.
                return (default, null);
            }

            bool isBluetooth = PlayStationHidReportParser.IsBluetoothDevicePath(devicePath);
            bool isWirelessAdapter = info.ProductId == PlayStationHidReportParser.DualShock4UsbAdapterProductId;
            return (new DeviceMetadata(playStationKind, isBluetooth, isWirelessAdapter), devicePath);
        }

        if (string.IsNullOrWhiteSpace(devicePath) || GenericHidGamepadReportParser.IsXInputDevicePath(devicePath))
        {
            return (default, null);
        }

        byte[]? preparsedData = TryReadPreparsedData(deviceHandle);
        if (preparsedData != null
            && GenericHidGamepadReportParser.TryInspectPreparsedData(preparsedData, out GenericHidGamepadDescriptor descriptor))
        {
            return (new DeviceMetadata(
                PlayStationControllerKind.None,
                IsBluetooth: false,
                IsWirelessAdapter: false,
                IsGenericHid: true,
                PreparsedData: preparsedData,
                GenericDescriptor: descriptor), devicePath);
        }

        return (default, null);
    }

    private static unsafe byte[]? TryReadPreparsedData(nint deviceHandle)
    {
        uint byteCount = 0;
        if (GetRawInputDeviceInfo(deviceHandle, RidiPreparsedData, null, ref byteCount) != 0
            || byteCount == 0
            || byteCount > MaxPreparsedDataBytes)
        {
            return null;
        }

        byte[] buffer = new byte[byteCount];
        fixed (byte* ptr = buffer)
        {
            uint size = byteCount;
            if (GetRawInputDeviceInfo(deviceHandle, RidiPreparsedData, ptr, ref size) == uint.MaxValue)
            {
                return null;
            }
        }

        return buffer;
    }

    private static unsafe string? TryReadDeviceName(nint deviceHandle)
    {
        uint charCount = 0;
        if (GetRawInputDeviceInfo(deviceHandle, RidiDeviceName, null, ref charCount) != 0
            || charCount == 0
            || charCount > 1024)
        {
            return null;
        }

        char[] buffer = new char[charCount];
        fixed (char* ptr = buffer)
        {
            uint size = charCount;
            if (GetRawInputDeviceInfo(deviceHandle, RidiDeviceName, ptr, ref size) == uint.MaxValue)
            {
                return null;
            }
        }

        int length = Array.IndexOf(buffer, '\0');
        return length >= 0 ? new string(buffer, 0, length) : new string(buffer);
    }

    private int EnsureDeviceSlot(WorkerContext context, nint deviceHandle, DeviceMetadata metadata, bool markConnected, out bool newlyConnected)
    {
        newlyConnected = false;
        if (context.SlotByDevice.TryGetValue(deviceHandle, out int existingSlot))
        {
            return existingSlot;
        }

        lock (_stateSync)
        {
            if (!IsActiveWorker(context))
            {
                return -1;
            }

            for (int i = 0; i < MaxDeviceCount; i++)
            {
                if (_slots[i].DeviceHandle == 0)
                {
                    _slots[i] = new SlotState
                    {
                        DeviceHandle = deviceHandle,
                        Connected = markConnected,
                        Buttons = GamepadButtons.None,
                        Description = metadata.FormatDescription(enhancedMode: false),
                        EnhancedModeObserved = false,
                    };
                    context.SlotByDevice[deviceHandle] = i;
                    context.LastHandles[i] = deviceHandle;
                    context.LastConnected[i] = markConnected;
                    context.LastButtons[i] = GamepadButtons.None;
                    context.LastEnhancedObserved[i] = false;
                    newlyConnected = markConnected;
                    return i;
                }
            }
        }

        return -1;
    }

    private void ClearAllSlots()
    {
        lock (_stateSync)
        {
            Array.Clear(_slots);
        }
    }

    public void Dispose()
    {
        lock (_lifecycleSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopWorkerLocked();
        }
    }

    private delegate nint WindowProc(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public nint Device;
        public uint Type;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct RawInputDeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(8)] public uint VendorId;
        [FieldOffset(12)] public uint ProductId;
        [FieldOffset(16)] public uint VersionNumber;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size, Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, MenuName, ClassName, SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public Point Pt;
        public uint Private;
    }

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static partial ushort RegisterClassEx(ref WindowClass windowClass);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterClass(string name, nint instance);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out Msg message, nint window, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessage(out Msg message, nint window, uint filterMin, uint filterMax, uint removeMessage);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref Msg message);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(ref Msg message);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool RegisterRawInputDevices(RawInputDevice* devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputData(nint input, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")]
    private static unsafe partial uint GetRawInputDeviceInfo(nint device, uint command, void* data, ref uint size);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetRawInputDeviceList(RawInputDeviceList* list, ref uint deviceCount, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool HidD_GetFeature(nint hidDeviceObject, byte* reportBuffer, uint reportBufferLength);
}
