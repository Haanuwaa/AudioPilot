using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio;

internal readonly record struct ForegroundProcessTarget(
    int ProcessId,
    long StartedUtcTicks,
    string Name,
    long CapturedUtcTicks = 0,
    bool IncludeDescendants = true,
    nint WindowHandle = 0,
    bool ProtectedProcess = false);
internal readonly record struct ForegroundAudioResult(string Code, string Name, int Changed = 0, int Failed = 0, float Volume = 0,
    bool Muted = false, ForegroundProcessTarget? AppliedTarget = null, bool MixedMute = false,
    int AvailableMembers = 0, int TotalMembers = 0);

/// <summary>Controls fresh playback sessions belonging to the captured foreground process and its descendants.</summary>
internal sealed partial class ForegroundAudioControlService(
    Logger logger,
    Action<string?, string?, float, uint>? onSessionVolumeApplied = null,
    AudioChangeJournal? shortcutHistory = null)
{
    private const string ApplicationFrameWindowClass = "ApplicationFrameWindow";
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";
    [ThreadStatic] private static (bool Captured, ForegroundProcessTarget? Target) s_dispatchTarget;

    internal static ForegroundProcessTarget? DispatchTarget => s_dispatchTarget.Captured ? s_dispatchTarget.Target : CaptureTarget();

    internal static Action CaptureDispatch(Action? callback)
    {
        // Keep the OS input hook thread free of GetClassNameW / EnumChildWindows / shell queries;
        // capture only the foreground HWND and timestamp here, then resolve off-hook on dispatch.
        nint window = GetForegroundWindow();
        long capturedUtcTicks = DateTime.UtcNow.Ticks;
        return () =>
        {
            var previous = s_dispatchTarget;
            s_dispatchTarget = (true, CaptureTargetFromWindow(window, capturedUtcTicks));
            try { callback?.Invoke(); }
            finally { s_dispatchTarget = previous; }
        };
    }

    private delegate bool EnumWindowsCallback(nint hWnd, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial nint GetDesktopWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(nint parentHandle, EnumWindowsCallback callback, nint lParam);

    internal static ForegroundProcessTarget? CaptureTarget() =>
        CaptureTargetFromWindow(GetForegroundWindow(), DateTime.UtcNow.Ticks);

    // A manual run or preview can have AudioPilot in front. Treat this as a
    // known identity for condition checks only, never as an audio control target.
    internal static int? CaptureConditionProcessId(out nint window)
    {
        window = GetForegroundWindow();
        return ReadConditionProcessId(window);
    }

    internal static string? ReadConditionTitle(nint window, int pid)
    {
        // Check the original top-level HWND even when multiple windows share one PID.
        // Never send a synchronous text query to our own dispatcher from a worker.
        if (pid == Environment.ProcessId || !Current()) return null;
        string? title = AudioDeviceHelper.TryGetWindowTitleRaw(window, requireComplete: true);
        return Current() ? title : null;

        bool Current() => window != 0 && GetForegroundWindow() == window && ReadConditionProcessId(window) == pid;
    }

    internal static int? ReadConditionProcessId(nint window)
    {
        if (window == 0) return null;
        if (GetWindowThreadProcessId(window, out uint pid) != 0 && pid == Environment.ProcessId)
            return Environment.ProcessId;
        return CaptureTargetFromWindow(window, DateTime.UtcNow.Ticks)?.ProcessId;
    }

    internal static ForegroundProcessTarget? CaptureTargetFromWindow(nint window, long capturedUtcTicks)
    {
        if (window == 0) return null;
        nint shell = GetShellWindow();
        if (window == shell || window == GetDesktopWindow()) return null;
        string? windowClass = AudioDeviceHelper.TryGetWindowClassName(window);
        if (IsShellSurface(windowClass)) return null;
        _ = GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;

        nint targetWindow = window;
        if (TryUnwrapHostedCoreWindow(window, windowClass, pid, out uint hostedPid, out nint hostedWindow))
        {
            pid = hostedPid;
            targetWindow = hostedWindow;
            if (pid == 0 || pid == Environment.ProcessId) return null;
        }

        _ = GetWindowThreadProcessId(shell, out uint shellPid);
        return pid > int.MaxValue
            ? null
            : new((int)pid, 0, string.Empty, capturedUtcTicks, IncludeDescendants: pid != shellPid, WindowHandle: targetWindow);
    }

    internal static bool TryUnwrapHostedCoreWindow(nint window, uint windowPid, out uint hostedPid, out nint hostedWindow) =>
        TryUnwrapHostedCoreWindow(
            window,
            window != 0 && windowPid != 0 ? AudioDeviceHelper.TryGetWindowClassName(window) : null,
            windowPid,
            out hostedPid,
            out hostedWindow);

    private static bool TryUnwrapHostedCoreWindow(nint window, string? windowClass, uint windowPid, out uint hostedPid, out nint hostedWindow)
    {
        if (window != 0
            && windowPid != 0
            && string.Equals(windowClass, ApplicationFrameWindowClass, StringComparison.Ordinal)
            && TryFindHostedCoreWindow(window, windowPid, out hostedPid, out hostedWindow))
        {
            return true;
        }

        hostedPid = 0;
        hostedWindow = 0;
        return false;
    }

    private static bool TryFindHostedCoreWindow(nint frameWindow, uint framePid, out uint hostedPid, out nint hostedWindow)
    {
        uint foundPid = 0;
        nint foundWindow = 0;
        uint fallbackPid = 0;
        nint fallbackWindow = 0;

        _ = EnumChildWindows(frameWindow, (child, lParam) =>
        {
            _ = lParam;
            _ = GetWindowThreadProcessId(child, out uint childPid);
            if (childPid == 0 || childPid == framePid) return true;
            if (string.Equals(AudioDeviceHelper.TryGetWindowClassName(child), CoreWindowClass, StringComparison.Ordinal))
            {
                foundPid = childPid;
                foundWindow = child;
                return false;
            }
            if (fallbackPid == 0)
            {
                fallbackPid = childPid;
                fallbackWindow = child;
            }
            return true;
        }, 0);

        if (foundPid != 0)
        {
            hostedPid = foundPid;
            hostedWindow = foundWindow;
            return true;
        }
        if (fallbackPid != 0)
        {
            hostedPid = fallbackPid;
            hostedWindow = fallbackWindow;
            return true;
        }

        hostedPid = 0;
        hostedWindow = 0;
        return false;
    }

    public async Task<ForegroundAudioResult> ApplyAsync(ForegroundProcessTarget? target, decimal? volumeDeltaPercent,
        Func<bool>? canApply = null, bool? forceMute = null, CancellationToken cancellationToken = default)
    {
        if (target is not { } captured) return new("no-foreground-app", string.Empty);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => canApply?.Invoke() == false ? new("cancelled", captured.Name) :
                    ApplyCore(captured, volumeDeltaPercent, cancellationToken, canApply: canApply, forceMute: forceMute), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new("cancelled", captured.Name); }
        catch (Exception ex)
        {
            logger.Warning("ForegroundAudio", "foreground-audio-failed", nameof(ApplyAsync), ex);
            return new("failed", captured.Name, Failed: 1);
        }
    }

    internal static bool TryResolveTarget(ref ForegroundProcessTarget target, out string? failureCode, bool resolveName = true)
    {
        failureCode = null;
        if (target.ProtectedProcess)
        {
            if (target.ProcessId <= 0 || !IsWindowOwnedByPid(target.WindowHandle, target.ProcessId))
            {
                failureCode = "app-exited";
                return false;
            }
            return true;
        }

        if (target.StartedUtcTicks == 0)
        {
            if (target.ProcessId <= 0)
            {
                failureCode = "app-exited";
                return false;
            }

            if (!ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks((uint)target.ProcessId, out long started, out bool accessDenied))
            {
                if (accessDenied && target.WindowHandle != 0 && IsWindowOwnedByPid(target.WindowHandle, target.ProcessId))
                {
                    // Protected / anti-cheat processes can reject OpenProcess while still exposing WASAPI sessions by PID.
                    string protectedName = target.Name;
                    if (resolveName && string.IsNullOrWhiteSpace(protectedName))
                    {
                        protectedName = TryResolveFallbackProcessName(target.ProcessId, target.WindowHandle);
                    }

                    target = target with { Name = protectedName, IncludeDescendants = false, ProtectedProcess = true };
                    return true;
                }

                failureCode = accessDenied ? "access-denied" : "app-exited";
                return false;
            }

            if (started > target.CapturedUtcTicks)
            {
                failureCode = "app-exited";
                return false;
            }

            string name = target.Name;
            if (resolveName && string.IsNullOrWhiteSpace(name))
            {
                name = TryResolveFallbackProcessName(target.ProcessId, target.WindowHandle);
            }

            target = target with { StartedUtcTicks = started, Name = name };
        }
        return true;
    }

    private static string TryResolveFallbackProcessName(int pid, nint windowHandle)
    {
        (string? imagePath, _) = ProcessEnumerationHelper.TryGetImageIdentity(pid);
        if (!string.IsNullOrWhiteSpace(imagePath)) return Path.GetFileNameWithoutExtension(imagePath);

        try
        {
            using var process = Process.GetProcessById(pid);
            if (!string.IsNullOrWhiteSpace(process.ProcessName)) return process.ProcessName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
        {
        }

        if (windowHandle != 0)
        {
            string? title = AudioDeviceHelper.TryGetWindowTitle(windowHandle);
            if (!string.IsNullOrWhiteSpace(title) && !AudioDeviceHelper.IsInternalWindowTitle(title)) return title;
        }

        return string.Empty;
    }

    internal Task<ForegroundAudioResult> ApplySpecificAppAsync(string target, long capturedUtcTicks, decimal? delta,
        Func<bool> canApply, CancellationToken token, bool? forceMute = null)
    {
        if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out string normalized, out _))
            return Task.FromResult(new ForegroundAudioResult("failed", string.Empty));
        string name = RoutineTriggerPathHelper.GetTriggerDisplayName(normalized);
        return ApplyNamedAsync(name, new(normalized, capturedUtcTicks), delta, canApply, token, forceMute: forceMute);
    }

    internal Task<ForegroundAudioResult> ApplyGroupAsync(SpecificAppHotkeys group, long capturedUtcTicks, decimal? delta,
        Func<bool> canApply, CancellationToken token, bool inspect = false, bool? forceMute = null)
    {
        if (delta.HasValue && forceMute.HasValue || group.ValidatedGroupMembers() is not { } members)
            return Task.FromResult(new ForegroundAudioResult("failed", string.Empty));
        return ApplyNamedAsync(group.Target, new(members, capturedUtcTicks),
            delta, canApply, token, inspect, forceMute);
    }

    private async Task<ForegroundAudioResult> ApplyNamedAsync(string name, SpecificAppTarget specific, decimal? delta,
        Func<bool> canApply, CancellationToken token, bool inspect = false, bool? forceMute = null)
    {
        try
        {
            return await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => !canApply() ? new("cancelled", name) :
                    ApplyCore(new(0, 0, name), delta, token, specific, canApply, inspect, forceMute), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return new("cancelled", name); }
        catch (Exception ex)
        {
            logger.Warning("ForegroundAudio", $"specific-app-audio-failed | hresult=0x{ex.HResult:X8}");
            return new("failed", name, Failed: 1);
        }
    }

    private ForegroundAudioResult ApplyCore(ForegroundProcessTarget target, decimal? delta, CancellationToken cancellationToken,
        SpecificAppTarget? specific = null, Func<bool>? canApply = null, bool inspect = false, bool? forceMute = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (specific == null)
        {
            if (!TryResolveTarget(ref target, out string? failureCode)) return new(failureCode!, target.Name);
            if (!IsTargetStillValid(target)) return new("app-exited", target.Name);
        }
        var matches = new List<(AudioSessionControl Session, int ProcessId)>();
        HashSet<string>? groupSessions = specific is { TotalMembers: > 0 } ? new(StringComparer.Ordinal) : null;
        var processMatches = new Dictionary<int, bool>();
        var parentIds = new Dictionary<int, int>();
        var startTimes = new Dictionary<int, long?>();
        int Parent(int pid)
        {
            if (!parentIds.TryGetValue(pid, out int parent)) parentIds[pid] = parent = AudioDeviceHelper.GetParentPid(pid);
            return parent;
        }
        long? Started(int pid)
        {
            if (!startTimes.TryGetValue(pid, out long? started)) startTimes[pid] = started = ReadStartTime(pid);
            return started;
        }
        int sessionFailures = 0;
        int endpointFailures = 0;
        int readableEndpoints = 0;
        MMDeviceEnumerator? ownedEnumerator = null;
        try
        {
            MMDeviceEnumerator enumerator;
            if (ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? workerEnumerator) && workerEnumerator != null)
            {
                enumerator = workerEnumerator;
            }
            else
            {
                ownedEnumerator = new MMDeviceEnumerator();
                enumerator = ownedEnumerator;
            }

            using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
            int deviceCount = devices.Count;
            for (int d = 0; d < deviceCount; d++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var device = devices[d];
                try
                {
                    using var manager = device.AudioSessionManager;
                    using var sessions = manager.Sessions;
                    readableEndpoints++;
                    int sessionCount = sessions.Count;
                    for (int i = 0; i < sessionCount; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AudioSessionControl? session = null;
                        try
                        {
                            session = sessions[i];
                            int pid = checked((int)session.GetProcessID);
                            if (pid == 0 || session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired) continue;
                            if (!processMatches.TryGetValue(pid, out bool matchesTarget))
                            {
                                matchesTarget = specific?.Matches(pid) ?? BelongsToTarget(pid, target, Parent, Started);
                                processMatches[pid] = matchesTarget;
                            }
                            if (!matchesTarget) continue;
                            if (groupSessions != null)
                            {
                                string instance = session.GetSessionInstanceIdentifier;
                                if (string.IsNullOrEmpty(instance)) { sessionFailures++; continue; }
                                if (!groupSessions.Add(instance)) continue;
                            }
                            matches.Add((session, pid));
                            session = null;
                        }
                        catch (Exception ex)
                        {
                            if (specific != null) sessionFailures++;
                            logger.Debug("ForegroundAudio", $"foreground-session-unavailable | hresult=0x{ex.HResult:X8}");
                        }
                        finally { session?.Dispose(); }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    endpointFailures++;
                    logger.Warning("ForegroundAudio", "foreground-endpoint-unavailable", nameof(ApplyCore), ex);
                }
            }

            if (specific == null)
            {
                target = target with { Name = ResolveDisplayName(target, matches) };
                if (!IsTargetStillValid(target)) return new("app-exited", target.Name);
            }
            else sessionFailures += endpointFailures;
            var readable = new List<(AudioSessionControl Session, int ProcessId, bool IsActive, float Volume, bool Muted)>();
            foreach (var (session, pid) in matches)
            {
                if (AudioDeviceHelper.TryGetSessionVolumeAndMute(logger, session, out float volume, out bool muted))
                {
                    bool isActive = false;
                    try { isActive = session.State == AudioSessionState.AudioSessionStateActive; }
                    catch { }
                    readable.Add((session, pid, isActive, volume, muted));
                }
                else sessionFailures++;
            }
            bool capture = !inspect && shortcutHistory != null && endpointFailures == 0 && sessionFailures == 0;
            var levels = capture && delta.HasValue ? new SessionEditCapture(logger) : null;
            var mutes = capture && !delta.HasValue ? new MuteEditCapture() : null;
            bool Write(AudioSessionControl session, int pid, float volume, bool muted)
            {
                if (specific != null && !specific.IsCurrent(pid)) return false;
                bool applied = delta.HasValue
                    ? levels?.Write(session, volume) ?? AudioDeviceHelper.TrySetSessionVolume(logger, session, volume)
                    : mutes?.WriteSession(logger, session, muted) ?? AudioDeviceHelper.TrySetSessionMute(logger, session, muted);
                if (!applied || (specific != null &&
                    (!AudioDeviceHelper.TryGetSessionVolumeAndMute(logger, session, out float observed, out bool observedMute) ||
                     !VerifiedChange(volume, muted, observed, observedMute)))) return false;
                if (delta.HasValue && onSessionVolumeApplied != null)
                {
                    string? processName = AudioDeviceHelper.TryGetProcessName(pid, out string? resolvedProcessName) ? resolvedProcessName : null;
                    onSessionVolumeApplied(specific?.TotalMembers > 0 ? null : target.Name, processName, volume * 100f, (uint)pid);
                }
                return true;
            }

            if (specific == null && readableEndpoints == 0 && sessionFailures == 0) sessionFailures = endpointFailures;
            var result = ApplySessions(target.Name, readable, delta, sessionFailures, specific != null, Write, canApply,
                cancellationToken, inspect, forceMute, preferActive: groupSessions == null);
            if (shortcutHistory != null && result.Code == "applied" && !cancellationToken.IsCancellationRequested)
            {
                levels?.Commit(shortcutHistory, AudioEditSource.Shortcut);
                mutes?.Commit(shortcutHistory, AudioEditKind.AppMute, AudioEditSource.Shortcut);
            }

            if (logger.IsEnabled(LogLevel.Debug))
            {
                logger.Debug("ForegroundAudio", $"foreground-audio-result | code={result.Code} pid={LogPrivacy.Id(target.ProcessId.ToString())} changed={result.Changed} failed={result.Failed} endpointFailures={endpointFailures} delta={delta?.ToString() ?? "mute"}");
            }
            if (specific is { TotalMembers: > 0 })
            {
                int available = specific.AvailableMembers(readable.Select(static item => item.ProcessId));
                return result with
                {
                    AvailableMembers = available,
                    TotalMembers = specific.TotalMembers,
                    Code = available < specific.TotalMembers && result.Code == "applied" ? "partial" : result.Code,
                };
            }
            return result.Changed > 0 && specific == null ? result with { AppliedTarget = target } : result;
        }
        finally
        {
            ownedEnumerator?.Dispose();
            foreach (var (session, _) in matches)
            {
                try { session.Dispose(); }
                catch (Exception ex) { logger.Warning("ForegroundAudio", "foreground-session-dispose-failed", nameof(ApplyCore), ex); }
            }
        }
    }

    internal static ForegroundAudioResult ApplySessions<T>(string name,
        List<(T Session, int ProcessId, bool IsActive, float Volume, bool Muted)> readable,
        decimal? delta, int failures, bool specific, Func<T, int, float, bool, bool> write,
        Func<bool>? canApply, CancellationToken cancellationToken, bool inspect = false, bool? forceMute = null, bool preferActive = true)
    {
        bool anyUnmuted = !readable.All(static s => s.Muted);
        bool targetMute = forceMute ?? anyUnmuted;
        bool mixedMute = anyUnmuted && readable.Any(static s => s.Muted);
        // Never unmute a named group on an incomplete reading.
        if (!inspect && specific && !delta.HasValue && !targetMute && failures > 0)
            return new("failed", name, Failed: failures);

        int changed = 0;
        float? activeVolume = null;
        float anyVolume = 0;
        bool allMuted = true;
        foreach (var (session, pid, active, before, wasMuted) in readable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (canApply?.Invoke() == false) return new("cancelled", name, inspect ? 0 : changed, failures);
            float volume = !inspect && delta.HasValue ? AdjustVolume(before, delta.Value) : before;
            bool muted = inspect || delta.HasValue ? wasMuted : targetMute;
            if (!inspect && !write(session, pid, volume, muted)) { failures++; continue; }
            changed++;
            if (preferActive && active) activeVolume = Math.Max(activeVolume ?? 0, volume);
            anyVolume = Math.Max(anyVolume, volume);
            allMuted &= muted;
        }
        string code = changed > 0
            ? failures > 0 ? "partial" : "applied"
            : failures > 0 ? "failed" : "no-audio-session";
        return new(code, name, inspect ? 0 : changed, failures, activeVolume ?? anyVolume, allMuted, MixedMute: mixedMute);
    }

    internal static bool VerifiedChange(float requested, bool muted, float observed, bool observedMute) =>
        Math.Abs(observed - requested) <= 0.0001f && muted == observedMute;

    internal static float AdjustVolume(float volume, decimal deltaPercent) => Math.Clamp(volume + (float)Math.Clamp(deltaPercent, -100, 100) / 100f, 0, 1);

    internal static bool IsShellSurface(string? windowClass) => windowClass is
        "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
        or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
        or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow";

    private string ResolveDisplayName(ForegroundProcessTarget target, List<(AudioSessionControl Session, int ProcessId)> sessions)
    {
        foreach (var (session, _) in sessions)
        {
            try
            {
                string name = session.DisplayName;
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception ex) { logger.Trace("ForegroundAudio", $"foreground-session-name-unavailable | hresult=0x{ex.HResult:X8}"); }
        }

        if (target.WindowHandle != 0)
        {
            string? capturedTitle = AudioDeviceHelper.TryGetWindowTitle(target.WindowHandle);
            if (!string.IsNullOrWhiteSpace(capturedTitle) && !AudioDeviceHelper.IsInternalWindowTitle(capturedTitle))
            {
                return capturedTitle;
            }
        }
        else
        {
            try
            {
                using var process = Process.GetProcessById(target.ProcessId);
                string title = process.MainWindowTitle;
                if (!string.IsNullOrWhiteSpace(title) && !AudioDeviceHelper.IsInternalWindowTitle(title)) return title;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
            {
                logger.Trace("ForegroundAudio", $"foreground-window-title-unavailable | hresult=0x{ex.HResult:X8}");
            }
        }

        string? description = AudioDeviceHelper.GetFileDescription(target.ProcessId);
        if (!string.IsNullOrWhiteSpace(description)) return description;
        return string.IsNullOrWhiteSpace(target.Name)
            ? string.Empty
            : AudioDeviceHelper.CapitalizeName(AudioDeviceHelper.SanitizeProcessName(target.Name));
    }

    internal static bool BelongsToTarget(int pid, ForegroundProcessTarget target, Func<int, int> parent, Func<int, long?> started)
    {
        if (target.ProtectedProcess) return pid == target.ProcessId;
        if (!target.IncludeDescendants && pid != target.ProcessId) return false;
        var visited = new HashSet<int>();
        long? childStarted = null;
        for (int depth = 0; pid > 0 && depth < 16 && visited.Add(pid); depth++)
        {
            long? currentStarted = started(pid);
            if (!currentStarted.HasValue || (childStarted.HasValue && currentStarted > childStarted)) return false;
            if (pid == target.ProcessId) return currentStarted == target.StartedUtcTicks;
            childStarted = currentStarted;
            pid = parent(pid);
        }
        return false;
    }

    private static bool IsTargetStillValid(ForegroundProcessTarget target) =>
        target.ProtectedProcess
            ? IsWindowOwnedByPid(target.WindowHandle, target.ProcessId)
            : IsSameProcess(target.ProcessId, target.StartedUtcTicks);

    private static bool IsWindowOwnedByPid(nint windowHandle, int expectedPid)
    {
        if (windowHandle == 0 || expectedPid <= 0 || !IsWindow(windowHandle)) return false;
        _ = GetWindowThreadProcessId(windowHandle, out uint currentPid);
        return currentPid == (uint)expectedPid;
    }

    private static bool IsSameProcess(int pid, long started) => ReadStartTime(pid) == started;

    private static long? ReadStartTime(int pid) =>
        pid > 0 ? ProcessEnumerationHelper.TryGetStartTimeUtcTicks((uint)pid) : null;
}
