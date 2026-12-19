using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Services.Hotkeys;

/// <summary>
/// Zero-dependency Windows WinMM (<c>winmm.dll</c>) MIDI input backend using <c>CALLBACK_WINDOW</c> on a dedicated
/// hidden worker window. Stays completely dormant (zero threads, zero windows, zero open MIDI ports) until
/// activated via <see cref="SetActive"/>.
/// </summary>
public sealed partial class WinMmMidiInputBackend(Logger? logger = null) : IMidiInputBackend
{
    private const uint WmQuit = 0x0012;
    private const uint WmTimer = 0x0113;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmDeviceChange = 0x0219;
    private const uint WmInitRefresh = 0x8001; // WM_APP + 1

    private const uint MmMimClose = 0x03C2;
    private const uint MmMimData = 0x03C3;

    private const nint PbtApmResumeSuspend = 0x0007;
    private const nint PbtApmResumeAutomatic = 0x0012;

    private const nint DbtDevNodesChanged = 0x0007;
    private const nint DbtDeviceArrival = 0x8000;
    private const nint DbtDeviceRemoveComplete = 0x8004;

    private const uint CallbackWindow = 0x00010000;
    private const uint MmsysErrNoError = 0;
    private const uint MmsysErrAllocated = 4;

    private const nuint RefreshTimerId = 1;
    private const nuint BusyRetryTimerId = 2;
    private const uint RefreshDebounceMs = 250;
    private const uint BusyRetryIntervalMs = 4000;
    private const int MaxTransientOpenRetries = 3;
    private const uint MaxMidiPorts = 64;
    private const int MaxProductNameChars = 32;

    internal readonly record struct MidiPortFingerprint(ushort Mid, ushort Pid, uint DriverVersion, string Name, bool CapsValid = true);

    private readonly record struct OpenPortEntry(int PortId, uint DeviceId);

    private sealed class WorkerContext
    {
        public readonly Dictionary<nint, OpenPortEntry> OpenPortsByHandle = [];
        public readonly Dictionary<uint, nint> OpenHandleByDeviceId = [];
        public MidiPortFingerprint[] LastDeviceSnapshot = [];
        public int NextPortId = 1;
        public bool BusyRetryTimerArmed;
        public int TransientOpenRetriesRemaining;
        public int ForceReopenOnNextRefresh;
        public Thread? Thread;
        public uint ThreadId;
        public nint Window;
        public int StopRequested;
        public volatile MidiInputState State = MidiInputState.Starting;
        public readonly TaskCompletionSource InitialScan = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Logger _logger = logger ?? Logger.Instance;
    private readonly Lock _lifecycleSync = new();
    private readonly Lock _statusSync = new();
    private readonly Lock _filterSync = new();

    private WorkerContext? _currentWorker;
    private volatile bool _activationRequested;
    private string[] _includedPortPatterns = [];
    private string[] _excludedPortPatterns = [];
    private int _openPortCount;
    private int _busyPortCount;
    private volatile bool _disposed;

    public event Action<int, uint>? ShortMessageReceived;
    public event Action<int>? PortClosed;

    public MidiInputState State
    {
        get
        {
            if (_disposed || !_activationRequested) return MidiInputState.Idle;
            var worker = Volatile.Read(ref _currentWorker);
            if (worker == null) return MidiInputState.Failed;
            return Volatile.Read(ref worker.StopRequested) == 0 ? worker.State : MidiInputState.Starting;
        }
    }

    public Task InitialScan => Volatile.Read(ref _currentWorker)?.InitialScan.Task ?? Task.CompletedTask;

    public (int OpenPortCount, int BusyPortCount) CapturePassiveStatus()
    {
        lock (_statusSync)
        {
            return _disposed ? (0, 0) : (_openPortCount, _busyPortCount);
        }
    }

    private static readonly MidiPortDiscovery Discovery = new(() => ExtractPortNames(CaptureDeviceSnapshot(strict: true)));

    /// <summary>Lists WinMM input ports without opening them or starting the input worker.</summary>
    internal static Task<MidiPortScan> DiscoverAsync() => Discovery.ScanAsync();

    internal static IReadOnlyList<string> ExtractPortNames(ReadOnlySpan<MidiPortFingerprint> snapshot)
    {
        if (snapshot.IsEmpty)
        {
            return [];
        }

        List<string> names = [with(snapshot.Length)];
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (!snapshot[i].CapsValid || string.IsNullOrWhiteSpace(snapshot[i].Name))
            {
                continue;
            }

            names.Add(snapshot[i].Name.Trim());
        }

        return names;
    }

    internal static bool IsPortEligible(
        in MidiPortFingerprint port,
        IReadOnlyList<string> includedPatterns,
        IReadOnlyList<string> excludedPatterns) =>
        port.CapsValid && MidiPortFilter.ShouldOpenPort(port.Name, includedPatterns, excludedPatterns);

    public void SetPortFilter(IReadOnlyList<string>? includedPorts, IReadOnlyList<string>? excludedPorts)
    {
        string[] included = [.. MidiPortFilter.NormalizePatterns(includedPorts)];
        string[] excluded = [.. MidiPortFilter.NormalizePatterns(excludedPorts)];

        bool changed;
        lock (_filterSync)
        {
            changed = !ArePatternArraysEqual(_includedPortPatterns, included)
                || !ArePatternArraysEqual(_excludedPortPatterns, excluded);
            if (changed)
            {
                _includedPortPatterns = included;
                _excludedPortPatterns = excluded;
            }
        }

        if (!changed || _disposed)
        {
            return;
        }

        // Only signal an already-running worker; updating the filter must never wake a dormant backend.
        WorkerContext? worker = Volatile.Read(ref _currentWorker);
        if (worker != null && Volatile.Read(ref worker.StopRequested) == 0)
        {
            Volatile.Write(ref worker.ForceReopenOnNextRefresh, 1);
            nint window = Volatile.Read(ref worker.Window);
            if (window != 0)
            {
                _ = PostMessage(window, WmInitRefresh, 0, 0);
            }
        }
    }

    public void SetActive(bool active)
    {
        lock (_lifecycleSync)
        {
            _activationRequested = active;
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

    private bool IsActiveWorker(WorkerContext context) =>
        !_disposed
        && Volatile.Read(ref context.StopRequested) == 0
        && ReferenceEquals(Volatile.Read(ref _currentWorker), context);

    private void StartWorkerLocked()
    {
        if (_disposed)
        {
            return;
        }

        WorkerContext? previous = Volatile.Read(ref _currentWorker);
        if (previous?.Thread?.IsAlive == true)
        {
            // A blocked driver cannot be interrupted by posting WM_QUIT. Do not stack replacement workers.
            if (Volatile.Read(ref previous.StopRequested) != 0)
                _logger.Warning("WinMmMidiInput", "midi-input-previous-worker-still-stopping");
            return;
        }

        _currentWorker = null;
        var context = new WorkerContext();
        using var started = new ManualResetEventSlim(false);
        var worker = new Thread(() => RunMessageLoop(context, started))
        {
            IsBackground = true,
            Name = "AudioPilot.WinMmMidiInput",
        };
        context.Thread = worker;
        _currentWorker = context;
        try { worker.Start(); }
        catch
        {
            _currentWorker = null;
            throw;
        }

        if (!started.Wait(AppConstants.Timing.CleanupWaitMs))
        {
            _logger.Warning("WinMmMidiInput", () => "midi-input-start-timeout");
        }
    }

    private void ResumeRequestedActivation()
    {
        lock (_lifecycleSync)
        {
            if (!_disposed && _activationRequested && _currentWorker == null) StartWorkerLocked();
        }
    }

    private void StopWorkerLocked()
    {
        WorkerContext? context = _currentWorker;
        if (context == null)
        {
            UpdateCounts(0, 0);
            return;
        }

        _ = Interlocked.Exchange(ref context.StopRequested, 1);
        context.InitialScan.TrySetResult();
        Thread? worker = context.Thread;
        bool exited = worker == null || StopAndJoinWorker(context, worker);
        if (exited && ReferenceEquals(_currentWorker, context))
        {
            _currentWorker = null;
        }

        UpdateCounts(0, 0);
    }

    private bool StopAndJoinWorker(WorkerContext context, Thread worker)
    {
        // Guard against self-join if deactivation is ever triggered on the MIDI worker thread itself.
        if (ReferenceEquals(Thread.CurrentThread, worker))
        {
            uint tid = Volatile.Read(ref context.ThreadId);
            if (tid != 0)
            {
                _ = PostThreadMessage(tid, WmQuit, 0, 0);
            }

            return false;
        }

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
            _logger.Warning("WinMmMidiInput", () => "midi-input-stop-timeout");
            return false;
        }

        return true;
    }

    private void RunMessageLoop(WorkerContext context, ManualResetEventSlim startedSignal)
    {
        nint window = 0;
        string? className = null;
        WindowProc? windowProc = null;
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
            string name = $"AudioPilot.WinMmMidiInput.{Guid.NewGuid():N}";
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
                    _logger.Warning("WinMmMidiInput", () => $"midi-input-register-class-failed | win32={err}");
                    return;
                }

                className = name;
            }
            finally
            {
                Marshal.FreeHGlobal(classNamePtr);
            }

            // Use a hidden zero-size top-level window (parent 0, no WS_VISIBLE) so Windows delivers both
            // CALLBACK_WINDOW MIDI messages (MM_MIM_DATA / MM_MIM_CLOSE) and broadcast WM_DEVICECHANGE hotplug events.
            window = CreateWindowEx(0, name, string.Empty, 0, 0, 0, 0, 0, 0, 0, GetModuleHandle(null), 0);
            if (window == 0)
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warning("WinMmMidiInput", () => $"midi-input-create-window-failed | win32={err}");
                return;
            }

            Volatile.Write(ref context.Window, window);
            if (!IsActiveWorker(context))
            {
                return;
            }

            // Signal startup before opening kernel MIDI ports so UI focus changes never stall on driver I/O.
            if (!PostMessage(window, WmInitRefresh, 0, 0))
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warning("WinMmMidiInput", () => $"midi-input-start-post-failed | win32={err}");
                return;
            }
            TrySetStartupSignal(startedSignal);
            signaled = true;

            while (Volatile.Read(ref context.StopRequested) == 0 && GetMessage(out Msg message, 0, 0, 0) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
                if (context.State == MidiInputState.Failed) break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warning("WinMmMidiInput", () => $"midi-input-loop-failed | error={ex.GetType().Name}", nameof(RunMessageLoop), ex);
        }
        finally
        {
            Volatile.Write(ref context.ThreadId, 0);
            context.State = MidiInputState.Failed;

            if (window != 0)
            {
                _ = KillTimer(window, RefreshTimerId);
                _ = KillTimer(window, BusyRetryTimerId);
                context.BusyRetryTimerArmed = false;
            }

            CloseAllPorts(context, notifyClosed: true);
            Volatile.Write(ref context.Window, 0);

            if (window != 0)
            {
                _ = DestroyWindow(window);
            }

            if (className != null)
            {
                _ = UnregisterClass(className, GetModuleHandle(null));
            }

            if (ReferenceEquals(Volatile.Read(ref _currentWorker), context))
            {
                UpdateCounts(0, 0);
                _ = Interlocked.CompareExchange(ref _currentWorker, null, context);
                // Do not acquire the lifecycle lock from the thread that Stop may be joining.
                if (Volatile.Read(ref context.StopRequested) != 0 && !_disposed)
                    ThreadPool.UnsafeQueueUserWorkItem(static owner => owner.ResumeRequestedActivation(), this, preferLocal: false);
            }

            GC.KeepAlive(windowProc);
            context.InitialScan.TrySetResult();
            // A caller may immediately retry. Retire the failed worker before releasing it.
            if (!signaled) TrySetStartupSignal(startedSignal);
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

            if (message == MmMimData)
            {
                if (context.OpenPortsByHandle.TryGetValue(wParam, out OpenPortEntry entry))
                {
                    uint rawMessage = unchecked((uint)lParam);
                    EmitShortMessage(entry.PortId, rawMessage);
                }

                return 0;
            }

            if (message == MmMimClose)
            {
                if (context.OpenPortsByHandle.Remove(wParam, out OpenPortEntry closedEntry))
                {
                    if (context.OpenHandleByDeviceId.TryGetValue(closedEntry.DeviceId, out nint trackedHandle)
                        && trackedHandle == wParam)
                    {
                        context.OpenHandleByDeviceId.Remove(closedEntry.DeviceId);
                    }

                    UpdateOpenPortCount(context.OpenPortsByHandle.Count);
                    EmitPortClosed(closedEntry.PortId);
                    _ = SetTimer(window, RefreshTimerId, RefreshDebounceMs, 0);
                }

                return 0;
            }

            if (message == WmInitRefresh)
            {
                _ = Interlocked.Exchange(ref context.ForceReopenOnNextRefresh, 0);
                RefreshPorts(context, forceReopen: true);
                // Posting the message only confirms that the window exists. A
                // cold driver can still be enumerating the first set of ports.
                context.State = MidiInputState.Running;
                context.InitialScan.TrySetResult();
                return 0;
            }

            if (message == WmPowerBroadcast
                && wParam is PbtApmResumeAutomatic or PbtApmResumeSuspend)
            {
                Volatile.Write(ref context.ForceReopenOnNextRefresh, 1);
                _ = SetTimer(window, RefreshTimerId, RefreshDebounceMs, 0);
                return 1;
            }

            if (message == WmDeviceChange
                && wParam is DbtDevNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete)
            {
                _ = SetTimer(window, RefreshTimerId, RefreshDebounceMs, 0);
                return 0;
            }

            if (message == WmTimer)
            {
                nuint timerId = (nuint)wParam;
                if (timerId == RefreshTimerId)
                {
                    _ = KillTimer(window, RefreshTimerId);
                    bool forceReopen = Interlocked.Exchange(ref context.ForceReopenOnNextRefresh, 0) != 0;
                    RefreshPorts(context, forceReopen);
                    return 0;
                }

                if (timerId == BusyRetryTimerId)
                {
                    RefreshPorts(context, forceReopen: false);
                    return 0;
                }
            }
        }
        catch (Exception ex)
        {
            if (message == WmInitRefresh && context.State == MidiInputState.Starting)
                context.State = MidiInputState.Failed;
            _logger.Warning("WinMmMidiInput", $"midi-input-wndproc-failed | message=0x{message:X} error={ex.GetType().Name}", nameof(WndProc), ex);
        }

        return DefWindowProc(window, message, wParam, lParam);
    }

    private void RefreshPorts(WorkerContext context, bool forceReopen)
    {
        if (!IsActiveWorker(context) || Volatile.Read(ref context.Window) == 0)
        {
            return;
        }

        string[] includedPatterns;
        string[] excludedPatterns;
        lock (_filterSync)
        {
            includedPatterns = _includedPortPatterns;
            excludedPatterns = _excludedPortPatterns;
        }

        MidiPortFingerprint[] currentSnapshot = CaptureDeviceSnapshot();
        if (!IsActiveWorker(context)) return;
        bool[] eligible = new bool[currentSnapshot.Length];
        int eligibleCount = 0;
        for (int i = 0; i < currentSnapshot.Length; i++)
        {
            if (IsPortEligible(in currentSnapshot[i], includedPatterns, excludedPatterns))
            {
                eligible[i] = true;
                eligibleCount++;
            }
        }

        bool sameTopology = !forceReopen && AreSnapshotsEqual(context.LastDeviceSnapshot, currentSnapshot);
        if (sameTopology && context.OpenPortsByHandle.Count == eligibleCount)
        {
            context.TransientOpenRetriesRemaining = 0;
            SyncBusyRetryTimer(context, shouldRetry: false);
            return;
        }

        if (!sameTopology)
        {
            // Device indices can shift when MIDI hardware is added/removed; cleanly reopen all eligible ports.
            CloseAllPorts(context, notifyClosed: true);
            context.LastDeviceSnapshot = currentSnapshot;
            context.TransientOpenRetriesRemaining = MaxTransientOpenRetries;
        }

        int openCount = context.OpenPortsByHandle.Count;
        int busyCount = 0;
        int transientFailureCount = 0;
        for (uint deviceId = 0; deviceId < (uint)currentSnapshot.Length; deviceId++)
        {
            if (!IsActiveWorker(context))
            {
                break;
            }

            if (!eligible[deviceId])
            {
                continue;
            }

            // Preserve already-open ports when retrying busy ports on an unchanged topology.
            if (context.OpenHandleByDeviceId.ContainsKey(deviceId))
            {
                continue;
            }

            uint openErr = MidiInOpen(out nint handle, deviceId, Volatile.Read(ref context.Window), 0, CallbackWindow);
            if (openErr == MmsysErrNoError && handle != 0)
            {
                uint startErr = MidiInStart(handle);
                if (startErr == MmsysErrNoError)
                {
                    int portId = context.NextPortId++;
                    context.OpenPortsByHandle[handle] = new OpenPortEntry(portId, deviceId);
                    context.OpenHandleByDeviceId[deviceId] = handle;
                    openCount++;
                }
                else
                {
                    _ = MidiInClose(handle);
                    transientFailureCount++;
                    _logger.Debug("WinMmMidiInput", () => $"midi-port-start-failed | index={deviceId} mmresult={startErr}");
                }
            }
            else if (openErr == MmsysErrAllocated)
            {
                busyCount++;
                _logger.Debug("WinMmMidiInput", () => $"midi-port-busy | index={deviceId}");
            }
            else
            {
                transientFailureCount++;
                _logger.Debug("WinMmMidiInput", () => $"midi-port-open-failed | index={deviceId} mmresult={openErr}");
            }
        }

        bool shouldRetryTransient = false;
        if (transientFailureCount > 0 && context.TransientOpenRetriesRemaining > 0)
        {
            context.TransientOpenRetriesRemaining--;
            shouldRetryTransient = true;
        }
        else if (transientFailureCount == 0)
        {
            context.TransientOpenRetriesRemaining = 0;
        }

        if (!IsActiveWorker(context)) return;
        UpdateCounts(openCount, busyCount);
        SyncBusyRetryTimer(context, shouldRetry: busyCount > 0 || shouldRetryTransient);
        if (_logger.IsEnabled(LogLevel.Debug))
        {
            _logger.Debug("WinMmMidiInput", () => $"midi-ports-refreshed | detected={currentSnapshot.Length} eligible={eligibleCount} open={openCount} busy={busyCount} transientErrors={transientFailureCount}");
        }
    }

    private static bool ArePatternArraysEqual(string[] left, string[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void SyncBusyRetryTimer(WorkerContext context, bool shouldRetry)
    {
        if (context.Window == 0)
        {
            return;
        }

        if (shouldRetry && !context.BusyRetryTimerArmed)
        {
            if (SetTimer(context.Window, BusyRetryTimerId, BusyRetryIntervalMs, 0) != 0)
            {
                context.BusyRetryTimerArmed = true;
            }
        }
        else if (!shouldRetry && context.BusyRetryTimerArmed)
        {
            _ = KillTimer(context.Window, BusyRetryTimerId);
            context.BusyRetryTimerArmed = false;
        }
    }

    private void CloseAllPorts(WorkerContext context, bool notifyClosed)
    {
        if (context.OpenPortsByHandle.Count == 0)
        {
            return;
        }

        KeyValuePair<nint, OpenPortEntry>[] entries = [.. context.OpenPortsByHandle];
        context.OpenPortsByHandle.Clear();
        context.OpenHandleByDeviceId.Clear();
        UpdateCounts(0, 0);

        for (int i = 0; i < entries.Length; i++)
        {
            nint handle = entries[i].Key;
            int portId = entries[i].Value.PortId;
            try
            {
                _ = MidiInStop(handle);
                _ = MidiInReset(handle);
                _ = MidiInClose(handle);
            }
            catch (Exception ex)
            {
                _logger.Debug("WinMmMidiInput", () => $"midi-port-close-failed | error={ex.GetType().Name}");
            }

            if (notifyClosed)
            {
                EmitPortClosed(portId);
            }
        }
    }

    private static unsafe MidiPortFingerprint[] CaptureDeviceSnapshot(bool strict = false)
    {
        uint count = Math.Min(MidiInGetNumDevs(), MaxMidiPorts);
        if (count == 0)
        {
            return [];
        }

        MidiPortFingerprint[] result = new MidiPortFingerprint[count];
        uint capsSize = (uint)Marshal.SizeOf<MidiInCapsW>();
        for (uint i = 0; i < count; i++)
        {
            MidiInCapsW caps = default;
            if (MidiInGetDevCapsW((nuint)i, &caps, capsSize) == MmsysErrNoError)
            {
                string name = ReadBoundedProductName(in caps);
                result[i] = new MidiPortFingerprint(caps.Mid, caps.Pid, caps.DriverVersion, name);
            }
            else if (strict)
            {
                throw new InvalidOperationException("MIDI port information unavailable.");
            }
        }

        return result;
    }

    internal static unsafe string ReadBoundedProductName(in MidiInCapsW caps)
    {
        fixed (char* ptr = caps.ProductName)
        {
            ReadOnlySpan<char> span = new(ptr, MaxProductNameChars);
            int nulIndex = span.IndexOf('\0');
            return nulIndex >= 0 ? new string(span[..nulIndex]) : new string(span);
        }
    }

    private static bool AreSnapshotsEqual(MidiPortFingerprint[] left, MidiPortFingerprint[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    private void EmitShortMessage(int portId, uint rawMessage)
    {
        try
        {
            ShortMessageReceived?.Invoke(portId, rawMessage);
        }
        catch (Exception ex)
        {
            _logger.Warning("WinMmMidiInput", () => $"midi-message-callback-failed | error={ex.GetType().Name}", nameof(EmitShortMessage), ex);
        }
    }

    private void EmitPortClosed(int portId)
    {
        try
        {
            PortClosed?.Invoke(portId);
        }
        catch (Exception ex)
        {
            _logger.Warning("WinMmMidiInput", () => $"midi-port-closed-callback-failed | error={ex.GetType().Name}", nameof(EmitPortClosed), ex);
        }
    }

    private void UpdateCounts(int openPortCount, int busyPortCount)
    {
        lock (_statusSync)
        {
            _openPortCount = openPortCount;
            _busyPortCount = busyPortCount;
        }
    }

    private void UpdateOpenPortCount(int openPortCount)
    {
        lock (_statusSync)
        {
            _openPortCount = openPortCount;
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

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam);

    // Matches Windows SDK mmeapi.h MIDIINCAPSW (Pack = 1 from mmsyscom.h pshpack1.h; 76 bytes on x86, x64, and ARM64).
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    internal unsafe struct MidiInCapsW
    {
        public ushort Mid;
        public ushort Pid;
        public uint DriverVersion;
        public fixed char ProductName[MaxProductNameChars];
        public uint Support;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public nint Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public nint MenuName;
        public nint ClassName;
        public nint SmallIcon;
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
        public Point Point;
    }

    [LibraryImport("winmm.dll", EntryPoint = "midiInGetNumDevs")]
    private static partial uint MidiInGetNumDevs();

    [LibraryImport("winmm.dll", EntryPoint = "midiInGetDevCapsW")]
    private static unsafe partial uint MidiInGetDevCapsW(nuint deviceId, MidiInCapsW* caps, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "midiInOpen")]
    private static partial uint MidiInOpen(out nint handle, uint deviceId, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll", EntryPoint = "midiInStart")]
    private static partial uint MidiInStart(nint handle);

    [LibraryImport("winmm.dll", EntryPoint = "midiInStop")]
    private static partial uint MidiInStop(nint handle);

    [LibraryImport("winmm.dll", EntryPoint = "midiInReset")]
    private static partial uint MidiInReset(nint handle);

    [LibraryImport("winmm.dll", EntryPoint = "midiInClose")]
    private static partial uint MidiInClose(nint handle);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    private static partial ushort RegisterClassEx(ref WindowClass windowClass);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterClass(string className, nint instance);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint param);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessage(out Msg message, nint window, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(out Msg message, nint window, uint filterMin, uint filterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref Msg message);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(ref Msg message);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessage(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nuint SetTimer(nint window, nuint eventId, uint elapseMs, nint timerProc);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint window, nuint eventId);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? moduleName);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
