using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys
{

    internal readonly record struct MouseHotkeyBindingSnapshot(
        int Id,
        HotkeyMainInput MainInput,
        HotkeyModifierMask ModifierMask,
        Action? Callback,
        string Description,
        HotkeyHeldInputState? HoldState = null,
        int WheelDelta = 0);

    internal sealed class MouseHotkeySnapshot
    {
        public static MouseHotkeySnapshot Empty { get; } = new([]);

        private readonly HotkeyCaptureSession? _captureSession;

        private readonly Dictionary<HotkeyMainInput, MouseHotkeyBindingSnapshot[]> _bindingsByInput;

        private MouseHotkeySnapshot(Dictionary<HotkeyMainInput, MouseHotkeyBindingSnapshot[]> bindingsByInput, HotkeyCaptureSession? captureSession = null)
        {
            _captureSession = captureSession;
            _bindingsByInput = bindingsByInput;
        }

        public bool HasBindings => _bindingsByInput.Count > 0;

        public static MouseHotkeySnapshot Create(IEnumerable<MouseHotkeyBindingSnapshot> bindings, HotkeyCaptureSession? captureSession = null)
        {
            Dictionary<HotkeyMainInput, List<MouseHotkeyBindingSnapshot>> grouped = [];
            foreach (MouseHotkeyBindingSnapshot binding in bindings)
            {
                if (!grouped.TryGetValue(binding.MainInput, out List<MouseHotkeyBindingSnapshot>? bucket))
                {
                    bucket = [];
                    grouped[binding.MainInput] = bucket;
                }

                bucket.Add(binding);
            }

            if (grouped.Count == 0)
            {
                return Empty;
            }

            Dictionary<HotkeyMainInput, MouseHotkeyBindingSnapshot[]> finalized = [with(grouped.Count)];
            foreach ((HotkeyMainInput mainInput, List<MouseHotkeyBindingSnapshot> bucket) in grouped)
            {
                finalized[mainInput] = [.. bucket];
            }

            return new MouseHotkeySnapshot(finalized, captureSession);
        }

        public bool TryMatch(HotkeyMainInput mainInput, Func<HotkeyModifierMask> readModifiers, out MouseHotkeyBindingSnapshot binding)
        {
            if (_captureSession?.IsActive != true && _bindingsByInput.TryGetValue(mainInput, out MouseHotkeyBindingSnapshot[]? candidates))
            {
                HotkeyModifierMask activeModifiers = readModifiers();
                foreach (MouseHotkeyBindingSnapshot candidate in candidates)
                {
                    if (candidate.ModifierMask == activeModifiers)
                    {
                        binding = candidate;
                        return true;
                    }
                }
            }

            binding = default;
            return false;
        }
    }

    internal interface IMouseHotkeyCaptureHost : IDisposable
    {
        bool IsRunning { get; }

        bool TryStart(MouseHotkeySnapshot snapshot);

        void UpdateSnapshot(MouseHotkeySnapshot snapshot);

        void Stop();
    }

    internal sealed partial class LowLevelMouseHotkeyThreadHost : IMouseHotkeyCaptureHost
    {
        private const int WH_MOUSE_LL = 14;
        private readonly Dictionary<HotkeyMainInput, HotkeyHeldInputState> _heldInputs = [];
        private const int WM_QUIT = 0x0012;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const int XBUTTON1 = 0x0001;
        private const int XBUTTON2 = 0x0002;
        private const int SM_SWAPBUTTON = 23;
        private const uint PM_NOREMOVE = 0x0000;

        [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        private static partial IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool UnhookWindowsHookEx(IntPtr hhk);

        [LibraryImport("user32.dll")]
        private static partial IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial IntPtr GetModuleHandle(string? lpModuleName);

        [LibraryImport("user32.dll")]
        private static partial short GetAsyncKeyState(int vKey);

        [LibraryImport("user32.dll")]
        private static partial int GetSystemMetrics(int nIndex);

        [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
        private static partial int GetMessage(out NativeMessage lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool TranslateMessage(in NativeMessage lpMsg);

        [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW", SetLastError = true)]
        private static partial IntPtr DispatchMessage(in NativeMessage lpMsg);

        [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [LibraryImport("user32.dll", EntryPoint = "PeekMessageW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool PeekMessage(out NativeMessage lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [LibraryImport("kernel32.dll")]
        private static partial uint GetCurrentThreadId();

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public int PtX;
            public int PtY;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public nuint DwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public IntPtr HWnd;
            public uint Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public NativePoint Pt;
            public uint LPrivate;
        }

        private readonly Logger _logger;
        private readonly Action<MouseHotkeyBindingSnapshot, long> _dispatchMatch;
        private readonly Func<IntPtr>? _setMouseHookInvoker;
        private readonly Lock _stateLock = new();
        private readonly LowLevelMouseProc _hookProc;
        private volatile MouseHotkeySnapshot _snapshot = MouseHotkeySnapshot.Empty;
        private Thread? _worker;
        private uint _workerThreadId;
        private IntPtr _hookId;
        private int _suppressedButtonUps;
        private readonly uint[] _suppressedButtonPressTimes = new uint[8];
        private bool _stopRequested;
        private bool _disposed;

        public LowLevelMouseHotkeyThreadHost(
            Logger logger,
            Action<MouseHotkeyBindingSnapshot, long> dispatchMatch,
            Func<IntPtr>? setMouseHookInvoker = null)
        {
            _logger = logger;
            _dispatchMatch = dispatchMatch;
            _setMouseHookInvoker = setMouseHookInvoker;
            _hookProc = HookCallback;
        }

        public bool IsRunning
        {
            get
            {
                lock (_stateLock)
                {
                    return _hookId != IntPtr.Zero;
                }
            }
        }

        public bool TryStart(MouseHotkeySnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            UpdateSnapshot(snapshot);

            using var started = new ThreadedWin32StartupSignal();
            Exception? startupFailure = null;

            lock (_stateLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_hookId != IntPtr.Zero)
                {
                    return true;
                }

                if (_worker != null && _worker.IsAlive)
                {
                    return false;
                }

                _stopRequested = false;
                started.AddReference();
                try
                {
                    _worker = ThreadedWin32HostHelper.StartBackgroundWorker(
                        () => WorkerLoop(started, ex => Volatile.Write(ref startupFailure, ex)),
                        "AudioPilot.MouseHotkeys");
                }
                catch
                {
                    started.Dispose();
                    throw;
                }
            }

            return ThreadedWin32HostHelper.WaitForStartup(
                started,
                () => Volatile.Read(ref startupFailure),
                () =>
                {
                    lock (_stateLock)
                    {
                        return _hookId != IntPtr.Zero;
                    }
                },
                _logger,
                "HotkeyService",
                $"mouse-hook-start-timeout | timeoutMs={AppConstants.Timing.CleanupWaitMs}");
        }

        public void UpdateSnapshot(MouseHotkeySnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            _snapshot = snapshot;
            uint threadId = _workerThreadId;
            if (threadId != 0) _ = PostThreadMessage(threadId, 0, 0, 0);
        }

        public void Stop()
        {
            Thread? worker;

            lock (_stateLock)
            {
                _stopRequested = true;
                worker = _worker;
            }

            if (worker == null)
            {
                _snapshot = MouseHotkeySnapshot.Empty;
                return;
            }

            _snapshot = MouseHotkeySnapshot.Empty;

            ThreadedWin32HostHelper.RequestStopAndJoin(
                worker,
                () =>
                {
                    lock (_stateLock)
                    {
                        return _workerThreadId;
                    }
                },
                id => PostThreadMessage(id, WM_QUIT, IntPtr.Zero, IntPtr.Zero),
                _logger,
                "HotkeyService",
                $"mouse-hook-stop-timeout | timeoutMs={AppConstants.Timing.CleanupWaitMs}");
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _stopRequested = true;
            }

            Stop();
        }

        internal static int ResolvePhysicalMouseVirtualKey(MouseButton button, bool buttonsSwapped) => button switch
        {
            MouseButton.Left => buttonsSwapped ? 2 : 1,
            MouseButton.Right => buttonsSwapped ? 1 : 2,
            MouseButton.Middle => 4,
            MouseButton.XButton1 => 5,
            MouseButton.XButton2 => 6,
            _ => 0,
        };

        private void WorkerLoop(ThreadedWin32StartupSignal started, Action<Exception?> reportStartupFailure)
        {
            IntPtr installedHookId = IntPtr.Zero;

            try
            {
                _ = PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
                uint currentThreadId = GetCurrentThreadId();
                lock (_stateLock)
                {
                    if (_disposed || _stopRequested)
                    {
                        started.Set();
                        return;
                    }

                    _workerThreadId = currentThreadId;
                }

                installedHookId = InstallMouseHook();
                if (installedHookId == IntPtr.Zero)
                {
                    int errorCode = Marshal.GetLastWin32Error();
                    _logger.Error("HotkeyService", () => $"Failed to install global mouse hook. Win32 Error Code: {errorCode}");
                    reportStartupFailure(new Win32Exception(errorCode));
                    return;
                }

                using var releaseMonitor = new HotkeyRawInputReleaseMonitor(false, (input, time) =>
                {
                    bool shouldClearSuppressedUp = true;
                    if (_heldInputs.TryGetValue(input, out var held))
                    {
                        if (held.ReleasePhysical(time))
                        {
                            _heldInputs.Remove(input);
                        }
                        else
                        {
                            shouldClearSuppressedUp = false;
                        }
                    }
                    if (shouldClearSuppressedUp
                        && input.Kind == HotkeyMainInputKind.MouseButton
                        && (uint)input.MouseButton < (uint)_suppressedButtonPressTimes.Length
                        && unchecked((int)(time - _suppressedButtonPressTimes[(int)input.MouseButton])) >= 0)
                    {
                        _suppressedButtonUps &= ~(1 << (int)input.MouseButton);
                    }
                });
                using var desktopMonitor = new HotkeyDesktopSwitchMonitor(ReleaseHeldInputsForDesktopSwitch,
                    () =>
                    {
                        bool buttonsSwapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
                        return RecoverReleasedHeldInputs(input =>
                        {
                            int vk = ResolvePhysicalMouseVirtualKey(input.MouseButton, buttonsSwapped);
                            return vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0;
                        });
                    });
                lock (_stateLock)
                {
                    if (_disposed || _stopRequested)
                    {
                        started.Set();
                        return;
                    }

                    _hookId = installedHookId;
                }

                reportStartupFailure(null);
                started.Set();

                while (true)
                {
                    int result = GetMessage(out NativeMessage message, IntPtr.Zero, 0, 0);
                    if (result == 0)
                    {
                        break;
                    }

                    if (result < 0)
                    {
                        int errorCode = Marshal.GetLastWin32Error();
                        throw new Win32Exception(errorCode);
                    }

                    releaseMonitor.TrySetEnabled(_heldInputs.Count > 0 || _suppressedButtonUps != 0);
                    _ = TranslateMessage(message);
                    _ = DispatchMessage(message);
                    releaseMonitor.TrySetEnabled(_heldInputs.Count > 0 || _suppressedButtonUps != 0);
                }
            }
            catch (Exception ex)
            {
                reportStartupFailure(ex);
                if (!started.IsSet)
                {
                    started.Set();
                }

                _logger.Error("HotkeyService", "Exception while running global mouse hook host", nameof(TryStart), ex);
            }
            finally
            {
                _suppressedButtonUps = 0;
                Array.Clear(_suppressedButtonPressTimes);
                foreach (var held in _heldInputs.Values) held.Release();
                _heldInputs.Clear();
                if (installedHookId != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(installedHookId);
                }

                lock (_stateLock)
                {
                    _hookId = IntPtr.Zero;
                    _workerThreadId = 0;
                    _worker = null;
                }

                if (!started.IsSet)
                {
                    started.Set();
                }

                started.Dispose();
            }
        }

        private IntPtr InstallMouseHook()
        {
            if (_setMouseHookInvoker != null)
            {
                return _setMouseHookInvoker();
            }

            using Process curProcess = Process.GetCurrentProcess();
            using ProcessModule? curModule = curProcess.MainModule;
            return SetWindowsHookEx(WH_MOUSE_LL, _hookProc, GetModuleHandle(curModule?.ModuleName), 0);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            IntPtr currentHookId = _hookId;
            try
            {
                if (nCode < 0 || currentHookId == IntPtr.Zero)
                {
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                if (!TryParseMouseHookInput(wParam, lParam, out HotkeyMainInput mainInput))
                {
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                int buttonBit = mainInput.Kind == HotkeyMainInputKind.MouseButton
                    ? 1 << (int)mainInput.MouseButton : 0;
                // Finish consumed presses before consulting bindings, which may have changed while the button was held.
                if (wParam.ToInt32() is 0x0202 or 0x0205 or 0x0208 or WM_XBUTTONUP)
                {
                    if (_heldInputs.Remove(mainInput, out var held))
                    {
                        held.Release();
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                        _suppressedButtonUps &= ~buttonBit;
                        return (IntPtr)1;
                    }
                    bool consumedDown = (_suppressedButtonUps & buttonBit) != 0;
                    _suppressedButtonUps &= ~buttonBit;
                    return consumedDown ? (IntPtr)1 : CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                if (_heldInputs.TryGetValue(mainInput, out var previousHold))
                {
                    if (!previousHold.WasPhysicallyReleased) return (IntPtr)1;
                    _heldInputs.Remove(mainInput);
                }
                MouseHotkeySnapshot snapshot = _snapshot;
                if (!snapshot.TryMatch(mainInput, HotkeyModifierHelper.GetActiveModifierMask, out MouseHotkeyBindingSnapshot binding))
                {
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                if (binding.HoldState is { } hold)
                {
                    _heldInputs[mainInput] = hold;
                    if (!hold.Press(unchecked((uint)Marshal.ReadInt32(lParam, 16)))) return (IntPtr)1;
                    _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                    binding = binding with { Callback = hold.CapturePressCallback() };
                }
                else if (mainInput.Kind == HotkeyMainInputKind.MouseWheel)
                {
                    binding = binding with { WheelDelta = unchecked((short)(Marshal.ReadInt32(lParam, 8) >> 16)) };
                }
                _dispatchMatch(binding, Stopwatch.GetTimestamp());
                if (buttonBit != 0 && (uint)mainInput.MouseButton < (uint)_suppressedButtonPressTimes.Length)
                {
                    _suppressedButtonPressTimes[(int)mainInput.MouseButton] = lParam != IntPtr.Zero
                        ? unchecked((uint)Marshal.ReadInt32(lParam, 16))
                        : unchecked((uint)Environment.TickCount);
                    _suppressedButtonUps |= buttonBit;
                    if (_workerThreadId != 0)
                    {
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                    }
                }
                return (IntPtr)1;
            }
            catch (Exception ex)
            {
                TryLogHookCallbackFailure(ex);
                return TryCallNextHook(currentHookId, nCode, wParam, lParam);
            }
        }

        internal IntPtr InvokeHookCallbackForTests(int nCode, IntPtr wParam, IntPtr lParam)
            => HookCallback(nCode, wParam, lParam);

        internal void ReleaseHeldInputsForDesktopSwitch()
        {
            foreach (var held in _heldInputs.Values) held.Release();
        }

        private static readonly MouseButton[] TrackedMouseButtons =
        [
            MouseButton.Left,
            MouseButton.Right,
            MouseButton.Middle,
            MouseButton.XButton1,
            MouseButton.XButton2,
        ];

        internal bool RecoverReleasedHeldInputs(Func<HotkeyMainInput, bool> isDown)
        {
            if (_heldInputs.Count > 0)
            {
                foreach (var input in _heldInputs.Keys.ToArray())
                {
                    if (isDown(input)) continue;
                    if (_heldInputs.Remove(input, out var held)) held.Release();
                    _suppressedButtonUps &= ~(1 << (int)input.MouseButton);
                }
            }
            if (_suppressedButtonUps != 0)
            {
                foreach (MouseButton button in TrackedMouseButtons)
                {
                    int bit = 1 << (int)button;
                    if ((_suppressedButtonUps & bit) != 0 && !isDown(HotkeyMainInput.FromMouseButton(button)))
                    {
                        _suppressedButtonUps &= ~bit;
                    }
                }
            }
            return _heldInputs.Count == 0 && _suppressedButtonUps == 0;
        }

        private void TryLogHookCallbackFailure(Exception exception)
        {
            try
            {
                _logger.Error(
                    "HotkeyService",
                    () => $"mouse-hook-callback-failed | exceptionType={exception.GetType().Name}");
            }
            catch (Exception)
            {
            }
        }

        private static IntPtr TryCallNextHook(IntPtr hookId, int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                return CallNextHookEx(hookId, nCode, wParam, lParam);
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }

        internal static unsafe bool TryParseMouseHookInput(IntPtr wParam, IntPtr lParam, out HotkeyMainInput mainInput)
        {
            mainInput = HotkeyMainInput.None;

            int message = wParam.ToInt32();
            mainInput = message switch
            {
                WM_LBUTTONDOWN or 0x0202 => HotkeyMainInput.FromMouseButton(MouseButton.Left),
                WM_RBUTTONDOWN or 0x0205 => HotkeyMainInput.FromMouseButton(MouseButton.Right),
                WM_MBUTTONDOWN or 0x0208 => HotkeyMainInput.FromMouseButton(MouseButton.Middle),
                _ => HotkeyMainInput.None,
            };

            if (mainInput.HasValue)
            {
                return true;
            }

            if (message is not (WM_XBUTTONDOWN or WM_XBUTTONUP or WM_MOUSEWHEEL or WM_MOUSEHWHEEL) || lParam == IntPtr.Zero)
            {
                return false;
            }

            MsllHookStruct hookData = *(MsllHookStruct*)lParam;
            mainInput = message switch
            {
                WM_XBUTTONDOWN or WM_XBUTTONUP => ((hookData.MouseData >> 16) & 0xFFFF) switch
                {
                    XBUTTON1 => HotkeyMainInput.FromMouseButton(MouseButton.XButton1),
                    XBUTTON2 => HotkeyMainInput.FromMouseButton(MouseButton.XButton2),
                    _ => HotkeyMainInput.None,
                },
                WM_MOUSEWHEEL => ResolveWheelInput(hookData.MouseData, horizontal: false),
                WM_MOUSEHWHEEL => ResolveWheelInput(hookData.MouseData, horizontal: true),
                _ => HotkeyMainInput.None,
            };

            return mainInput.HasValue;
        }

        private static HotkeyMainInput ResolveWheelInput(uint mouseData, bool horizontal)
        {
            short delta = unchecked((short)((mouseData >> 16) & ushort.MaxValue));
            if (delta == 0)
            {
                return HotkeyMainInput.None;
            }

            if (horizontal)
            {
                return delta > 0 ? HotkeyMainInput.WheelRight : HotkeyMainInput.WheelLeft;
            }

            return delta > 0 ? HotkeyMainInput.WheelUp : HotkeyMainInput.WheelDown;
        }
    }
}
