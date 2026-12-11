using System.ComponentModel;
using System.Runtime.InteropServices;
using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Retains a consumed input's physical press until release, independently of binding snapshots.</summary>
internal sealed class HotkeyHeldInputState(HotkeyModifierMask requiredModifiers)
{
    private readonly Lock _sync = new();
    private bool _down;
    private bool _physicallyReleased;
    private long _generation;
    private uint _pressedAt;
    public Action<Func<bool>>? OnPressed { get; set; }
    public Action? OnReleased { get; set; }
    public bool Press(uint inputTime = 0)
    {
        lock (_sync)
        {
            if (_down) return false;
            _pressedAt = inputTime;
            _generation++;
            _down = true;
            _physicallyReleased = false;
            return true;
        }
    }
    public void Release()
    {
        bool wasDown;
        lock (_sync)
        {
            wasDown = _down;
            _down = false;
        }
        if (wasDown) OnReleased?.Invoke();
    }
    internal bool ReleasePhysical(uint inputTime)
    {
        bool wasDown;
        lock (_sync)
        {
            if (unchecked((int)(inputTime - _pressedAt)) < 0) return false;
            wasDown = _down;
            _down = false;
            _physicallyReleased = true;
        }
        if (wasDown) OnReleased?.Invoke();
        return true;
    }
    public bool WasPhysicallyReleased { get { lock (_sync) return _physicallyReleased; } }
    public Action CapturePressCallback()
    {
        long generation;
        lock (_sync) generation = _generation;
        return () => OnPressed?.Invoke(() => IsHeld(generation));
    }
    public bool IsHeld(long? generation = null)
    {
        lock (_sync)
        {
            if (!_down || (generation.HasValue && generation != _generation)) return false;
            return requiredModifiers == HotkeyModifierMask.None ||
                (HotkeyModifierHelper.GetActiveModifierMask() & requiredModifiers) == requiredModifiers;
        }
    }

}

/// <summary>Releases held inputs when Windows switches desktops (for example UAC or lock screen).</summary>
internal sealed partial class HotkeyDesktopSwitchMonitor : IDisposable
{
    private const uint EventSystemDesktopSwitch = 0x0020;
    private const long InputDesktopCacheTtlMs = 250;
    private static long s_cachedInputDesktopTick64;
    private static int s_cachedInputDesktop;
    private readonly WinEventProc _callback;
    private readonly TimerProc _timerCallback;
    private readonly Func<bool> _recover;
    private nint _handle;
    private nuint _timer;
    private bool _disposed;

    public HotkeyDesktopSwitchMonitor(Action release, Func<bool> recover)
    {
        _recover = recover;
        _timerCallback = (_, _, _, _) => TryRecover();
        _callback = (_, _, _, _, _, _, _) =>
        {
            if (_disposed) return;
            InvalidateInputDesktopCache();
            try
            {
                StopTimer();
                release();
                TryRecover();
            }
            catch (Exception ex) { Logger.Instance.Warning("HotkeyService", "held-input-desktop-release-failed", nameof(HotkeyDesktopSwitchMonitor), ex); }
        };
        _handle = SetWinEventHook(EventSystemDesktopSwitch, EventSystemDesktopSwitch, 0, _callback, 0, 0, 0);
        if (_handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not monitor desktop changes for held shortcuts.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopTimer();
        nint handle = Interlocked.Exchange(ref _handle, 0);
        if (handle != 0) _ = UnhookWinEvent(handle);
        // The native hook may still call this delegate until UnhookWinEvent returns.
        GC.KeepAlive(_callback);
        GC.KeepAlive(_timerCallback);
    }

    private void TryRecover()
    {
        if (_disposed) return;
        try
        {
            if (!QueryInputDesktopAndRefreshCache() || _recover())
            {
                StopTimer();
                return;
            }
            if (_timer == 0)
            {
                _timer = SetTimer(0, 0, 25, _timerCallback);
                if (_timer == 0) Logger.Instance.Warning("HotkeyService", "held-input-recovery-timer-unavailable");
            }
        }
        catch (Exception ex)
        {
            StopTimer();
            Logger.Instance.Warning("HotkeyService", "held-input-desktop-recovery-failed", nameof(TryRecover), ex);
        }
    }

    private void StopTimer()
    {
        nuint timer = _timer;
        _timer = 0;
        if (timer != 0) _ = KillTimer(0, timer);
    }

    internal static void InvalidateInputDesktopCache() =>
        Volatile.Write(ref s_cachedInputDesktopTick64, 0);

    internal static bool IsInputDesktop()
    {
        long now = Environment.TickCount64;
        long cachedAt = Volatile.Read(ref s_cachedInputDesktopTick64);
        if (cachedAt != 0 && (now - cachedAt) < InputDesktopCacheTtlMs)
        {
            return Volatile.Read(ref s_cachedInputDesktop) != 0;
        }

        return QueryInputDesktopAndRefreshCache();
    }

    private static unsafe bool QueryInputDesktopAndRefreshCache()
    {
        nint input = OpenInputDesktop(0, false, 1);
        if (input == 0)
        {
            CacheInputDesktopResult(false);
            return false;
        }
        try
        {
            char* inputName = stackalloc char[256];
            char* threadName = stackalloc char[256];
            bool matches = GetUserObjectInformation(input, 2, inputName, 512, out uint inputBytes)
                && GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, threadName, 512, out uint threadBytes)
                && inputBytes == threadBytes
                && new ReadOnlySpan<char>(inputName, (int)inputBytes / 2)
                    .Equals(new ReadOnlySpan<char>(threadName, (int)threadBytes / 2), StringComparison.OrdinalIgnoreCase);
            CacheInputDesktopResult(matches);
            return matches;
        }
        finally { _ = CloseDesktop(input); }
    }

    private static void CacheInputDesktopResult(bool active)
    {
        long now = Environment.TickCount64;
        Volatile.Write(ref s_cachedInputDesktop, active ? 1 : 0);
        Volatile.Write(ref s_cachedInputDesktopTick64, now == 0 ? 1 : now);
    }

    private delegate void WinEventProc(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time);
    private delegate void TimerProc(nint window, uint message, nuint timer, uint time);

    [LibraryImport("user32.dll")]
    private static partial nuint SetTimer(nint window, nuint timer, uint interval, TimerProc callback);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool KillTimer(nint window, nuint timer);

    [LibraryImport("user32.dll")]
    private static partial nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseDesktop(nint desktop);

    [LibraryImport("user32.dll")]
    private static partial nint GetThreadDesktop(uint threadId);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll", EntryPoint = "GetUserObjectInformationW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserObjectInformation(nint handle, int index, char* value, uint length, out uint needed);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWinEventHook(uint minimum, uint maximum, nint module, WinEventProc callback, uint processId, uint threadId, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint handle);
}
