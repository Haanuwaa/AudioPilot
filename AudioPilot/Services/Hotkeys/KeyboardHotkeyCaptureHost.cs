using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys
{
    internal readonly record struct KeyboardHotkeyEvent(long Timestamp, uint MessageTime, nint FallbackForeground = 0, uint? ReleasedPressTime = null);

    internal readonly record struct KeyboardHotkeyBindingSnapshot(
        int Id,
        HotkeyMainInput MainInput,
        HotkeyModifierMask ModifierMask,
        Action? Callback,
        string Description,
        bool UseOsDelivery = false,
        HotkeyHeldInputState? HoldState = null,
        bool AllowRepeat = false);

    internal sealed class KeyboardHotkeySnapshot
    {
        public static KeyboardHotkeySnapshot Empty { get; } = new([]);

        private readonly HotkeyCaptureSession? _captureSession;

        private readonly Dictionary<HotkeyMainInput, KeyboardHotkeyBindingSnapshot[]> _bindingsByInput;

        private KeyboardHotkeySnapshot(Dictionary<HotkeyMainInput, KeyboardHotkeyBindingSnapshot[]> bindingsByInput, HotkeyCaptureSession? captureSession = null)
        {
            _captureSession = captureSession;
            _bindingsByInput = bindingsByInput;
        }

        public bool HasBindings => _bindingsByInput.Count > 0;

        public static KeyboardHotkeySnapshot Create(IEnumerable<KeyboardHotkeyBindingSnapshot> bindings, HotkeyCaptureSession? captureSession = null)
        {
            Dictionary<HotkeyMainInput, List<KeyboardHotkeyBindingSnapshot>> grouped = [];
            foreach (KeyboardHotkeyBindingSnapshot binding in bindings)
            {
                if (!grouped.TryGetValue(binding.MainInput, out List<KeyboardHotkeyBindingSnapshot>? bucket))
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

            Dictionary<HotkeyMainInput, KeyboardHotkeyBindingSnapshot[]> finalized = [with(grouped.Count)];
            foreach ((HotkeyMainInput mainInput, List<KeyboardHotkeyBindingSnapshot> bucket) in grouped)
            {
                finalized[mainInput] = [.. bucket];
            }

            return new KeyboardHotkeySnapshot(finalized, captureSession);
        }

        public bool TryMatch(HotkeyMainInput mainInput, HotkeyModifierMask activeModifiers, out KeyboardHotkeyBindingSnapshot binding)
        {
            if (_captureSession?.IsActive != true && _bindingsByInput.TryGetValue(mainInput, out KeyboardHotkeyBindingSnapshot[]? candidates))
            {
                foreach (KeyboardHotkeyBindingSnapshot candidate in candidates)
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

        public bool TryMatch(HotkeyMainInput mainInput, Func<HotkeyModifierMask> readModifiers, out KeyboardHotkeyBindingSnapshot binding)
        {
            if (_captureSession?.IsActive != true && _bindingsByInput.TryGetValue(mainInput, out KeyboardHotkeyBindingSnapshot[]? candidates))
            {
                HotkeyModifierMask activeModifiers = readModifiers();
                foreach (KeyboardHotkeyBindingSnapshot candidate in candidates)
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

    internal interface IKeyboardHotkeyCaptureHost : IDisposable
    {
        bool IsRunning { get; }

        bool TryStart(KeyboardHotkeySnapshot snapshot);

        void UpdateSnapshot(KeyboardHotkeySnapshot snapshot);

        void Stop();
    }

    internal sealed partial class LowLevelKeyboardHotkeyThreadHost : IKeyboardHotkeyCaptureHost
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int InjectedInput = 0x10;
        private readonly Dictionary<HotkeyMainInput, HotkeyHeldInputState> _heldInputs = [];
        private readonly Dictionary<HotkeyMainInput, uint> _pressedInputs = [];
        private readonly Dictionary<HotkeyMainInput, uint> _repeatingInputs = [];
        private readonly Dictionary<HotkeyMainInput, (KeyboardHotkeyBindingSnapshot Binding, uint PressTime)> _forwardedInputs = [];
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_QUIT = 0x0012;
        private const uint PM_NOREMOVE = 0x0000;

        [LibraryImport("user32.dll")]
        internal static partial nint GetForegroundWindow();

        [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        private static partial IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool UnhookWindowsHookEx(IntPtr hhk);

        [LibraryImport("user32.dll")]
        private static partial IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial IntPtr GetModuleHandle(string? lpModuleName);

        [LibraryImport("user32.dll")]
        private static partial short GetAsyncKeyState(int vKey);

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

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KbdllHookStruct
        {
            public uint VkCode;
            public uint ScanCode;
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
        private readonly Action<KeyboardHotkeyBindingSnapshot, KeyboardHotkeyEvent> _dispatchMatch;
        private readonly Func<nint> _getForegroundWindow;
        private readonly Func<IntPtr>? _setKeyboardHookInvoker;
        private readonly Lock _stateLock = new();
        private readonly LowLevelKeyboardProc _hookProc;
        private volatile KeyboardHotkeySnapshot _snapshot = KeyboardHotkeySnapshot.Empty;
        private Thread? _worker;
        private uint _workerThreadId;
        private IntPtr _hookId;
        private bool _stopRequested;
        private bool _disposed;

        public LowLevelKeyboardHotkeyThreadHost(
            Logger logger,
            Action<KeyboardHotkeyBindingSnapshot, KeyboardHotkeyEvent> dispatchMatch,
            Func<IntPtr>? setKeyboardHookInvoker = null,
            Func<nint>? getForegroundWindow = null)
        {
            _logger = logger;
            _dispatchMatch = dispatchMatch;
            _setKeyboardHookInvoker = setKeyboardHookInvoker;
            _getForegroundWindow = getForegroundWindow ?? GetForegroundWindow;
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

        public bool TryStart(KeyboardHotkeySnapshot snapshot)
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
                        "AudioPilot.KeyboardHotkeys");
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
                $"keyboard-hook-start-timeout | timeoutMs={AppConstants.Timing.CleanupWaitMs}");
        }

        public void UpdateSnapshot(KeyboardHotkeySnapshot snapshot)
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
                _snapshot = KeyboardHotkeySnapshot.Empty;
                return;
            }

            _snapshot = KeyboardHotkeySnapshot.Empty;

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
                $"keyboard-hook-stop-timeout | timeoutMs={AppConstants.Timing.CleanupWaitMs}");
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

                installedHookId = InstallKeyboardHook();
                if (installedHookId == IntPtr.Zero)
                {
                    int errorCode = Marshal.GetLastWin32Error();
                    _logger.Error("HotkeyService", () => $"Failed to install global keyboard hook. Win32 Error Code: {errorCode}");
                    reportStartupFailure(new Win32Exception(errorCode));
                    return;
                }

                using var releaseMonitor = new HotkeyRawInputReleaseMonitor(true, HandleRawInputRelease);
                using var desktopMonitor = new HotkeyDesktopSwitchMonitor(ReleaseHeldInputsForDesktopSwitch,
                    () => RecoverReleasedHeldInputs(input => (GetAsyncKeyState((int)input.KeyboardVirtualKey) & 0x8000) != 0));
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

                    releaseMonitor.TrySetEnabled(HasTrackedReleaseInputs);
                    _ = TranslateMessage(message);
                    _ = DispatchMessage(message);
                    releaseMonitor.TrySetEnabled(HasTrackedReleaseInputs);
                }
            }
            catch (Exception ex)
            {
                reportStartupFailure(ex);
                if (!started.IsSet)
                {
                    started.Set();
                }

                _logger.Error("HotkeyService", "Exception while running global keyboard hook host", nameof(TryStart), ex);
            }
            finally
            {
                foreach (var held in _heldInputs.Values) held.Release();
                _heldInputs.Clear();
                _pressedInputs.Clear();
                _repeatingInputs.Clear();
                _forwardedInputs.Clear();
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

        private IntPtr InstallKeyboardHook()
        {
            if (_setKeyboardHookInvoker != null)
            {
                return _setKeyboardHookInvoker();
            }

            using Process curProcess = Process.GetCurrentProcess();
            using ProcessModule? curModule = curProcess.MainModule;
            return SetWindowsHookEx(WH_KEYBOARD_LL, _hookProc, GetModuleHandle(curModule?.ModuleName), 0);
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

                bool release = wParam == (IntPtr)0x0101 || wParam == (IntPtr)0x0105;
                if (!TryParseKeyboardHookInput(release ? (IntPtr)WM_KEYDOWN : wParam, lParam, out HotkeyMainInput mainInput, out KbdllHookStruct hookData))
                {
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                if (release)
                {
                    if (_heldInputs.Remove(mainInput, out var held))
                    {
                        held.Release();
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                        return (IntPtr)1;
                    }
                    if (_pressedInputs.Remove(mainInput) || _repeatingInputs.Remove(mainInput))
                    {
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                        return (IntPtr)1;
                    }
                    if ((hookData.Flags & InjectedInput) == 0 && _forwardedInputs.Remove(mainInput, out var forwarded))
                    {
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                        ReportForwardedRelease(forwarded.Binding, forwarded.PressTime);
                    }
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }
                if (_heldInputs.TryGetValue(mainInput, out var previousHold))
                {
                    if (!previousHold.WasPhysicallyReleased) return (IntPtr)1;
                    _heldInputs.Remove(mainInput);
                }
                if (_pressedInputs.ContainsKey(mainInput)) return (IntPtr)1;
                if (_forwardedInputs.ContainsKey(mainInput)) return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                KeyboardHotkeySnapshot snapshot = _snapshot;
                if (!snapshot.TryMatch(mainInput, HotkeyModifierHelper.GetActiveModifierMask, out KeyboardHotkeyBindingSnapshot binding))
                {
                    return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                }

                uint messageTime = hookData.Time;
                if (binding.UseOsDelivery)
                {
                    if ((hookData.Flags & InjectedInput) != 0)
                        return CallNextHookEx(currentHookId, nCode, wParam, lParam);

                    bool hasRelease = mainInput.Key is not (Key.Pause or Key.PrintScreen);
                    if (hasRelease)
                    {
                        _forwardedInputs.Add(mainInput, (binding, messageTime));
                        _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                    }
                    // A passive observation gives native delivery the first chance and leaves the entire stroke available.
                    _dispatchMatch(binding, new(Stopwatch.GetTimestamp(), messageTime, _getForegroundWindow()));
                    try
                    {
                        return CallNextHookEx(currentHookId, nCode, wParam, lParam);
                    }
                    finally
                    {
                        if (!hasRelease) ReportForwardedRelease(binding, messageTime);
                    }
                }

                if (binding.HoldState is { } hold)
                {
                    _heldInputs[mainInput] = hold;
                    if (!hold.Press(messageTime)) return (IntPtr)1;
                    _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                    binding = binding with { Callback = hold.CapturePressCallback() };
                }
                // These pulse keys do not reliably provide a sustained press/release pair.
                else if (mainInput.Key is not (Key.Pause or Key.PrintScreen))
                {
                    if (binding.AllowRepeat)
                    {
                        _repeatingInputs[mainInput] = messageTime;
                    }
                    else
                    {
                        _pressedInputs[mainInput] = messageTime;
                    }
                    _ = PostThreadMessage(_workerThreadId, 0, 0, 0);
                }
                _dispatchMatch(binding, new(Stopwatch.GetTimestamp(), messageTime));
                return (IntPtr)1;
            }
            catch (Exception ex)
            {
                TryLogHookCallbackFailure(ex);
                return TryCallNextHook(currentHookId, nCode, wParam, lParam);
            }
        }

        internal bool HasTrackedReleaseInputs => _heldInputs.Count > 0 || _pressedInputs.Count > 0 || _repeatingInputs.Count > 0 || _forwardedInputs.Count > 0;

        internal void HandleRawInputRelease(HotkeyMainInput input, uint time)
        {
            if (_heldInputs.TryGetValue(input, out var held) && held.ReleasePhysical(time))
            {
                _heldInputs.Remove(input);
            }

            if (_pressedInputs.TryGetValue(input, out uint pressedAt) && unchecked((int)(time - pressedAt)) >= 0)
            {
                _pressedInputs.Remove(input);
            }

            if (_repeatingInputs.TryGetValue(input, out uint repeatedAt) && unchecked((int)(time - repeatedAt)) >= 0)
            {
                _repeatingInputs.Remove(input);
            }

            if (_forwardedInputs.TryGetValue(input, out var forwarded) && unchecked((int)(time - forwarded.PressTime)) >= 0)
            {
                _forwardedInputs.Remove(input);
                ReportForwardedRelease(forwarded.Binding, forwarded.PressTime);
            }
        }

        internal IntPtr InvokeHookCallbackForTests(int nCode, IntPtr wParam, IntPtr lParam)
            => HookCallback(nCode, wParam, lParam);

        internal void ReleaseHeldInputsForDesktopSwitch()
        {
            foreach (var held in _heldInputs.Values) held.Release();
        }

        private void ReportForwardedRelease(KeyboardHotkeyBindingSnapshot binding, uint pressTime)
            => _dispatchMatch(binding, new(0, unchecked((uint)Environment.TickCount), ReleasedPressTime: pressTime));

        internal bool RecoverReleasedHeldInputs(Func<HotkeyMainInput, bool> isDown)
        {
            if (_heldInputs.Count > 0)
            {
                foreach (var input in _heldInputs.Keys.ToArray())
                {
                    if (!isDown(input) && _heldInputs.Remove(input, out var held))
                        held.Release();
                }
            }
            if (_pressedInputs.Count > 0)
            {
                foreach (var input in _pressedInputs.Keys.ToArray())
                    if (!isDown(input)) _pressedInputs.Remove(input);
            }
            if (_repeatingInputs.Count > 0)
            {
                foreach (var input in _repeatingInputs.Keys.ToArray())
                    if (!isDown(input)) _repeatingInputs.Remove(input);
            }
            if (_forwardedInputs.Count > 0)
            {
                foreach (var input in _forwardedInputs.Keys.ToArray())
                {
                    if (!isDown(input) && _forwardedInputs.Remove(input, out var forwarded))
                        ReportForwardedRelease(forwarded.Binding, forwarded.PressTime);
                }
            }
            return _heldInputs.Count == 0 && _pressedInputs.Count == 0 && _repeatingInputs.Count == 0 && _forwardedInputs.Count == 0;
        }

        private void TryLogHookCallbackFailure(Exception exception)
        {
            try
            {
                _logger.Error(
                    "HotkeyService",
                    () => $"keyboard-hook-callback-failed | exceptionType={exception.GetType().Name}");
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

        internal static bool TryParseKeyboardHookInput(IntPtr wParam, IntPtr lParam, out HotkeyMainInput mainInput)
            => TryParseKeyboardHookInput(wParam, lParam, out mainInput, out _);

        private static unsafe bool TryParseKeyboardHookInput(IntPtr wParam, IntPtr lParam, out HotkeyMainInput mainInput, out KbdllHookStruct hookData)
        {
            mainInput = HotkeyMainInput.None;
            hookData = default;
            int message = wParam.ToInt32();
            if (message is not (WM_KEYDOWN or WM_SYSKEYDOWN) || lParam == IntPtr.Zero)
            {
                return false;
            }

            hookData = *(KbdllHookStruct*)lParam;
            if (hookData.DwExtraInfo == AppConstants.Hotkeys.SyntheticMediaInputMarker)
            {
                return false;
            }

            mainInput = HotkeyMainInput.FromKeyboard(KeyInterop.KeyFromVirtualKey(unchecked((int)hookData.VkCode)));
            return mainInput.HasValue;
        }
    }
}
