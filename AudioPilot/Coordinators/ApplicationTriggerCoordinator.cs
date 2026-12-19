using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal readonly record struct WindowFocusMonitorStartResult(bool Success, bool TitleChangesAvailable = true, string? FailureReason = null);

    internal interface IWindowFocusMonitor : IDisposable
    {
        event EventHandler<WindowFocusEventArgs>? WindowFocused;
        WindowFocusMonitorStartResult Start();
        WindowFocusMonitorStartResult Start(bool monitorTitleChanges) => Start();
        void SetTitleMonitoringEnabled(bool enabled) { }
        void Stop();
    }

    internal sealed class WindowFocusEventArgs(int processId, string processName, string executablePath, string windowTitle, bool isTitleChange = false, nint windowHandle = default) : EventArgs
    {
        public int ProcessId { get; } = processId;
        public string ProcessName { get; } = processName;
        public string ExecutablePath { get; } = executablePath;
        public string WindowTitle { get; } = windowTitle;
        public bool IsTitleChange { get; } = isTitleChange;
        public nint WindowHandle { get; } = windowHandle;
    }

    internal sealed partial class WinEventHookWindowFocusMonitor : IWindowFocusMonitor
    {
        private readonly Logger _logger;
        private GCHandle _hookDelegateHandle;
        private IntPtr _hookHandle;
        private IntPtr _titleHookHandle;
        private Dispatcher? _hookDispatcher;
        private int _hookThreadId;
        private volatile bool _stopped = true;
        private bool _started;
        private bool _titleMonitoringRequested;
        private readonly Lock _lock = new();

        public event EventHandler<WindowFocusEventArgs>? WindowFocused;

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        [LibraryImport("user32.dll")]
        private static partial IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool UnhookWinEvent(IntPtr hWinEventHook);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
        private static unsafe partial int GetWindowText(IntPtr hWnd, char* lpString, int nMaxCount);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
        private static partial int GetWindowTextLength(IntPtr hWnd);

        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [LibraryImport("user32.dll")]
        private static partial nint GetForegroundWindow();

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        private readonly WinEventDelegate _delegate;

        public WinEventHookWindowFocusMonitor(Logger logger)
        {
            _logger = logger;
            _delegate = OnWinEvent;
        }

        public WindowFocusMonitorStartResult Start() => Start(monitorTitleChanges: true);

        public WindowFocusMonitorStartResult Start(bool monitorTitleChanges)
        {
            Action? titleAction = null;
            Dispatcher? hookDispatcher = null;
            int hookThreadId = 0;
            bool alreadyStarted = false;
            WindowFocusMonitorStartResult freshResult = default;
            lock (_lock)
            {
                if (_started)
                {
                    alreadyStarted = true;
                    titleAction = PrepareTitleMonitoringChangeLocked(monitorTitleChanges, out hookDispatcher, out hookThreadId);
                }
                else
                {
                    bool allocatedHere = false;
                    if (!_hookDelegateHandle.IsAllocated)
                    {
                        _hookDelegateHandle = GCHandle.Alloc(_delegate);
                        allocatedHere = true;
                    }

                    _stopped = false;
                    _hookHandle = SetWinEventHook(
                        EVENT_SYSTEM_FOREGROUND,
                        EVENT_SYSTEM_FOREGROUND,
                        IntPtr.Zero,
                        _delegate,
                        0, 0,
                        WINEVENT_OUTOFCONTEXT);

                    if (_hookHandle == IntPtr.Zero)
                    {
                        _stopped = true;
                        if (allocatedHere && _hookDelegateHandle.IsAllocated)
                        {
                            _hookDelegateHandle.Free();
                        }

                        _logger.Error("WinEventHookWindowFocusMonitor", "Failed to set WinEventHook");
                        return new(false, false, "foreground-hook-unavailable");
                    }

                    _titleMonitoringRequested = monitorTitleChanges;
                    if (monitorTitleChanges)
                    {
                        _titleHookHandle = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE,
                            IntPtr.Zero, _delegate, 0, 0, WINEVENT_OUTOFCONTEXT);
                        if (_titleHookHandle == IntPtr.Zero)
                            _logger.Warning("WinEventHookWindowFocusMonitor", "Window-title monitoring unavailable; focus changes remain monitored.");
                    }
                    _hookThreadId = Environment.CurrentManagedThreadId;
                    _hookDispatcher = Dispatcher.FromThread(Thread.CurrentThread);
                    _started = true;
                    _logger.Debug("WinEventHookWindowFocusMonitor", "Window focus monitoring started");
                    freshResult = new(true, !monitorTitleChanges || _titleHookHandle != IntPtr.Zero, monitorTitleChanges && _titleHookHandle == IntPtr.Zero ? "title-hook-unavailable" : null);
                }
            }

            if (!alreadyStarted)
            {
                return freshResult;
            }

            DispatchTitleMonitoringChange(titleAction, hookDispatcher, hookThreadId);
            lock (_lock)
            {
                bool titleAvailable = !monitorTitleChanges || _titleHookHandle != IntPtr.Zero
                    || (titleAction != null && Environment.CurrentManagedThreadId != hookThreadId && hookDispatcher != null && !hookDispatcher.HasShutdownStarted && !hookDispatcher.HasShutdownFinished);
                return new(true, titleAvailable);
            }
        }

        public void SetTitleMonitoringEnabled(bool enabled)
        {
            Action? titleAction;
            Dispatcher? hookDispatcher;
            int hookThreadId;
            lock (_lock)
            {
                if (!_started) return;
                titleAction = PrepareTitleMonitoringChangeLocked(enabled, out hookDispatcher, out hookThreadId);
            }

            DispatchTitleMonitoringChange(titleAction, hookDispatcher, hookThreadId);
        }

        private Action? PrepareTitleMonitoringChangeLocked(bool enabled, out Dispatcher? hookDispatcher, out int hookThreadId)
        {
            _titleMonitoringRequested = enabled;
            hookDispatcher = _hookDispatcher;
            hookThreadId = _hookThreadId;
            if (enabled)
            {
                if (_titleHookHandle != IntPtr.Zero) return null;
                return () =>
                {
                    lock (_lock)
                    {
                        if (!_started || !_titleMonitoringRequested || _titleHookHandle != IntPtr.Zero) return;
                        _titleHookHandle = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE,
                            IntPtr.Zero, _delegate, 0, 0, WINEVENT_OUTOFCONTEXT);
                        if (_titleHookHandle == IntPtr.Zero)
                            _logger.Warning("WinEventHookWindowFocusMonitor", "Window-title monitoring unavailable; focus changes remain monitored.");
                    }
                };
            }

            if (_titleHookHandle == IntPtr.Zero) return null;
            return () =>
            {
                IntPtr titleHook;
                lock (_lock)
                {
                    if (_titleMonitoringRequested || _titleHookHandle == IntPtr.Zero) return;
                    titleHook = _titleHookHandle;
                    _titleHookHandle = IntPtr.Zero;
                }

                if (!UnhookWinEvent(titleHook))
                {
                    _logger.Warning("WinEventHookWindowFocusMonitor", "win-event-title-unhook-incomplete");
                }
            };
        }

        private static void DispatchTitleMonitoringChange(Action? titleAction, Dispatcher? hookDispatcher, int hookThreadId)
        {
            if (titleAction == null) return;
            if (Environment.CurrentManagedThreadId == hookThreadId)
            {
                titleAction();
            }
            else if (hookDispatcher != null && !hookDispatcher.HasShutdownStarted && !hookDispatcher.HasShutdownFinished)
            {
                _ = hookDispatcher.BeginInvoke(DispatcherPriority.Send, titleAction);
            }
        }

        public void Stop()
        {
            IntPtr hookHandle;
            IntPtr titleHookHandle;
            Dispatcher? hookDispatcher;
            int hookThreadId;
            lock (_lock)
            {
                if (!_started)
                {
                    return;
                }

                _started = false;
                _stopped = true;
                hookHandle = _hookHandle;
                titleHookHandle = _titleHookHandle;
                _hookHandle = IntPtr.Zero;
                _titleHookHandle = IntPtr.Zero;
                hookDispatcher = _hookDispatcher;
                hookThreadId = _hookThreadId;
                _hookDispatcher = null;
                _hookThreadId = 0;
            }

            UnhookOnOwningThread(hookHandle, titleHookHandle, hookDispatcher, hookThreadId);
            _logger.Debug("WinEventHookWindowFocusMonitor", "Window focus monitoring stopped");
        }

        private void ReleaseDelegateHandleIfStopped()
        {
            lock (_lock)
            {
                if (!_started && _hookDelegateHandle.IsAllocated)
                {
                    _hookDelegateHandle.Free();
                }
            }
        }

        private void UnhookOnOwningThread(IntPtr hookHandle, IntPtr titleHookHandle, Dispatcher? hookDispatcher, int hookThreadId)
        {
            bool UnhookBoth()
            {
                bool foregroundOk = hookHandle == IntPtr.Zero || UnhookWinEvent(hookHandle);
                bool titleOk = titleHookHandle == IntPtr.Zero || UnhookWinEvent(titleHookHandle);
                if (!foregroundOk || !titleOk)
                {
                    _logger.Warning("WinEventHookWindowFocusMonitor",
                        () => $"win-event-unhook-incomplete | foregroundOk={foregroundOk} titleOk={titleOk} threadMatch={Environment.CurrentManagedThreadId == hookThreadId}");
                }

                return foregroundOk && titleOk;
            }

            if (hookHandle == IntPtr.Zero && titleHookHandle == IntPtr.Zero)
            {
                ReleaseDelegateHandleIfStopped();
                return;
            }

            if (Environment.CurrentManagedThreadId == hookThreadId)
            {
                if (UnhookBoth())
                {
                    ReleaseDelegateHandleIfStopped();
                }

                return;
            }

            if (hookDispatcher == null)
            {
                return;
            }

            if (hookDispatcher.HasShutdownFinished)
            {
                ReleaseDelegateHandleIfStopped();
                return;
            }

            if (hookDispatcher.HasShutdownStarted)
            {
                return;
            }

            try
            {
                _ = hookDispatcher.InvokeAsync(() =>
                {
                    if (UnhookBoth())
                    {
                        ReleaseDelegateHandleIfStopped();
                    }
                }, DispatcherPriority.Send);
            }
            catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                if (hookDispatcher.HasShutdownFinished)
                {
                    ReleaseDelegateHandleIfStopped();
                }
            }
        }

        internal unsafe void ReevaluateCurrent() => OnWinEvent(0, EVENT_SYSTEM_FOREGROUND, GetForegroundWindow(), 0, 0, 0, 0);

        private unsafe void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_stopped || hwnd == IntPtr.Zero || (eventType != EVENT_SYSTEM_FOREGROUND &&
                (eventType != EVENT_OBJECT_NAMECHANGE || idObject != 0 || idChild != 0 || hwnd != GetForegroundWindow())))
            {
                return;
            }

            try
            {
                if (GetWindowThreadProcessId(hwnd, out uint processId) == 0)
                {
                    return;
                }

                string windowTitle = ReadWindowTitle(hwnd);

                // Resolve process image identity off the UI thread inside ApplicationTriggerCoordinator.ProcessFocusEventAsync
                // to avoid stalling the WPF UI thread on Process.MainModule / Win32 access checks.
                WindowFocused?.Invoke(this, new WindowFocusEventArgs((int)processId, string.Empty, string.Empty, windowTitle,
                    isTitleChange: eventType == EVENT_OBJECT_NAMECHANGE, windowHandle: hwnd));
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Debug, "WinEventHookWindowFocusMonitor", () => $"focus-event-failed | reason={ex.GetType().Name}", nameof(OnWinEvent), ex);
            }
        }

        internal static unsafe string ReadWindowTitle(nint hwnd)
        {
            const int maximumCharacters = 32768;
            Span<char> shortTitle = stackalloc char[256];
            int length;
            fixed (char* buffer = shortTitle) length = GetWindowText(hwnd, buffer, shortTitle.Length);
            if (length < shortTitle.Length - 1) return length > 0 ? new string(shortTitle[..length]) : string.Empty;

            int capacity = (int)Math.Clamp(GetWindowTextLength(hwnd) + 1L, 512, maximumCharacters);
            while (true)
            {
                char[] rented = ArrayPool<char>.Shared.Rent(capacity);
                try
                {
                    fixed (char* buffer = rented) length = GetWindowText(hwnd, buffer, capacity);
                    if (length < capacity - 1 || capacity == maximumCharacters)
                        return length > 0 ? new string(rented, 0, length) : string.Empty;
                }
                finally { ArrayPool<char>.Shared.Return(rented); }
                capacity = Math.Min(capacity * 2, maximumCharacters);
            }
        }

        internal static (string processName, string executablePath) ResolveProcessInfoOffThread(int processId)
        {
            (string? imagePath, _) = ProcessEnumerationHelper.TryGetImageIdentity(processId);
            if (!string.IsNullOrEmpty(imagePath))
            {
                return (Path.GetFileNameWithoutExtension(imagePath), imagePath);
            }

            try
            {
                using var process = Process.GetProcessById(processId);
                return (process.ProcessName, string.Empty);
            }
            catch
            {
                return (string.Empty, string.Empty);
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }

    internal sealed class ApplicationTriggerCoordinator : IDisposable
    {
        private readonly IWindowFocusMonitor _focusMonitor;
        private readonly Logger _logger;
        private readonly Lock _lock = new();
        private static readonly TimeSpan TitleRegexTimeout = TimeSpan.FromMilliseconds(100);

        private readonly Dictionary<string, Regex> _compiledRegexCache = [with(StringComparer.Ordinal)];
        private WindowFocusEventArgs? _pendingFocusEvent;
        private CancellationTokenSource? _focusCancellation;
        private AudioRoutine? _activeDelayedFocusRoutine;
        private DispatcherTimer? _monitorRetryTimer;
        private int _monitorRetries;
        private bool _monitorRequested;
        private readonly List<(AudioRoutine Routine, int ProcessId)> _activeFocusMatches = [];
        private readonly Func<IReadOnlyList<AudioRoutine>> _routineSnapshotProvider;
        private readonly Func<AudioRoutine, int, Task>? _deactivateRoutine;
        private readonly Func<nint, bool>? _ignoreFocusWindow;
        private readonly Func<WindowFocusEventArgs, string?> _getAppUserModelId;
        private int _lastFocusedProcessId;
        private nint _lastFocusedWindowHandle;
        private string _lastFocusedWindowTitle = string.Empty;
        private bool _focusWorkerRunning;
        private int _monitorGeneration;
        private bool _started;
        private bool _disposed;

        public ApplicationTriggerCoordinator(
            IEnumerable<AudioRoutine> routines,
            Func<AudioRoutine, int, CancellationToken, Task> executeRoutine,
            Logger logger,
            IWindowFocusMonitor? focusMonitor = null,
            Func<AudioRoutine, int, Task>? deactivateRoutine = null,
            Func<IReadOnlyList<AudioRoutine>>? routineSnapshotProvider = null,
            Func<nint, bool>? ignoreFocusWindow = null,
            TimeSpan? monitorRetryDelay = null,
            Func<bool>? canActivate = null,
            Func<AudioRoutine, int, bool>? isActive = null,
            Func<WindowFocusEventArgs, string?>? getAppUserModelId = null)
        {
            _canActivate = canActivate ?? (() => true);
            _isActive = isActive;
            Routines = routines ?? throw new ArgumentNullException(nameof(routines));
            ExecuteRoutine = executeRoutine ?? throw new ArgumentNullException(nameof(executeRoutine));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _focusMonitor = focusMonitor ?? new WinEventHookWindowFocusMonitor(logger);
            _deactivateRoutine = deactivateRoutine;
            _ignoreFocusWindow = ignoreFocusWindow;
            _getAppUserModelId = getAppUserModelId ?? (static focus =>
                (focus.WindowHandle != 0 ? AudioDeviceHelper.GetWindowAppUserModelId(focus.WindowHandle) : null)
                ?? AudioDeviceHelper.GetProcessAppUserModelId(focus.ProcessId));
            _monitorRetryDelay = monitorRetryDelay ?? TimeSpan.FromSeconds(5);
            _routineSnapshotProvider = routineSnapshotProvider ?? (() => [.. Routines]);
            _focusMonitor.WindowFocused += OnWindowFocused;
        }

        public IEnumerable<AudioRoutine> Routines { get; }
        private readonly Func<bool> _canActivate;
        private readonly Func<AudioRoutine, int, bool>? _isActive;

        internal void ReevaluateCurrent()
        {
            InvalidatePendingActivations();
            lock (_lock)
            {
                if (_disposed || !_started) return;
                _lastFocusedProcessId = 0;
                _lastFocusedWindowHandle = 0;
                _lastFocusedWindowTitle = string.Empty;
            }
            if (_focusMonitor is WinEventHookWindowFocusMonitor monitor) monitor.ReevaluateCurrent();
        }

        internal void InvalidatePendingActivations()
        {
            lock (_lock)
            {
                _pendingFocusEvent = null;
                _monitorGeneration++;
            }
        }
        private readonly TimeSpan _monitorRetryDelay;
        public Func<AudioRoutine, int, CancellationToken, Task> ExecuteRoutine { get; }

        public void Start()
        {
            lock (_lock)
            {
                if (_disposed || _started)
                {
                    _logger.Debug("ApplicationTriggerCoordinator", $"Start() skipped: disposed={_disposed}, started={_started}");
                    return;
                }

                IReadOnlyList<AudioRoutine> configured = GetRoutineSnapshot();
                bool hasRoutines = configured.Count > 0;
                _logger.Debug("ApplicationTriggerCoordinator", $"Start() checking routines: hasProcessFocusRoutines={hasRoutines}, totalRoutines={Routines.Count()}");

                if (!hasRoutines)
                {
                    _logger.Debug("ApplicationTriggerCoordinator", "No ProcessFocus routines, not starting focus monitor");
                    return;
                }

                _needsTitleMonitoring = configured.Any(static routine => !string.IsNullOrWhiteSpace(routine.ApplicationTriggerTitlePattern));
                _monitorRequested = true;
                TryStartMonitor();
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                _monitorRequested = false;
                if (_monitorRetryTimer != null)
                {
                    _monitorRetryTimer.Stop();
                    _monitorRetryTimer.Tick -= RetryMonitor;
                    _monitorRetryTimer = null;
                }
                _monitorRetries = 0;
                _focusCancellation?.Cancel();
                _pendingFocusEvent = null;
                _activeFocusMatches.Clear();
                _compiledRegexCache.Clear();
                _lastFocusedProcessId = 0;
                _lastFocusedWindowHandle = 0;
                _lastFocusedWindowTitle = string.Empty;
                _monitorGeneration++;
                _started = false;
                _logger.Info("ApplicationTriggerCoordinator", "Stopped monitoring");
            }

            _focusMonitor.Stop();
        }

        public void RefreshRoutines()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _pendingFocusEvent = null;
                _compiledRegexCache.Clear();
                _lastFocusedProcessId = 0;
                _lastFocusedWindowHandle = 0;
                _lastFocusedWindowTitle = string.Empty;
                _monitorGeneration++;

                IReadOnlyList<AudioRoutine> configured = GetRoutineSnapshot();
                var fingerprints = configured.ToDictionary(static routine => routine.RuntimeTriggerKey,
                    AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint, StringComparer.OrdinalIgnoreCase);
                _activeFocusMatches.RemoveAll(active => !fingerprints.TryGetValue(active.Routine.RuntimeTriggerKey, out string? fingerprint) ||
                    fingerprint != AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(active.Routine));
                bool hasProcessFocusRoutines = configured.Count > 0;
                bool needsTitleMonitoring = configured.Any(static routine => !string.IsNullOrWhiteSpace(routine.ApplicationTriggerTitlePattern));
                _needsTitleMonitoring = needsTitleMonitoring;

                if (!hasProcessFocusRoutines)
                {
                    Stop();
                }
                else if (!_started && hasProcessFocusRoutines)
                {
                    _monitorRequested = true;
                    _monitorRetries = 0;
                    TryStartMonitor();
                }
                else
                {
                    _focusMonitor.SetTitleMonitoringEnabled(needsTitleMonitoring);
                }
            }
        }

        private bool _needsTitleMonitoring;

        private void TryStartMonitor()
        {
            _monitorRetryTimer?.Stop();
            WindowFocusMonitorStartResult result;
            try { result = _focusMonitor.Start(_needsTitleMonitoring); }
            catch (Exception ex)
            {
                result = new(false, false, ex.GetType().Name);
                _logger.Warning("ApplicationTriggerCoordinator", "focus-monitor-start-failed", nameof(TryStartMonitor), ex);
            }
            _started = result.Success;
            if (result.Success)
            {
                _monitorGeneration++;
                _monitorRetries = 0;
                _logger.Info("ApplicationTriggerCoordinator", () => $"focus-monitor-started | titleChangesAvailable={result.TitleChangesAvailable}");
                return;
            }
            _logger.Warning("ApplicationTriggerCoordinator", () => $"focus-monitor-unavailable | reason={result.FailureReason ?? "unknown"}");
            if (!_monitorRequested || _monitorRetries++ >= 3) return;
            Dispatcher? retryDispatcher = System.Windows.Application.Current?.Dispatcher;
            if (retryDispatcher == null || retryDispatcher.HasShutdownStarted || retryDispatcher.HasShutdownFinished)
            {
                retryDispatcher = Dispatcher.FromThread(Thread.CurrentThread);
            }
            if (retryDispatcher == null || retryDispatcher.HasShutdownStarted || retryDispatcher.HasShutdownFinished)
            {
                return;
            }
            _monitorRetryTimer ??= new DispatcherTimer(DispatcherPriority.Background, retryDispatcher) { Interval = _monitorRetryDelay };
            _monitorRetryTimer.Tick -= RetryMonitor;
            _monitorRetryTimer.Tick += RetryMonitor;
            _monitorRetryTimer.Start();
        }

        private void RetryMonitor(object? sender, EventArgs e)
        {
            lock (_lock)
            {
                _monitorRetryTimer?.Stop();
                if (_disposed || !_monitorRequested || _started) return;
                TryStartMonitor();
            }
        }

        private void OnWindowFocused(object? sender, WindowFocusEventArgs e)
        {
            if (e.ProcessId <= 0 || (e.WindowHandle != 0 && _ignoreFocusWindow?.Invoke(e.WindowHandle) == true))
            {
                return;
            }

            _logger.Debug(
                "ApplicationTriggerCoordinator",
                () => $"window-focused | titleChange={e.IsTitleChange} processId={LogPrivacy.Id(e.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture))} processName={LogPrivacy.Process(e.ProcessName)} title={LogPrivacy.Label(e.WindowTitle)}");

            int workerGeneration;
            bool startWorker = false;
            AudioRoutine? delayedRoutineToCheck = null;
            CancellationTokenSource? delayedCancellationToCheck = null;
            lock (_lock)
            {
                if (_disposed || !_started)
                {
                    return;
                }

                if (_lastFocusedProcessId == e.ProcessId && _lastFocusedWindowHandle == e.WindowHandle &&
                    string.Equals(_lastFocusedWindowTitle, e.WindowTitle, StringComparison.Ordinal))
                {
                    _logger.Debug(
                        "ApplicationTriggerCoordinator",
                        () => $"window-focus-skipped | reason=duplicate-focus processId={LogPrivacy.Id(e.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
                    return;
                }

                _lastFocusedProcessId = e.ProcessId;
                _lastFocusedWindowHandle = e.WindowHandle;
                _lastFocusedWindowTitle = e.WindowTitle;
                _pendingFocusEvent = e;
                if (!e.IsTitleChange)
                {
                    _focusCancellation?.Cancel();
                }
                else if (_activeDelayedFocusRoutine is { } delayedRoutine && _focusCancellation is { } activeCancellation)
                {
                    delayedRoutineToCheck = delayedRoutine;
                    delayedCancellationToCheck = activeCancellation;
                }

                if (!_focusWorkerRunning)
                {
                    _focusWorkerRunning = true;
                    startWorker = true;
                }

                workerGeneration = _monitorGeneration;
            }

            if (delayedRoutineToCheck != null && (!MatchesTitlePattern(delayedRoutineToCheck, e.WindowTitle) || HasOtherMatchingTitleRoutine(e, delayedRoutineToCheck)))
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_focusCancellation, delayedCancellationToCheck))
                    {
                        _focusCancellation?.Cancel();
                    }
                }
            }

            if (startWorker)
            {
                _ = Task.Run(() => ProcessFocusEventsAsync(workerGeneration));
            }
        }

        private async Task ProcessFocusEventsAsync(int workerGeneration)
        {
            try
            {
                while (true)
                {
                    WindowFocusEventArgs focusEvent;
                    lock (_lock)
                    {
                        if (_disposed || !_started || workerGeneration != _monitorGeneration || _pendingFocusEvent == null)
                        {
                            return;
                        }

                        focusEvent = _pendingFocusEvent;
                        _pendingFocusEvent = null;
                    }

                    using var cancellation = new CancellationTokenSource();
                    lock (_lock)
                    {
                        _focusCancellation = cancellation;
                        if (_pendingFocusEvent != null || !IsCurrentWorker(workerGeneration)) cancellation.Cancel();
                    }
                    try { await ProcessFocusEventAsync(focusEvent, workerGeneration, cancellation.Token); }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                    finally { lock (_lock) if (ReferenceEquals(_focusCancellation, cancellation)) _focusCancellation = null; }
                }
            }
            catch (Exception ex)
            {
                _logger.Error("ApplicationTriggerCoordinator", "window-focus-routine-worker-failed", nameof(ProcessFocusEventsAsync), ex);
            }
            finally
            {
                lock (_lock)
                {
                    _focusWorkerRunning = false;
                    if (!_disposed && _started && _pendingFocusEvent != null)
                    {
                        _focusWorkerRunning = true;
                        int nextGeneration = _monitorGeneration;
                        _ = Task.Run(() => ProcessFocusEventsAsync(nextGeneration));
                    }
                }
            }
        }

        private async Task ProcessFocusEventAsync(WindowFocusEventArgs focusEvent, int workerGeneration, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(focusEvent.ProcessName) && string.IsNullOrEmpty(focusEvent.ExecutablePath) && focusEvent.ProcessId > 0)
            {
                int resolvedProcessId = focusEvent.ProcessId;
                if (focusEvent.WindowHandle != 0
                    && Services.Audio.ForegroundAudioControlService.TryUnwrapHostedCoreWindow(
                        focusEvent.WindowHandle,
                        (uint)focusEvent.ProcessId,
                        out uint hostedPid,
                        out _)
                    && hostedPid <= int.MaxValue)
                {
                    resolvedProcessId = (int)hostedPid;
                }

                (string processName, string executablePath) = WinEventHookWindowFocusMonitor.ResolveProcessInfoOffThread(resolvedProcessId);
                focusEvent = new WindowFocusEventArgs(
                    resolvedProcessId,
                    processName,
                    executablePath,
                    focusEvent.WindowTitle,
                    focusEvent.IsTitleChange,
                    focusEvent.WindowHandle);
            }

            IReadOnlyList<AudioRoutine> processFocusRoutines = GetRoutineSnapshot(focusEvent);

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("ApplicationTriggerCoordinator", $"Found {processFocusRoutines.Count} routines for focused application");
            }

            List<AudioRoutine> matchingRoutines =
            [
                .. processFocusRoutines
                    .Where(routine => MatchesTitlePattern(routine, focusEvent.WindowTitle))
                    .OrderBy(static routine => routine.TriggerDelaySeconds > 0 ? 1 : 0),
            ];
            var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<(AudioRoutine Routine, int ProcessId)> previousMatches;
            lock (_lock)
            {
                if (_disposed || !_started || workerGeneration != _monitorGeneration)
                {
                    return;
                }

                previousMatches = [.. _activeFocusMatches];
            }

            foreach (AudioRoutine next in matchingRoutines)
            {
                if (previousMatches.Any(previous => previous.ProcessId == focusEvent.ProcessId &&
                    string.Equals(previous.Routine.RuntimeTriggerKey, next.RuntimeTriggerKey, StringComparison.OrdinalIgnoreCase))) continue;
                if (!previousMatches.Any(previous => string.Equals(previous.Routine.Id, next.Id, StringComparison.OrdinalIgnoreCase))) continue;
                if (!IsCurrentWorker(workerGeneration)) return;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!_canActivate()) continue;
                    if (next.TriggerDelaySeconds > 0)
                    {
                        lock (_lock) _activeDelayedFocusRoutine = next;
                    }
                    try
                    {
                        await ExecuteRoutine(next, focusEvent.ProcessId, cancellationToken);
                    }
                    finally
                    {
                        if (next.TriggerDelaySeconds > 0)
                        {
                            lock (_lock)
                            {
                                if (ReferenceEquals(_activeDelayedFocusRoutine, next)) _activeDelayedFocusRoutine = null;
                            }
                        }
                    }
                    TrackFocusActivation(next, focusEvent.ProcessId, workerGeneration);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrentWorker(workerGeneration)) return;
                    retained.Add(next.RuntimeTriggerKey);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.Error("ApplicationTriggerCoordinator", "window-focus-trigger-handoff-failed", nameof(ProcessFocusEventsAsync), ex);
                }
            }

            for (int index = previousMatches.Count - 1; index >= 0; index--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentWorker(workerGeneration))
                {
                    return;
                }

                (AudioRoutine routine, int processId) = previousMatches[index];
                if (processId == focusEvent.ProcessId && matchingRoutines.Any(candidate =>
                    string.Equals(candidate.RuntimeTriggerKey, routine.RuntimeTriggerKey, StringComparison.OrdinalIgnoreCase) &&
                    AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(candidate) ==
                    AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine)))
                {
                    retained.Add(routine.RuntimeTriggerKey);
                    continue;
                }
                lock (_lock) _activeFocusMatches.Remove((routine, processId));
                if (_deactivateRoutine == null)
                {
                    continue;
                }

                try
                {
                    await _deactivateRoutine(routine, processId);
                }
                catch (Exception ex)
                {
                    _logger.Error(
                        "ApplicationTriggerCoordinator",
                        () => $"window-focus-routine-deactivation-failed | routineId={LogPrivacy.Id(routine.Id)} processId={LogPrivacy.Id(processId.ToString(System.Globalization.CultureInfo.InvariantCulture))}",
                        nameof(ProcessFocusEventsAsync),
                        ex);
                }
            }

            foreach (AudioRoutine routine in matchingRoutines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentWorker(workerGeneration))
                {
                    return;
                }

                if (retained.Contains(routine.RuntimeTriggerKey)) continue;

                try
                {
                    if (!_canActivate()) continue;
                    if (routine.TriggerDelaySeconds > 0)
                    {
                        lock (_lock) _activeDelayedFocusRoutine = routine;
                    }
                    try
                    {
                        await ExecuteRoutine(routine, focusEvent.ProcessId, cancellationToken);
                    }
                    finally
                    {
                        if (routine.TriggerDelaySeconds > 0)
                        {
                            lock (_lock)
                            {
                                if (ReferenceEquals(_activeDelayedFocusRoutine, routine)) _activeDelayedFocusRoutine = null;
                            }
                        }
                    }
                    TrackFocusActivation(routine, focusEvent.ProcessId, workerGeneration);
                    _logger.Info(
                        "ApplicationTriggerCoordinator",
                        () => $"window-focus-routine-executed | routineId={LogPrivacy.Id(routine.Id)} processId={LogPrivacy.Id(focusEvent.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture))} processName={LogPrivacy.Process(focusEvent.ProcessName)}");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.Error(
                        "ApplicationTriggerCoordinator",
                        () => $"window-focus-routine-failed | routineId={LogPrivacy.Id(routine.Id)} processId={LogPrivacy.Id(focusEvent.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture))}",
                        nameof(ProcessFocusEventsAsync),
                        ex);
                }
            }
        }

        private void TrackFocusActivation(AudioRoutine routine, int processId, int generation)
        {
            if (_isActive?.Invoke(routine, processId) == false) return;
            lock (_lock)
            {
                if (_disposed || !_started) return;
                if (generation != _monitorGeneration && !GetRoutineSnapshot().Any(current =>
                    string.Equals(current.RuntimeTriggerKey, routine.RuntimeTriggerKey, StringComparison.OrdinalIgnoreCase) &&
                    AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(current) ==
                    AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine))) return;
                if (!_activeFocusMatches.Any(active => active.ProcessId == processId &&
                    string.Equals(active.Routine.RuntimeTriggerKey, routine.RuntimeTriggerKey, StringComparison.OrdinalIgnoreCase)))
                    _activeFocusMatches.Add((routine, processId));
            }
        }

        private bool IsCurrentWorker(int generation)
        {
            lock (_lock)
            {
                return !_disposed && _started && generation == _monitorGeneration;
            }
        }

        private IReadOnlyList<AudioRoutine> GetRoutineSnapshot(WindowFocusEventArgs? focusEvent = null)
        {
            try
            {
                Dictionary<string, bool>? processMatches = focusEvent == null ? null : new(StringComparer.Ordinal);
                bool appIdentityRead = false;
                string? appUserModelId = null;
                bool IncludeTrigger(RoutineTrigger trigger)
                {
                    if (trigger.Kind != RoutineTriggerKind.Application || trigger.ApplicationMode != ApplicationTriggerMode.ProcessFocus) return false;
                    if (focusEvent == null) return true;
                    string target = trigger.AppPath ?? string.Empty;
                    if (!processMatches!.TryGetValue(target, out bool matches))
                    {
                        if (!appIdentityRead && RoutineTriggerPathHelper.LooksLikePackagedAppId(target))
                        {
                            appUserModelId = _getAppUserModelId(focusEvent);
                            appIdentityRead = true;
                        }
                        processMatches[target] = matches = MatchesProcess(target, focusEvent, appUserModelId);
                    }
                    return matches;
                }
                return [.. _routineSnapshotProvider().Where(static routine => routine.Enabled)
                    .SelectMany(routine => routine.ExpandAutomaticTriggers(IncludeTrigger))];
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "ApplicationTriggerCoordinator",
                    () => $"window-focus-routine-snapshot-failed | reason={ex.GetType().Name}",
                    nameof(GetRoutineSnapshot),
                    ex);
                return [];
            }
        }

        private static bool MatchesProcess(string targetPath, WindowFocusEventArgs e, string? appUserModelId)
        {
            targetPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(targetPath);
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return false;
            }

            if (RoutineTriggerPathHelper.LooksLikeExecutablePath(targetPath))
            {
                if (RoutineTriggerPathHelper.IsExecutableProcessMatch(e.ExecutablePath, targetPath, e.ProcessName))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(e.ExecutablePath))
                {
                    return false;
                }

                string targetName = Path.GetFileNameWithoutExtension(targetPath);
                return string.Equals(targetName, e.ProcessName, StringComparison.OrdinalIgnoreCase);
            }

            if (RoutineTriggerPathHelper.LooksLikePackagedAppId(targetPath))
            {
                return RoutineTriggerPathHelper.IsPackagedAppMatch(targetPath, appUserModelId, e.ExecutablePath);
            }

            string fallbackTargetName = Path.GetFileNameWithoutExtension(targetPath);
            return string.Equals(fallbackTargetName, e.ProcessName, StringComparison.OrdinalIgnoreCase);
        }

        private bool HasOtherMatchingTitleRoutine(WindowFocusEventArgs focusEvent, AudioRoutine currentDelayed)
        {
            foreach (AudioRoutine candidate in GetRoutineSnapshot())
            {
                if (!candidate.Enabled || candidate.TriggerKind != RoutineTriggerKind.Application ||
                    candidate.ApplicationTriggerMode != ApplicationTriggerMode.ProcessFocus ||
                    string.IsNullOrWhiteSpace(candidate.ApplicationTriggerTitlePattern) ||
                    string.Equals(candidate.RuntimeTriggerKey, currentDelayed.RuntimeTriggerKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (MatchesTitlePattern(candidate, focusEvent.WindowTitle))
                {
                    return true;
                }
            }

            return false;
        }

        private bool MatchesTitlePattern(AudioRoutine routine, string windowTitle)
        {
            string pattern = routine.ApplicationTriggerTitlePattern;

            if (string.IsNullOrWhiteSpace(pattern))
            {
                return true;
            }

            return routine.ApplicationTriggerTitleMatchMode switch
            {
                ApplicationTriggerTitleMatchMode.Exact =>
                    string.Equals(windowTitle, pattern, StringComparison.OrdinalIgnoreCase),
                ApplicationTriggerTitleMatchMode.Contains =>
                    windowTitle.Contains(pattern, StringComparison.OrdinalIgnoreCase),
                ApplicationTriggerTitleMatchMode.Wildcard =>
                    WildcardMatch(windowTitle, pattern),
                ApplicationTriggerTitleMatchMode.Regex =>
                    RegexMatchWithCache(windowTitle, pattern),
                _ => true
            };
        }

        private bool WildcardMatch(string input, string pattern)
        {
            string cacheKey = "w:" + pattern;
            try
            {
                Regex regex;
                lock (_lock)
                {
                    if (!_compiledRegexCache.TryGetValue(cacheKey, out regex!))
                    {
                        string regexPattern = "^" + Regex.Escape(pattern)
                            .Replace("\\*", ".*")
                            .Replace("\\?", ".") + "$";
                        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
                        try
                        {
                            regex = new Regex(regexPattern, options | RegexOptions.NonBacktracking, TitleRegexTimeout);
                        }
                        catch (NotSupportedException)
                        {
                            // Very long pasted titles can exceed the non-backtracking engine's
                            // state limit. Keep wildcard escaping and the same match timeout.
                            regex = new Regex(regexPattern, options, TitleRegexTimeout);
                        }
                        _compiledRegexCache[cacheKey] = regex;
                    }
                }

                return regex.IsMatch(input);
            }
            catch (RegexMatchTimeoutException)
            {
                LogTitlePatternTimeout("wildcard", pattern);
                return false;
            }
        }

        private bool RegexMatchWithCache(string input, string pattern)
        {
            string cacheKey = "r:" + pattern;
            try
            {
                Regex regex;
                lock (_lock)
                {
                    if (!_compiledRegexCache.TryGetValue(cacheKey, out regex!))
                    {
                        regex = new Regex(
                            pattern,
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
                            TitleRegexTimeout);
                        _compiledRegexCache[cacheKey] = regex;
                    }
                }

                return regex.IsMatch(input);
            }
            catch (RegexMatchTimeoutException)
            {
                LogTitlePatternTimeout("regex", pattern);
                return false;
            }
            catch (ArgumentException ex)
            {
                _logger.Debug(
                    "ApplicationTriggerCoordinator",
                    () => $"window-title-pattern-invalid | mode=regex pattern={LogPrivacy.Label(pattern)} reason={ex.GetType().Name}");
                return false;
            }
        }

        private void LogTitlePatternTimeout(string mode, string pattern)
        {
            _logger.Warning(
                "ApplicationTriggerCoordinator",
                () => $"window-title-pattern-timeout | mode={mode} timeoutMs={TitleRegexTimeout.TotalMilliseconds:F0} pattern={LogPrivacy.Label(pattern)}");
        }

        internal bool MatchesTitlePatternForTests(AudioRoutine routine, string windowTitle)
        {
            return MatchesTitlePattern(routine, windowTitle);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                Stop();
                _focusMonitor.Dispose();
                _disposed = true;
            }
        }
    }
}
