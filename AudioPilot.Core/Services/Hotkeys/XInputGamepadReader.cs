using System.Runtime.InteropServices;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Reads controller button state across one or more logical slots.</summary>
public interface IGamepadInputReader
{
    int SlotCount => XInputGamepadReader.MaxUserCount;

    bool TryReadButtons(int userIndex, out GamepadButtons buttons);

    void SetActive(bool active)
    {
    }

    /// <summary>Clears any cached pressed button state (for example on secure desktop switch / lock screen).</summary>
    void ClearPressedState()
    {
    }

    /// <summary>Optional event raised when a push-based backend observes controller arrival, removal, or button changes.</summary>
    event Action? StateChanged
    {
        add { }
        remove { }
    }

    /// <summary>Returns cached human-readable descriptions of currently connected controllers without waking hardware.</summary>
    IReadOnlyList<string> DescribeConnectedControllers() => [];
}

/// <summary>Zero-allocation native Windows XInput reader (xinput1_4.dll with XInputGetStateEx ordinal #100 Guide support and xinput9_1_0.dll fallback).</summary>
public sealed partial class XInputGamepadReader : IGamepadInputReader
{
    public const int MaxUserCount = 4;
    private const byte TriggerPressThreshold = 128;
    private const uint ErrorSuccess = 0;
    private const long DisconnectedReprobeIntervalMs = 1000;

    private const ushort XInputDPadUp = 0x0001;
    private const ushort XInputDPadDown = 0x0002;
    private const ushort XInputDPadLeft = 0x0004;
    private const ushort XInputDPadRight = 0x0008;
    private const ushort XInputStart = 0x0010;
    private const ushort XInputBack = 0x0020;
    private const ushort XInputLeftThumb = 0x0040;
    private const ushort XInputRightThumb = 0x0080;
    private const ushort XInputLeftShoulder = 0x0100;
    private const ushort XInputRightShoulder = 0x0200;
    private const ushort XInputGuide = 0x0400;
    private const ushort XInputA = 0x1000;
    private const ushort XInputB = 0x2000;
    private const ushort XInputX = 0x4000;
    private const ushort XInputY = 0x8000;

    private enum XInputLibraryKind
    {
        None = 0,
        XInput14Ex = 1,
        XInput14 = 2,
        XInput910 = 3,
    }

    private readonly struct XInputBackend(XInputLibraryKind kind, nint getStateExPointer)
    {
        public XInputLibraryKind Kind { get; } = kind;
        public nint GetStateExPointer { get; } = getStateExPointer;
    }

    private static readonly Lazy<XInputBackend> LoadedBackend = new(ProbeBackend, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly int[] _slotConnected = new int[MaxUserCount];
    private readonly long[] _nextDisconnectedProbeTick = new long[MaxUserCount];

    public void SetActive(bool active)
    {
        if (active)
        {
            for (int i = 0; i < _nextDisconnectedProbeTick.Length; i++)
            {
                Volatile.Write(ref _nextDisconnectedProbeTick[i], 0);
            }
        }
        else
        {
            for (int i = 0; i < _slotConnected.Length; i++)
            {
                Volatile.Write(ref _slotConnected[i], 0);
            }
        }
    }

    public IReadOnlyList<string> DescribeConnectedControllers()
    {
        List<string>? connected = null;
        for (int i = 0; i < _slotConnected.Length; i++)
        {
            if (Volatile.Read(ref _slotConnected[i]) != 0)
            {
                connected ??= [];
                connected.Add($"XInput #{i + 1}");
            }
        }

        return connected ?? (IReadOnlyList<string>)[];
    }

    public unsafe bool TryReadButtons(int userIndex, out GamepadButtons buttons)
    {
        buttons = GamepadButtons.None;
        if (userIndex < 0 || userIndex >= MaxUserCount)
        {
            return false;
        }

        XInputBackend backend = LoadedBackend.Value;
        if (backend.Kind == XInputLibraryKind.None)
        {
            return false;
        }

        long nowTick = Environment.TickCount64;
        if (Volatile.Read(ref _slotConnected[userIndex]) == 0
            && nowTick < Volatile.Read(ref _nextDisconnectedProbeTick[userIndex]))
        {
            return false;
        }

        uint result;
        XInputState state = default;
        try
        {
            if (backend.Kind == XInputLibraryKind.XInput14Ex && backend.GetStateExPointer != 0)
            {
                var getStateEx = (delegate* unmanaged[Stdcall]<uint, XInputState*, uint>)backend.GetStateExPointer;
                result = getStateEx((uint)userIndex, &state);
            }
            else if (backend.Kind == XInputLibraryKind.XInput14)
            {
                result = XInputGetState14((uint)userIndex, out state);
            }
            else
            {
                result = XInputGetState910((uint)userIndex, out state);
            }
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }

        if (result != ErrorSuccess)
        {
            Volatile.Write(ref _slotConnected[userIndex], 0);
            Volatile.Write(ref _nextDisconnectedProbeTick[userIndex], nowTick + DisconnectedReprobeIntervalMs);
            return false;
        }

        Volatile.Write(ref _slotConnected[userIndex], 1);
        Volatile.Write(ref _nextDisconnectedProbeTick[userIndex], 0);
        buttons = TranslateState(state.Gamepad);
        return true;
    }

    internal static GamepadButtons TranslateRawState(ushort wButtons, byte leftTrigger, byte rightTrigger)
    {
        GamepadButtons mapped = GamepadButtons.None;
        if ((wButtons & XInputDPadUp) != 0) mapped |= GamepadButtons.DPadUp;
        if ((wButtons & XInputDPadDown) != 0) mapped |= GamepadButtons.DPadDown;
        if ((wButtons & XInputDPadLeft) != 0) mapped |= GamepadButtons.DPadLeft;
        if ((wButtons & XInputDPadRight) != 0) mapped |= GamepadButtons.DPadRight;
        if ((wButtons & XInputStart) != 0) mapped |= GamepadButtons.Start;
        if ((wButtons & XInputBack) != 0) mapped |= GamepadButtons.Back;
        if ((wButtons & XInputLeftThumb) != 0) mapped |= GamepadButtons.LS;
        if ((wButtons & XInputRightThumb) != 0) mapped |= GamepadButtons.RS;
        if ((wButtons & XInputLeftShoulder) != 0) mapped |= GamepadButtons.LB;
        if ((wButtons & XInputRightShoulder) != 0) mapped |= GamepadButtons.RB;
        if ((wButtons & XInputGuide) != 0) mapped |= GamepadButtons.Guide;
        if ((wButtons & XInputA) != 0) mapped |= GamepadButtons.A;
        if ((wButtons & XInputB) != 0) mapped |= GamepadButtons.B;
        if ((wButtons & XInputX) != 0) mapped |= GamepadButtons.X;
        if ((wButtons & XInputY) != 0) mapped |= GamepadButtons.Y;
        if (leftTrigger >= TriggerPressThreshold) mapped |= GamepadButtons.LT;
        if (rightTrigger >= TriggerPressThreshold) mapped |= GamepadButtons.RT;
        return mapped;
    }

    private static GamepadButtons TranslateState(XInputGamepad gamepad) =>
        TranslateRawState(gamepad.Buttons, gamepad.LeftTrigger, gamepad.RightTrigger);

    private static XInputBackend ProbeBackend()
    {
        if (NativeLibrary.TryLoad("xinput1_4.dll", typeof(XInputGamepadReader).Assembly, DllImportSearchPath.System32, out nint handle14))
        {
            // Keep xinput1_4.dll loaded for process lifetime when using ordinal #100 (XInputGetStateEx)
            // so the resolved function pointer stays valid.
            nint exPtr = GetProcAddressByOrdinal(handle14, (nint)100);
            if (exPtr != 0)
            {
                return new XInputBackend(XInputLibraryKind.XInput14Ex, exPtr);
            }

            NativeLibrary.Free(handle14);
            return new XInputBackend(XInputLibraryKind.XInput14, 0);
        }

        if (NativeLibrary.TryLoad("xinput9_1_0.dll", typeof(XInputGamepadReader).Assembly, DllImportSearchPath.System32, out nint handle910))
        {
            NativeLibrary.Free(handle910);
            return new XInputBackend(XInputLibraryKind.XInput910, 0);
        }

        return new XInputBackend(XInputLibraryKind.None, 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetProcAddress")]
    private static partial nint GetProcAddressByOrdinal(nint hModule, nint ordinal);

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint XInputGetState14(uint dwUserIndex, out XInputState pState);

    [LibraryImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static partial uint XInputGetState910(uint dwUserIndex, out XInputState pState);
}
